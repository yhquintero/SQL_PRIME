using System.Data;
using Microsoft.Data.SqlClient;

namespace SQLPrime.Core.Database;

/// <summary>Read-only SQL Server discovery and activity queries.</summary>
public sealed class SqlServerAdminService
{
    private readonly SqlQueryExecutor _executor;
    public SqlServerAdminService(SqlQueryExecutor? executor = null) => _executor = executor ?? new SqlQueryExecutor();

    public Task<SqlExecutionResult> ListDatabasesAsync(SqlConnectionProfile profile, string? password = null, CancellationToken token = default) =>
        _executor.ExecuteAsync(profile with { Database = "master" },
            "SELECT name, state_desc, recovery_model_desc, user_access_desc FROM sys.databases ORDER BY name;", password, cancellationToken: token);

    public Task<SqlExecutionResult> ListObjectsAsync(SqlConnectionProfile profile, string? password = null, CancellationToken token = default) =>
        _executor.ExecuteAsync(profile,
            "SELECT s.name AS schema_name, o.name, o.type_desc FROM sys.objects AS o JOIN sys.schemas AS s ON s.schema_id=o.schema_id WHERE o.is_ms_shipped=0 ORDER BY o.type_desc,s.name,o.name;", password, cancellationToken: token);

    public Task<SqlExecutionResult> GetActivityAsync(SqlConnectionProfile profile, string? password = null, CancellationToken token = default) =>
        _executor.ExecuteAsync(profile with { Database = "master" },
            "SELECT r.session_id,r.status,r.command,r.wait_type,r.blocking_session_id,r.cpu_time,r.total_elapsed_time,DB_NAME(r.database_id) AS database_name,SUBSTRING(t.text,(r.statement_start_offset/2)+1,((CASE r.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE r.statement_end_offset END-r.statement_start_offset)/2)+1) AS statement_text FROM sys.dm_exec_requests r CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) t WHERE r.session_id<>@@SPID ORDER BY r.total_elapsed_time DESC;", password, cancellationToken: token);

    public static string BuildKillPreview(int sessionId)
    {
        if (sessionId <= 0) throw new ArgumentOutOfRangeException(nameof(sessionId));
        return $"KILL {sessionId};";
    }
}
