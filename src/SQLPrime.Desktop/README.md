# SQLPrime.Desktop

Primera interfaz WPF para SQL PRIME Studio. Windows/.NET 8 requerido.

```powershell
dotnet run --project src/SQLPrime.Desktop/SQLPrime.Desktop.csproj
```

La aplicación inicia en una pantalla de conexión: el Explorador y editor permanecen ocultos hasta validar la conexión. El editor muestra una canaleta de números de línea sincronizada con el desplazamiento; las líneas de error de SQL Server se mapean al archivo original aunque haya separadores `GO`. El servidor se inicializa con `SQLSERVER` (cámbialo por el nombre/instancia real que usas en SSMS). Al elegir autenticación SQL se muestran usuario y contraseña; un fallo de conexión mantiene la pantalla inicial y no muestra el espacio de trabajo.

Después de conectar incluye lista de bases visibles, explorador inicial de objetos, editor T-SQL, abrir/guardar `.sql`, ejecución asíncrona, selección de conjuntos de resultados, mensajes y cancelación. La contraseña SQL permanece solo en memoria durante la sesión. Se auditan conexiones y ejecuciones en `%LOCALAPPDATA%\SQL PRIME\logs\sql-prime-audit.jsonl`.

Scripts con palabras clave de modificación/administración se muestran en una ventana de revisión y exigen teclear una frase de confirmación; `REPAIR_ALLOW_DATA_LOSS` requiere una segunda frase. El clasificador por palabras clave es una advertencia conservadora, no un análisis semántico completo ni sustituto de permisos de mínimo privilegio.

Las herramientas de mantenimiento/backup/restore generan una vista previa en el editor: CHECKDB, estadísticas, rebuild de índices, backup full/diferencial/log, verify y restauración FULL a una base nueva con `MOVE`. Antes de ejecutar scripts con riesgo deben seleccionarse ambas confirmaciones en los ComboBox; los backups/restores requieren que las rutas existan y sean accesibles desde la cuenta del servicio SQL Server.

Limitaciones: restore soporta únicamente backup FULL a una base nueva; no hay restauración de cadenas diferenciales/log, planes de ejecución, IntelliSense, pestañas de documentos, usuarios/logins/Agent ni modo de emergencia. No usar para recuperación productiva sin validación por DBA y pruebas de restore.
