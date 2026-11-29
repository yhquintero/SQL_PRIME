# Corrección del script de mantenimiento para SQL Server 2008 R2

El error `SQL 50000` lo genera el `RAISERROR` del `CATCH`; no es el número original de SQL Server. El mensaje `Incorrect syntax near ')'` apunta a la construcción del SQL dinámico que forma `OBJECT_ID('...')`. Para evitar comillas sin balancear, no concatene el nombre del objeto dentro de una cadena: páselo como parámetro.

Reemplace el bloque que calcula `@Frag` por:

```sql
SET @Frag = NULL;
SET @SQL = N'
    USE ' + QUOTENAME(@NombreBD) + N';
    SELECT @FragOut = AVG(ps.avg_fragmentation_in_percent)
    FROM sys.dm_db_index_physical_stats(
        DB_ID(), OBJECT_ID(@ObjectName), NULL, NULL, N''LIMITED''
    ) AS ps
    WHERE ps.index_id > 0 AND ps.page_count > 1000;';

EXEC sp_executesql
    @SQL,
    N'@ObjectName NVARCHAR(517), @FragOut DECIMAL(5,2) OUTPUT',
    @ObjectName = QUOTENAME(@Esquema) + N'.' + QUOTENAME(@Tabla),
    @FragOut = @Frag OUTPUT;
```

En el `CATCH` del mantenimiento capture el número y línea originales antes de volver a informar el error:

```sql
DECLARE @ErrorNumber INT, @ErrorLine INT;

-- Dentro de BEGIN CATCH:
SELECT @ErrorNumber = ERROR_NUMBER(),
       @ErrorLine = ERROR_LINE(),
       @ErrorMessage = ERROR_MESSAGE();
RAISERROR('Mantenimiento: SQL %d, línea %d: %s', 16, 1,
          @ErrorNumber, @ErrorLine, @ErrorMessage) WITH NOWAIT;
```

Así el mensaje `50000` incluirá la causa y ubicación originales. El número de línea que reporta una consulta construida dinámicamente puede ser relativo a ese lote dinámico.

## Seguridad y ejecución

- `GO` es un separador del cliente; SQL PRIME ahora lo separa antes de enviar los lotes al servidor y conserva una misma sesión.
- DBCC CHECKDB, estadísticas, rebuild de índices, backup full/diferencial/log y restore FULL a una base nueva se generan desde **Mantenimiento** y **Backup / Restore** como una vista previa en el editor; no se ejecutan automáticamente.
- Las rutas de backup y datos son rutas del servidor SQL y deben existir y ser accesibles para la cuenta del servicio SQL Server.
- Restore implementado aquí solo crea una base nueva desde backup FULL, con `MOVE`; no sobrescribe una base existente. Restaurar una cadena diferencial/log requiere un flujo distinto (FULL y diferenciales/LOG en `NORECOVERY`, luego `RECOVERY`).
- Rebuild de todos los índices puede consumir CPU, I/O y espacio de log, y bloquear tablas. Prueba primero en una copia y conserva un backup comprobado.
- `REPAIR_ALLOW_DATA_LOSS`, `SINGLE_USER` y `EMERGENCY` no deben ejecutarse automáticamente. `REPAIR_ALLOW_DATA_LOSS` puede descartar datos.
