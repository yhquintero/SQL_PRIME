using Microsoft.Data.SqlClient;

namespace SQLPrime.Core.Database;

public sealed record SqlOperationPreview(string Description, string Script, bool Destructive = false,
    bool MayLoseData = false, string Risk = "");

/// <summary>Guard for admin actions: callers must display Preview.Script and explicitly confirm before execution.</summary>
public sealed class SqlOperationGate(SqlQueryExecutor executor, SqlAuditLog audit)
{
    public async Task<SqlExecutionResult> ExecuteAsync(SqlConnectionProfile profile, SqlOperationPreview preview,
        bool scriptReviewed, bool confirmed, bool lossConfirmed = false, string? password = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (string.IsNullOrWhiteSpace(preview.Script)) throw new ArgumentException("El script de vista previa no puede estar vacío.", nameof(preview));
        if (!scriptReviewed || !confirmed || (preview.MayLoseData && !lossConfirmed))
            throw new InvalidOperationException("Operación cancelada: revise el script y confirme explícitamente los riesgos requeridos.");
        var start = DateTimeOffset.UtcNow;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result = await executor.ExecuteAsync(profile, preview.Script, password, cancellationToken: cancellationToken).ConfigureAwait(false);
            timer.Stop();
            await audit.WriteAsync(new SqlAuditEvent(start, Environment.UserName, profile.Server, profile.Database,
                preview.Description, "Success", DurationMilliseconds: timer.ElapsedMilliseconds), cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (SqlBatchExecutionException ex)
        {
            timer.Stop();
            await audit.WriteAsync(new SqlAuditEvent(start, Environment.UserName, profile.Server, profile.Database,
                preview.Description, "Failed", ex.SqlErrorNumber, timer.ElapsedMilliseconds), cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (SqlException ex)
        {
            timer.Stop();
            await audit.WriteAsync(new SqlAuditEvent(start, Environment.UserName, profile.Server, profile.Database,
                preview.Description, "Failed", ex.Number, timer.ElapsedMilliseconds), cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch
        {
            timer.Stop();
            await audit.WriteAsync(new SqlAuditEvent(start, Environment.UserName, profile.Server, profile.Database,
                preview.Description, "Failed", DurationMilliseconds: timer.ElapsedMilliseconds), cancellationToken).ConfigureAwait(false);
            throw;
        }
    }
}
