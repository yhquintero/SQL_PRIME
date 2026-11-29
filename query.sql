/*
    SQL PRIME - Diagnóstico y mantenimiento preventivo
    Objetivo: SQL Server 2008 R2.

    Antes de ejecutar:
    1) Conecta SQL PRIME a la base indicada en @NombreBD.
    2) Revisa los parámetros y crea/verifica un backup.
    3) Para rebuild, habilita @ReconstruirIndices y ejecútalo en una ventana de mantenimiento.

    Este script no realiza REPAIR_ALLOW_DATA_LOSS ni cambia EMERGENCY/SINGLE_USER/MULTI_USER.
    @ModoRapido solo cambia el alcance de CHECKDB; no convierte el rebuild en una operación rápida.
*/
SET NOCOUNT ON;

-- 1. PARÁMETROS
DECLARE @NombreBD SYSNAME = N'CO_ACLARAS';
DECLARE @TipoOperacion VARCHAR(20) = 'MANTENIMIENTO'; -- SOLO_VERIFICAR | MANTENIMIENTO
DECLARE @ModoRapido BIT = 1; -- CHECKDB: 1 = PHYSICAL_ONLY; 0 = comprobación completa
DECLARE @ReconstruirIndices BIT = 0; -- 0 = solo estadísticas; 1 = rebuild de todos los índices

-- 2. VARIABLES
DECLARE @EstadoBD NVARCHAR(60);
DECLARE @SoloLectura BIT;
DECLARE @SQL NVARCHAR(MAX);
DECLARE @Esquema SYSNAME;
DECLARE @Tabla SYSNAME;
DECLARE @TotalTablas INT;
DECLARE @TablaActual INT;
DECLARE @ErrorNumero INT;
DECLARE @ErrorLinea INT;
DECLARE @ErrorMensaje NVARCHAR(4000);

-- Este archivo opera sobre la base seleccionada en la conexión para evitar USE dinámico.
IF DB_NAME() <> @NombreBD
BEGIN
    RAISERROR(N'La conexión actual está en otra base. Selecciona %s en SQL PRIME y vuelve a ejecutar.', 16, 1, @NombreBD);
    RETURN;
END;

SELECT @EstadoBD = state_desc,
       @SoloLectura = is_read_only
FROM sys.databases
WHERE name = @NombreBD;

IF @EstadoBD IS NULL
BEGIN
    RAISERROR(N'La base no existe o no es visible para este login.', 16, 1);
    RETURN;
END;

IF @EstadoBD <> N'ONLINE'
BEGIN
    RAISERROR(N'La base debe estar ONLINE. Este script no cambia estados de recuperación.', 16, 1);
    RETURN;
END;

IF @TipoOperacion NOT IN ('SOLO_VERIFICAR', 'MANTENIMIENTO')
BEGIN
    RAISERROR(N'Operación no válida. Usa SOLO_VERIFICAR o MANTENIMIENTO.', 16, 1);
    RETURN;
END;

IF @TipoOperacion = 'MANTENIMIENTO' AND @SoloLectura = 1
BEGIN
    RAISERROR(N'La base está READ_ONLY; no se puede actualizar estadísticas ni reconstruir índices.', 16, 1);
    RETURN;
END;

RAISERROR(N'Base: %s | Estado: %s | Operación: %s', 0, 1, @NombreBD, @EstadoBD, @TipoOperacion) WITH NOWAIT;

-- 3. DIAGNÓSTICO
IF @TipoOperacion = 'SOLO_VERIFICAR'
BEGIN
    RAISERROR(N'Iniciando DBCC CHECKDB...', 0, 1) WITH NOWAIT;
    IF @ModoRapido = 1
        DBCC CHECKDB WITH PHYSICAL_ONLY, ALL_ERRORMSGS, NO_INFOMSGS;
    ELSE
        DBCC CHECKDB WITH ALL_ERRORMSGS, NO_INFOMSGS;

    RAISERROR(N'DBCC CHECKDB terminó. Revisa todos los mensajes de resultados.', 0, 1) WITH NOWAIT;
    RETURN;
END;

-- 4. MANTENIMIENTO
BEGIN TRY
    IF @ReconstruirIndices = 1
    BEGIN
        IF OBJECT_ID('tempdb..#TablasMantenimiento') IS NOT NULL DROP TABLE #TablasMantenimiento;
        CREATE TABLE #TablasMantenimiento
        (
            RowNum INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
            Esquema SYSNAME NOT NULL,
            Tabla SYSNAME NOT NULL
        );

        INSERT INTO #TablasMantenimiento (Esquema, Tabla)
        SELECT s.name, t.name
        FROM sys.tables AS t
        INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        WHERE t.is_ms_shipped = 0
          AND EXISTS
          (
              SELECT 1
              FROM sys.indexes AS i
              WHERE i.object_id = t.object_id
                AND i.index_id > 0
                AND i.is_disabled = 0
                AND i.is_hypothetical = 0
          );

        SELECT @TotalTablas = COUNT(*) FROM #TablasMantenimiento;
        SET @TablaActual = 1;
        RAISERROR(N'Tablas con índices a reconstruir: %d', 0, 1, @TotalTablas) WITH NOWAIT;

        WHILE @TablaActual <= @TotalTablas
        BEGIN
            SELECT @Esquema = Esquema, @Tabla = Tabla
            FROM #TablasMantenimiento
            WHERE RowNum = @TablaActual;

            RAISERROR(N'[%d/%d] Rebuild de %s.%s', 0, 1, @TablaActual, @TotalTablas, @Esquema, @Tabla) WITH NOWAIT;
            SET @SQL = N'ALTER INDEX ALL ON ' + QUOTENAME(@Esquema) + N'.' + QUOTENAME(@Tabla) + N' REBUILD;';
            EXEC sys.sp_executesql @SQL;

            SET @TablaActual = @TablaActual + 1;
        END;

        DROP TABLE #TablasMantenimiento;
    END
    ELSE
    BEGIN
        RAISERROR(N'Rebuild desactivado. Solo se actualizarán las estadísticas.', 0, 1) WITH NOWAIT;
    END;

    RAISERROR(N'Actualizando estadísticas...', 0, 1) WITH NOWAIT;
    EXEC sys.sp_updatestats;
    RAISERROR(N'Mantenimiento finalizado. Revisa los mensajes y el registro de SQL Server.', 0, 1) WITH NOWAIT;
END TRY
BEGIN CATCH
    SELECT @ErrorNumero = ERROR_NUMBER(),
           @ErrorLinea = ERROR_LINE(),
           @ErrorMensaje = ERROR_MESSAGE();

    IF OBJECT_ID('tempdb..#TablasMantenimiento') IS NOT NULL DROP TABLE #TablasMantenimiento;

    -- SQL Server 2008 R2 no tiene THROW; se conserva la causa en el mensaje 50000.
    RAISERROR(N'Fallo: error SQL original %d, línea %d: %s', 16, 1,
        @ErrorNumero, @ErrorLinea, @ErrorMensaje) WITH NOWAIT;
    RETURN;
END CATCH;
GO
