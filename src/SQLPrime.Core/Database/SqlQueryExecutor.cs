using System.Data;
using Microsoft.Data.SqlClient;

namespace SQLPrime.Core.Database;

public sealed record SqlExecutionResult(IReadOnlyList<DataTable> ResultSets, int RecordsAffected, TimeSpan Duration);

/// <summary>SQL execution boundary. Creates a fresh connection per operation and preserves SQL error numbers.</summary>
public sealed class SqlQueryExecutor
{
    public async Task<SqlExecutionResult> ExecuteAsync(SqlConnectionProfile profile, string sql,
        string? password = null, int commandTimeoutSeconds = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(sql)) throw new ArgumentException("La consulta está vacía.", nameof(sql));
        if (commandTimeoutSeconds is < 0 or > 86400) throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        await using var connection = new SqlConnection(profile.Build(password).ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = commandTimeoutSeconds };
        var sets = new List<DataTable>();
        var affected = 0;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            do
            {
                if (reader.FieldCount > 0)
                {
                    var table = new DataTable();
                    for (var i = 0; i < reader.FieldCount; i++) table.Columns.Add(reader.GetName(i), typeof(object));
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var row = table.NewRow();
                        for (var i = 0; i < reader.FieldCount; i++) row[i] = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
                        table.Rows.Add(row);
                    }
                    sets.Add(table);
                }
                else if (reader.RecordsAffected > 0) affected += reader.RecordsAffected;
            } while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            if (reader.RecordsAffected > 0) affected = reader.RecordsAffected;
        }
        timer.Stop();
        return new SqlExecutionResult(sets, affected, timer.Elapsed);
    }
}
