using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlRiskClassifierTests
{
    [Theory]
    [InlineData("SELECT 1", false, false)]
    [InlineData("DELETE FROM dbo.T", true, false)]
    [InlineData("DBCC CHECKDB([x], REPAIR_ALLOW_DATA_LOSS)", true, true)]
    [InlineData("RESTORE DATABASE [copy] FROM DISK=N'C:\\backup.bak'", true, true)]
    [InlineData("EXEC dbo.DoWork", true, false)]
    public void AssessesRisk(string sql, bool confirmation, bool dataLoss)
    {
        var assessment = SqlRiskClassifier.Assess(sql);
        Assert.Equal(confirmation, assessment.RequiresConfirmation);
        Assert.Equal(dataLoss, assessment.MayLoseData);
    }
}
