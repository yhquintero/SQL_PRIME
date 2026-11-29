/*
    SQL PRIME - Diagnóstico y mantenimiento preventivo
    Compatible con SQL Server 2008 R2 (T-SQL; no incluye reparación destructiva).

    IMPORTANTE:
    - Revise los parámetros y el script antes de ejecutarlo.
    - Haga y verifique un backup antes del mantenimiento.
    - El rebuild puede bloquear tablas, consumir CPU/I/O y crecer el transaction log.
    - No cambia automáticamente EMERGENCY, SINGLE_USER ni MULTI_USER.
    - El modo rápido de CHECKDB usa PHYSICAL_ONLY y NO sustituye una comprobación completa.
*/

SET NOCOUNT ON;

-- 1. CONFIGURACIÓN
DECLARE @NombreBD SYSNAME = N'CO_ACLARAS';
DECLARE @TipoOperacion VARCHAR(20) = 'MANTENIMIENTO'; -- SOLO_VERIFICAR | MANTENIMIENTO
DECLARE @ModoRapido BIT = 1; -- 1 = LIMITED/PHYSICAL_ONLY; 0 = DETAILED/CHECKDB completo
DECLARE @PaginasMinimas BIGINT = 1000;
DECLARE @UmbralRebuild DECIMAL(5,2) = 30.0;
DECLARE @UmbralReorganize DECIMAL(5,2) = 10.0; -- Se usa solo con @ModoRapido = 0

-- Variables internas
DECLARE @SQL NVARCHAR(MAX);
DECLARE @Comando NVARCHAR(MAX);
DECLARE @EstadoBD NVARCHAR(60);
DECLARE @EsSoloLectura BIT;
DECLARE @ModoScan VARCHAR(10);
DECLARE @TotalIndices INT;
DECLARE @IndiceActual INT = 1;
DECLARE @Esquema SYSNAME;
DECLARE @Tabla SYSNAME;
DECLARE @Indice SYSNAME;
DECLARE @Fragmentacion DECIMAL(6,2);
DECLARE @Paginas BIGINT;
DECLARE @FragmentacionTexto VARCHAR(30);
DECLARE @PaginasTexto VARCHAR(30);
DECLARE @PaginasMinimasTexto VARCHAR(30);
DECLARE @ErrorNumero INT;
DECLARE @ErrorLinea INT;
DECLARE @ErrorMensaje NVARCHAR(4000);

-- 2. PREVALIDACIONES: no cambia el estado de acceso de la base.
SELECT @EstadoBD = state_desc,
       @EsSoloLectura = is_read_only
FROM sys.databases
WHERE name = @NombreBD;

IF @EstadoBD IS NULL
BEGIN
    RAISERROR(N'La base de datos indicada no existe o no es visible para este login.', 16, 1);
    RETURN;
END;

IF @EstadoBD <> N'ONLINE'
BEGIN
    RAISERROR(N'La base debe estar ONLINE. El script no cambia estados EMERGENCY, RECOVERY_PENDING ni OFFLINE.', 16, 1);
    RETURN;
END;

IF @EsSoloLectura = 1 AND @TipoOperacion = 'MANTENIMIENTO'
BEGIN
    RAISERROR(N'La base está en READ_ONLY; no se puede ejecutar mantenimiento que modifique índices o estadísticas.', 16, 1);
    RETURN;
END;

IF @TipoOperacion NOT IN ('SOLO_VERIFICAR', 'MANTENIMIENTO')
BEGIN
    RAISERROR(N'Tipo de operación no válido. Usa SOLO_VERIFICAR o MANTENIMIENTO.', 16, 1);
    RETURN;
END;

SET @ModoScan = CASE WHEN @ModoRapido = 1 THEN 'LIMITED' ELSE 'DETAILED' END;

RAISERROR(N'Base: %s | Estado: %s | Operación: %s', 0, 1, @NombreBD, @EstadoBD, @TipoOperacion) WITH NOWAIT;
RAISERROR(N'Modo de estadísticas físicas: %s', 0, 1, @ModoScan) WITH NOWAIT;

-- 3. VERIFICACIÓN DE INTEGRIDAD
IF @TipoOperacion = 'SOLO_VERIFICAR'
BEGIN
    IF @ModoRapido = 1
        SET @SQL = N'DBCC CHECKDB (' + QUOTENAME(@NombreBD) + N') WITH PHYSICAL_ONLY, ALL_ERRORMSGS, NO_INFOMSGS;';
    ELSE
        SET @SQL = N'DBCC CHECKDB (' + QUOTENAME(@NombreBD) + N') WITH ALL_ERRORMSGS, NO_INFOMSGS;';

    RAISERROR(N'Iniciando DBCC CHECKDB...', 0, 1) WITH NOWAIT;
    EXEC sys.sp_executesql @SQL;
    RAISERROR(N'DBCC CHECKDB terminó. Revisa todos los mensajes anteriores.', 0, 1) WITH NOWAIT;
    RETURN;
END;

-- 4. MANTENIMIENTO DE ÍNDICES
-- La tabla temporal se crea en el lote padre y permanece visible dentro de sp_executesql.
IF OBJECT_ID('tempdb..#Fragmentacion') IS NOT NULL DROP TABLE #Fragmentacion;
CREATE TABLE #Fragmentacion
(
    RowNum INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Esquema SYSNAME NOT NULL,
    Tabla SYSNAME NOT NULL,
    Indice SYSNAME NOT NULL,
    Fragmentacion DECIMAL(6,2) NOT NULL,
    Paginas BIGINT NOT NULL
);

