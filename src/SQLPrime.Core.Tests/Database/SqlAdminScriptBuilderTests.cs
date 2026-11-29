using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlAdminScriptBuilderTests
{
    [Fact]
    public void BackupEscapesDatabaseAndPathAndIncludesVerification()
    {
        var script = SqlAdminScriptBuilder.Backup("customer]db", "C:\\SQLBackups\\O'Brien.bak", SqlBackupKind.Full);
        Assert.Contains("[customer]]db]", script);
        Assert.Contains("O''Brien.bak", script);
        Assert.Contains("RESTORE VERIFYONLY", script);
        Assert.Contains("WITH CHECKSUM", script);
    }

    [Fact]
    public void DifferentialAndLogBackupUseTheCorrectStatements()
    {
        Assert.Contains("WITH DIFFERENTIAL", SqlAdminScriptBuilder.Backup("db", "D:\\backup.bak", SqlBackupKind.Differential));
        Assert.Contains("BACKUP LOG", SqlAdminScriptBuilder.Backup("db", "D:\\log.trn", SqlBackupKind.TransactionLog));
    }

    [Fact]
    public void RestoreMapsEveryFileAndNeverUsesReplace()
    {
        var script = SqlAdminScriptBuilder.RestoreFullBackup("copy", "D:\\backup.bak", "D:\\SQLData",
            new[] { ("db_data", "D"), ("db_log", "L") });
        Assert.Contains("RESTORE VERIFYONLY", script);
        Assert.Contains("MOVE N'db_data' TO N'D:\\SQLData\\copy.mdf'", script);
        Assert.Contains("MOVE N'db_log' TO N'D:\\SQLData\\copy_log_1.ldf'", script);
        Assert.Contains("DB_ID(N'copy') IS NOT NULL", script);
        Assert.DoesNotContain("WITH REPLACE", script);
    }

    [Fact]
    public void RestoreRequiresAtLeastOneFile()
    {
        Assert.Throws<ArgumentException>(() => SqlAdminScriptBuilder.RestoreFullBackup("copy", "D:\\backup.bak", "D:\\SQLData", []));
    }
}
