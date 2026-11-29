using SQLPrime.Core.Database;
using Xunit;

namespace SQLPrime.Core.Tests.Database;

public sealed class SqlConnectionProfileTests
{
    [Fact]
    public void WindowsAuthenticationUsesIntegratedSecurityAndEncryptsByDefault()
    {
        var builder = new SqlConnectionProfile("local", "SQLSERVER").Build();
        Assert.True(builder.IntegratedSecurity);
        Assert.True(builder.Encrypt);
        Assert.False(builder.TrustServerCertificate);
        Assert.Equal("SQLSERVER", builder.DataSource);
    }

    [Fact]
    public void SqlAuthenticationRequiresUserAndPassword()
    {
        var profile = new SqlConnectionProfile("local", "SQLSERVER", UseWindowsAuthentication: false, UserName: "test_login");
        Assert.Throws<ArgumentException>(() => profile.Build());
        var builder = profile.Build("dummy-secret");
        Assert.False(builder.IntegratedSecurity);
        Assert.Equal("test_login", builder.UserID);
        Assert.Equal("dummy-secret", builder.Password);
    }

    [Fact]
    public void TrustCertificateIsOptIn()
    {
        var builder = new SqlConnectionProfile("local", "SQLSERVER", TrustServerCertificate: true).Build();
        Assert.True(builder.Encrypt);
        Assert.True(builder.TrustServerCertificate);
    }
}
