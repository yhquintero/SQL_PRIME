# Corrección del script de mantenimiento para SQL Server 2008 R2

En la versión original, `SQL 50000` lo generaba el `RAISERROR` del `CATCH`, que ocultaba el número del error subyacente. El texto `Incorrect syntax near ')'` procedía del SQL dinámico usado para inspeccionar fragmentación. El `query.sql` actualizado evita esa construcción de `OBJECT_ID`/DMV: por defecto actualiza estadísticas y solo reconstruye índices si `@ReconstruirIndices = 1`. Así se elimina del flujo la expresión dinámica que producía el error indicado.

El `CATCH` actual conserva el número, mensaje y línea originales antes de elevar un mensaje SQL 50000 de SQL Server 2008 R2, que no dispone de `THROW`:

```sql
SELECT @ErrorNumero = ERROR_NUMBER(),
       @ErrorLinea = ERROR_LINE(),
       @ErrorMensaje = ERROR_MESSAGE();
RAISERROR(N'Fallo: error SQL original %d, línea %d: %s', 16, 1,
          @ErrorNumero, @ErrorLinea, @ErrorMensaje) WITH NOWAIT;
```

Si se vuelve a implementar un cálculo DMV, pase nombres de objetos como parámetros de `sp_executesql`; no concatene comillas. La línea de un error generado dentro de SQL dinámico puede ser relativa a ese lote interno.

## Seguridad y ejecución

- `GO` es un separador del cliente; SQL PRIME ahora lo separa antes de enviar los lotes al servidor y conserva una misma sesión.
- DBCC CHECKDB, estadísticas, rebuild de índices, backup full/diferencial/log y restore FULL a una base nueva se generan desde **Mantenimiento** y **Backup / Restore** como una vista previa en el editor; no se ejecutan automáticamente.
- Las rutas de backup y datos son rutas del servidor SQL y deben existir y ser accesibles para la cuenta del servicio SQL Server.
- Restore implementado aquí solo crea una base nueva desde backup FULL, con `MOVE`; no sobrescribe una base existente. Restaurar una cadena diferencial/log requiere un flujo distinto (FULL y diferenciales/LOG en `NORECOVERY`, luego `RECOVERY`).
- Rebuild de todos los índices puede consumir CPU, I/O y espacio de log, y bloquear tablas. Prueba primero en una copia y conserva un backup comprobado.
- `REPAIR_ALLOW_DATA_LOSS`, `SINGLE_USER` y `EMERGENCY` no deben ejecutarse automáticamente. `REPAIR_ALLOW_DATA_LOSS` puede descartar datos.
