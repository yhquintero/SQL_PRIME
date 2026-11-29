using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlServerAdminServiceTests
{
    [Theory]
    [InlineData(42, "KILL 42;")]
    [InlineData(5, "KILL 5;")]
    public void KillPreviewContainsOnlyValidatedSessionId(int id, string expected) =>
        Assert.Equal(expected, SqlServerAdminService.BuildKillPreview(id));

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void KillPreviewRejectsInvalidSessionId(int id) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerAdminService.BuildKillPreview(id));
}
