using System.Data;
using Microsoft.Data.SqlClient;

namespace SQLPrime.Core.Database;

public sealed record SqlExecutionResult(IReadOnlyList<DataTable> ResultSets, int RecordsAffected, TimeSpan Duration);

/// <summary>Executes T-SQL scripts, splitting client-side GO batches on one connection/session.</summary>
public sealed class SqlQueryExecutor
{
    public async Task<SqlExecutionResult> ExecuteAsync(SqlConnectionProfile profile, string sql,
        string? password = null, int commandTimeoutSeconds = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(sql)) throw new ArgumentException("La consulta está vacía.", nameof(sql));
        if (commandTimeoutSeconds is < 0 or > 86400) throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));

        var batches = SqlBatchParser.Parse(sql);
        if (batches.Count == 0) throw new ArgumentException("El script no contiene ningún lote SQL para ejecutar.", nameof(sql));

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var resultSets = new List<DataTable>();
        var affected = 0;
        await using var connection = new SqlConnection(profile.Build(password).ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        foreach (var batch in batches)
        {
            for (var repetition = 0; repetition < batch.RepeatCount; repetition++)
            {
                await using var command = new SqlCommand(batch.Text, connection) { CommandTimeout = commandTimeoutSeconds };
                try
                {
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    do
                    {
                        if (reader.FieldCount > 0)
                        {
                            var table = new DataTable();
                            for (var i = 0; i < reader.FieldCount; i++)
                            {
                                var original = reader.GetName(i);
                                var name = string.IsNullOrWhiteSpace(original) ? $"Column{i + 1}" : original;
                                var candidate = name;
                                var suffix = 2;
                                while (table.Columns.Contains(candidate)) candidate = $"{name}_{suffix++}";
                                table.Columns.Add(candidate, typeof(object));
                            }
                            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            {
                                var row = table.NewRow();
                                for (var i = 0; i < reader.FieldCount; i++) row[i] = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
                                table.Rows.Add(row);
                            }
                            resultSets.Add(table);
                        }
                    } while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
                    if (reader.RecordsAffected > 0) affected += reader.RecordsAffected;
                }
                catch (SqlException ex)
                {
                    throw new SqlBatchExecutionException(ex, batch.StartLine);
                }
            }
        }

        timer.Stop();
        return new SqlExecutionResult(resultSets, affected, timer.Elapsed);
    }
}

/// <summary>SQL Server batch failure with the original script line number restored after GO splitting.</summary>
public sealed class SqlBatchExecutionException : Exception
{
    public int SqlErrorNumber { get; }
    public int ScriptLineNumber { get; }
    public SqlBatchExecutionException(SqlException innerException, int batchStartLine)
        : base(innerException.Message, innerException)
    {
        SqlErrorNumber = innerException.Number;
        var errorLine = innerException.Errors.Count > 0 ? innerException.Errors[0].LineNumber : 0;
        ScriptLineNumber = errorLine > 0 ? batchStartLine + errorLine - 1 : batchStartLine;
    }
}
