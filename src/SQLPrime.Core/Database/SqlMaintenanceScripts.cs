namespace SQLPrime.Core.Database;

/// <summary>Strictly validated script previews for common non-destructive diagnostics.</summary>
public static class SqlMaintenanceScripts
{
    public static string CheckDatabase(string databaseName) => $"DBCC CHECKDB ({Quote(databaseName)}) WITH NO_INFOMSGS, ALL_ERRORMSGS;";
    public static string CheckTable(string schemaName, string tableName) => $"DBCC CHECKTABLE ({Quote(schemaName)}.{Quote(tableName)}) WITH NO_INFOMSGS, ALL_ERRORMSGS;";

    /// <summary>Returns a repair preview, but callers must require an explicit confirmation before execution.</summary>
    public static string RepairAllowDataLoss(string databaseName)
    {
        var db = Quote(databaseName);
        return $"ALTER DATABASE {db} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\nDBCC CHECKDB ({db}, REPAIR_ALLOW_DATA_LOSS);\nALTER DATABASE {db} SET MULTI_USER;";
    }

    private static string Quote(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 128)
            throw new ArgumentException("Identificador SQL no válido.", nameof(identifier));
        return "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }
}
