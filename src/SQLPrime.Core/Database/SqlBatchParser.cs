using System.Text;
using System.Text.RegularExpressions;

namespace SQLPrime.Core.Database;

/// <summary>One T-SQL batch delimited by a client-side GO command.</summary>
public sealed record SqlScriptBatch(string Text, int StartLine, int RepeatCount);

/// <summary>Parses standalone SSMS-style GO separators. GO is a client directive, never server-side T-SQL.</summary>
public static class SqlBatchParser
{
    private static readonly Regex GoLine = new(@"^\s*GO(?:\s+(?<tail>.*))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyList<SqlScriptBatch> Parse(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = new List<SqlScriptBatch>();
        var current = new StringBuilder();
        var lineNumber = 0;
        var batchStartLine = 1;
        var blockCommentDepth = 0;
        var quoteState = '\0'; // ', ", or [

        using var reader = new StringReader(script);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (blockCommentDepth == 0 && quoteState == '\0')
            {
                var match = GoLine.Match(line);
                if (match.Success)
                {
                    var tail = match.Groups["tail"].Success ? match.Groups["tail"].Value : string.Empty;
                    var lineComment = tail.IndexOf("--", StringComparison.Ordinal);
                    if (lineComment >= 0) tail = tail[..lineComment];
                    tail = tail.Trim();
                    var repeat = 1;
                    if (tail.Length > 0 && (!int.TryParse(tail, out repeat) || repeat is < 1 or > 1000))
                        throw new FormatException($"GO inválido en la línea {lineNumber}. Use GO o GO seguido de un número entre 1 y 1000.");

                    AddBatchIfNotEmpty(batches, current, batchStartLine, repeat);
                    current.Clear();
                    batchStartLine = lineNumber + 1;
                    continue;
                }
            }

            current.AppendLine(line);
            UpdateLexicalState(line, ref quoteState, ref blockCommentDepth);
        }

        AddBatchIfNotEmpty(batches, current, batchStartLine, 1);
        return batches;
    }

    private static void AddBatchIfNotEmpty(List<SqlScriptBatch> batches, StringBuilder content, int startLine, int repeat)
    {
        var text = content.ToString();
        if (!string.IsNullOrWhiteSpace(text)) batches.Add(new SqlScriptBatch(text, startLine, repeat));
    }

    private static void UpdateLexicalState(string line, ref char quoteState, ref int blockCommentDepth)
    {
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            var next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (blockCommentDepth > 0)
            {
                if (ch == '/' && next == '*') { blockCommentDepth++; i++; }
                else if (ch == '*' && next == '/') { blockCommentDepth--; i++; }
                continue;
            }

            if (quoteState == '\'')
            {
                if (ch == '\'' && next == '\'') i++;
                else if (ch == '\'') quoteState = '\0';
                continue;
            }
            if (quoteState == '"')
            {
                if (ch == '"' && next == '"') i++;
                else if (ch == '"') quoteState = '\0';
                continue;
            }
            if (quoteState == '[')
            {
                if (ch == ']' && next == ']') i++;
                else if (ch == ']') quoteState = '\0';
                continue;
            }

            if (ch == '-' && next == '-') break;
            if (ch == '/' && next == '*') { blockCommentDepth = 1; i++; }
            else if (ch == '\'') quoteState = '\'';
            else if (ch == '"') quoteState = '"';
            else if (ch == '[') quoteState = '[';
        }
    }
}
