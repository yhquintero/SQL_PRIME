using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlOperationGateTests
{
    [Fact]
    public async Task RejectsWithoutExplicitApprovalBeforeConnecting()
    {
        var gate = new SqlOperationGate(new SqlQueryExecutor(), new SqlAuditLog(Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".jsonl")));
        var preview = new SqlOperationPreview("reparación", "DBCC CHECKDB([db]);", true, true, "Puede perder datos.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.ExecuteAsync(
            new SqlConnectionProfile("test", "invalid-host", "master"), preview, true, true));
    }
}
