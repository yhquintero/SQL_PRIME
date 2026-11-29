using System.Text;

namespace SQLPrime.Core.Database;

public enum SqlBackupKind { Full, Differential, TransactionLog }

/// <summary>Creates reviewed, SQL Server 2008-compatible maintenance/backup/restore previews.</summary>
public static class SqlAdminScriptBuilder
{
    public static string CheckDatabase(string database) => $"DBCC CHECKDB ({QuoteIdentifier(database)}) WITH ALL_ERRORMSGS, NO_INFOMSGS;";

    public static string UpdateStatistics(string database) =>
        $"USE {QuoteIdentifier(database)};\nEXEC sp_updatestats;\nGO";

    public static string RebuildAllIndexes(string database) => $"""
        -- Riesgo: operación intensiva de CPU, I/O y registro de transacciones; puede bloquear tablas.
        USE {QuoteIdentifier(database)};
        SET NOCOUNT ON;
        DECLARE @SchemaName sysname, @TableName sysname, @Command nvarchar(max);
        DECLARE IndexCursor CURSOR LOCAL FAST_FORWARD FOR
            SELECT s.name, t.name
            FROM sys.tables AS t
            INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
              AND EXISTS (SELECT 1 FROM sys.indexes AS i WHERE i.object_id = t.object_id AND i.index_id > 0 AND i.is_disabled = 0)
            ORDER BY s.name, t.name;
        OPEN IndexCursor;
        FETCH NEXT FROM IndexCursor INTO @SchemaName, @TableName;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            SET @Command = N'ALTER INDEX ALL ON ' + QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName) + N' REBUILD;';
            EXEC sp_executesql @Command;
            FETCH NEXT FROM IndexCursor INTO @SchemaName, @TableName;
        END;
        CLOSE IndexCursor;
        DEALLOCATE IndexCursor;
        EXEC sp_updatestats;
        GO
        """;

    public static string Backup(string database, string serverPath, SqlBackupKind kind)
    {
        var db = QuoteIdentifier(database);
        var path = QuoteLiteral(serverPath);
        var command = kind switch
        {
            SqlBackupKind.Full => $"BACKUP DATABASE {db} TO DISK = {path} WITH CHECKSUM, STATS = 10;",
            SqlBackupKind.Differential => $"BACKUP DATABASE {db} TO DISK = {path} WITH DIFFERENTIAL, CHECKSUM, STATS = 10;",
            SqlBackupKind.TransactionLog => $"BACKUP LOG {db} TO DISK = {path} WITH CHECKSUM, STATS = 10;",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return $"-- La ruta debe existir y ser accesible para el servicio de SQL Server.\n{command}\nRESTORE VERIFYONLY FROM DISK = {path};\nGO";
    }

    public static string VerifyBackup(string serverPath) =>
        $"RESTORE VERIFYONLY FROM DISK = {QuoteLiteral(serverPath)};\nGO";

    public static string FileListOnly(string serverPath) =>
        $"RESTORE FILELISTONLY FROM DISK = {QuoteLiteral(serverPath)};";

    public static string RestoreFullBackup(string targetDatabase, string serverBackupPath, string serverDataDirectory,
        IEnumerable<(string LogicalName, string Type)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var fileList = files.ToList();
        if (fileList.Count == 0) throw new ArgumentException("FILELISTONLY no devolvió archivos para restaurar.", nameof(files));
        var db = QuoteIdentifier(targetDatabase);
        var path = QuoteLiteral(serverBackupPath);
        var directory = serverDataDirectory?.TrimEnd('\\', '/') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Indica una carpeta de datos accesible desde el servidor SQL.", nameof(serverDataDirectory));

        var moveClauses = new List<string>();
        var dataIndex = 0;
        var logIndex = 0;
        var otherIndex = 0;
        foreach (var file in fileList)
        {
            if (string.IsNullOrWhiteSpace(file.LogicalName)) throw new ArgumentException("El backup contiene un nombre lógico vacío.", nameof(files));
            var type = file.Type?.Trim().ToUpperInvariant() ?? "D";
            string suffix;
            if (type == "L") suffix = $"_log_{++logIndex}.ldf";
            else if (type == "D")
            {
                dataIndex++;
                suffix = dataIndex == 1 ? ".mdf" : $"_data_{dataIndex}.ndf";
            }
            else suffix = $"_file_{++otherIndex}.ndf";
            var destination = directory + "\\" + SafeFilePart(targetDatabase) + suffix;
            moveClauses.Add($"    MOVE {QuoteLiteral(file.LogicalName)} TO {QuoteLiteral(destination)}");
        }

        var sb = new StringBuilder();
        sb.AppendLine("-- RESTAURACIÓN de backup FULL a una base nueva; no sobrescribe una base existente.");
        sb.AppendLine("-- Confirma que el servicio SQL Server tenga permisos sobre la ruta de backup y la carpeta destino.");
        sb.AppendLine($"RESTORE VERIFYONLY FROM DISK = {path};");
        sb.AppendLine($"IF DB_ID({QuoteLiteral(targetDatabase)}) IS NOT NULL");
        sb.AppendLine("BEGIN");
        sb.AppendLine("    RAISERROR('La base destino ya existe; no se sobrescribió.', 16, 1);");
        sb.AppendLine("END");
        sb.AppendLine("ELSE");
        sb.AppendLine("BEGIN");
        sb.AppendLine($"    RESTORE DATABASE {db}");
        sb.AppendLine($"    FROM DISK = {path}");
        sb.AppendLine("    WITH");
        sb.AppendLine(string.Join(",\n", moveClauses) + ",");
        sb.AppendLine("         RECOVERY, CHECKSUM, STATS = 10;");
        sb.AppendLine("END;");
        sb.AppendLine("GO");
        return sb.ToString();
    }

    private static string QuoteIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            throw new ArgumentException("Identificador SQL no válido.", nameof(value));
        return "[" + value.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    private static string QuoteLiteral(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("La ruta no puede estar vacía.", nameof(value));
        return "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static string SafeFilePart(string value)
    {
        var safe = new string(value.Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_').ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "restored_database" : safe;
    }
}
