using Xunit;
using SQLPrime.Core.Database;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlMaintenanceScriptsTests
{
    [Fact]
    public void CheckDbQuotesAndEscapesDatabaseIdentifier()
    {
        Assert.Equal("DBCC CHECKDB ([db]]name]) WITH NO_INFOMSGS, ALL_ERRORMSGS;", SqlMaintenanceScripts.CheckDatabase("db]name"));
    }

    [Fact]
    public void RepairScriptClearlyContainsLossyRepairAndRestoresAccess()
    {
        var script = SqlMaintenanceScripts.RepairAllowDataLoss("production");
        Assert.Contains("REPAIR_ALLOW_DATA_LOSS", script);
        Assert.Contains("SET MULTI_USER", script);
    }

    [Fact]
    public void EmptyIdentifierIsRejected()
    {
        Assert.Throws<ArgumentException>(() => SqlMaintenanceScripts.CheckDatabase("  "));
    }
}