BEGIN TRY
    SET @SQL = N'
        USE ' + QUOTENAME(@NombreBD) + N';
        INSERT INTO #Fragmentacion (Esquema, Tabla, Indice, Fragmentacion, Paginas)
        SELECT s.name,
               t.name,
               i.name,
               CONVERT(DECIMAL(6,2), AVG(ps.avg_fragmentation_in_percent)),
               SUM(ps.page_count)
        FROM sys.dm_db_index_physical_stats(DB_ID(), NULL, NULL, NULL, @ScanMode) AS ps
        INNER JOIN sys.indexes AS i
            ON i.object_id = ps.object_id AND i.index_id = ps.index_id
        INNER JOIN sys.tables AS t
            ON t.object_id = i.object_id AND t.is_ms_shipped = 0
        INNER JOIN sys.schemas AS s
            ON s.schema_id = t.schema_id
        WHERE ps.index_id > 0
          AND i.is_disabled = 0
          AND i.is_hypothetical = 0
        GROUP BY s.name, t.name, i.name
        HAVING SUM(ps.page_count) >= @MinimumPages;';

    -- @ScanMode/@MinimumPages son parámetros: no se concatenan en el SQL dinámico.
    EXEC sys.sp_executesql
        @SQL,
        N'@ScanMode VARCHAR(10), @MinimumPages BIGINT',
        @ScanMode = @ModoScan,
        @MinimumPages = @PaginasMinimas;

    SELECT @TotalIndices = COUNT(*) FROM #Fragmentacion;
    SET @PaginasMinimasTexto = CONVERT(VARCHAR(30), @PaginasMinimas);
    RAISERROR(N'Índices con al menos %s páginas: %d', 0, 1, @PaginasMinimasTexto, @TotalIndices) WITH NOWAIT;

    WHILE @IndiceActual <= @TotalIndices
    BEGIN
        SELECT @Esquema = Esquema,
               @Tabla = Tabla,
               @Indice = Indice,
               @Fragmentacion = Fragmentacion,
               @Paginas = Paginas
        FROM #Fragmentacion
        WHERE RowNum = @IndiceActual;

        SET @FragmentacionTexto = CONVERT(VARCHAR(30), @Fragmentacion);
        SET @PaginasTexto = CONVERT(VARCHAR(30), @Paginas);

        IF @Fragmentacion >= @UmbralRebuild
        BEGIN
            RAISERROR(N'[%d/%d] REBUILD %s.%s (%s, %s%%, %s páginas)', 0, 1,
                @IndiceActual, @TotalIndices, @Esquema, @Tabla, @Indice, @FragmentacionTexto, @PaginasTexto) WITH NOWAIT;
            SET @Comando = N'USE ' + QUOTENAME(@NombreBD) + N'; ALTER INDEX ' + QUOTENAME(@Indice)
                + N' ON ' + QUOTENAME(@Esquema) + N'.' + QUOTENAME(@Tabla) + N' REBUILD;';
            EXEC sys.sp_executesql @Comando;
        END
        ELSE IF @ModoRapido = 0 AND @Fragmentacion >= @UmbralReorganize
        BEGIN
            RAISERROR(N'[%d/%d] REORGANIZE %s.%s (%s, %s%%, %s páginas)', 0, 1,
                @IndiceActual, @TotalIndices, @Esquema, @Tabla, @Indice, @FragmentacionTexto, @PaginasTexto) WITH NOWAIT;
            SET @Comando = N'USE ' + QUOTENAME(@NombreBD) + N'; ALTER INDEX ' + QUOTENAME(@Indice)
                + N' ON ' + QUOTENAME(@Esquema) + N'.' + QUOTENAME(@Tabla) + N' REORGANIZE;';
            EXEC sys.sp_executesql @Comando;
        END
        ELSE
        BEGIN
            RAISERROR(N'[%d/%d] Omitido %s.%s (%s, %s%%)', 0, 1,
                @IndiceActual, @TotalIndices, @Esquema, @Tabla, @Indice, @FragmentacionTexto) WITH NOWAIT;
        END;

        SET @IndiceActual = @IndiceActual + 1;
    END;

    DROP TABLE #Fragmentacion;

    RAISERROR(N'Actualizando estadísticas de la base...', 0, 1) WITH NOWAIT;
    SET @SQL = N'USE ' + QUOTENAME(@NombreBD) + N'; EXEC sp_updatestats;';
    EXEC sys.sp_executesql @SQL;
    RAISERROR(N'Mantenimiento finalizado. Revisa el resultado y el registro de SQL Server.', 0, 1) WITH NOWAIT;
END TRY
BEGIN CATCH
    SELECT @ErrorNumero = ERROR_NUMBER(),
           @ErrorLinea = ERROR_LINE(),
           @ErrorMensaje = ERROR_MESSAGE();

    IF OBJECT_ID('tempdb..#Fragmentacion') IS NOT NULL DROP TABLE #Fragmentacion;

    -- SQL Server 2008 R2 no dispone de THROW. Se conserva el error original en el mensaje.
    RAISERROR(N'Fallo de mantenimiento: error SQL %d, línea %d: %s', 16, 1,
        @ErrorNumero, @ErrorLinea, @ErrorMensaje) WITH NOWAIT;
    RETURN;
END CATCH;
GO
