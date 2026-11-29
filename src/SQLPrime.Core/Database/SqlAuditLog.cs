using System.Text.Json;

namespace SQLPrime.Core.Database;

public sealed record SqlAuditEvent(DateTimeOffset TimestampUtc, string User, string Instance, string? Database,
    string Operation, string Outcome, int? SqlErrorNumber = null, long? DurationMilliseconds = null);

/// <summary>Append-only JSONL audit log. Never include passwords or raw SQL text in events.</summary>
public sealed class SqlAuditLog
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public SqlAuditLog(string path) => _path = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));

    public async Task WriteAsync(SqlAuditEvent entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(_path, JsonSerializer.Serialize(entry) + Environment.NewLine, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
