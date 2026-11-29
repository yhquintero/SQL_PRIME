using Microsoft.Data.SqlClient;

namespace SQLPrime.Core.Database;

/// <summary>A connection definition. Passwords are supplied at connect time and never stored here.</summary>
public sealed record SqlConnectionProfile(string Name, string Server, string? Database = null,
    bool UseWindowsAuthentication = true, string? UserName = null, bool TrustServerCertificate = false,
    int ConnectTimeoutSeconds = 15)
{
    public SqlConnectionStringBuilder Build(string? password = null)
    {
        if (string.IsNullOrWhiteSpace(Server)) throw new ArgumentException("El servidor es obligatorio.", nameof(Server));
        if (ConnectTimeoutSeconds is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutSeconds));
        if (!UseWindowsAuthentication && (string.IsNullOrWhiteSpace(UserName) || password is null))
            throw new ArgumentException("La autenticación SQL requiere usuario y contraseña.");
        return new SqlConnectionStringBuilder
        {
            DataSource = Server.Trim(), InitialCatalog = string.IsNullOrWhiteSpace(Database) ? "master" : Database,
            IntegratedSecurity = UseWindowsAuthentication, UserID = UseWindowsAuthentication ? string.Empty : UserName,
            Password = UseWindowsAuthentication ? string.Empty : password,
            Encrypt = true, TrustServerCertificate = TrustServerCertificate,
            ConnectTimeout = ConnectTimeoutSeconds, ApplicationName = "SQL PRIME"
        };
    }
}
