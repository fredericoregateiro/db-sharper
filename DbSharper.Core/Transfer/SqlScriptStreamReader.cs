using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;

namespace DbSharper.Core.Transfer;

public static partial class SqlScriptStreamReader
{
    [GeneratedRegex(@"^\s*COPY\b.+\bFROM\s+stdin\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PostgresCopyFromStdinRegex();

    [GeneratedRegex(@"^\s*DELIMITER\s+(\S+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MySqlDelimiterRegex();

    public static async IAsyncEnumerable<string> ReadStatementsAsync(
        TextReader reader,
        DatabaseEngine engine,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var statements = new List<string>();
        await ExecuteScriptAsync(
            reader,
            engine,
            (stmt, _) =>
            {
                statements.Add(stmt);
                return Task.CompletedTask;
            },
            onPostgresCopy: null,
            ct).ConfigureAwait(false);

        foreach (var s in statements)
            yield return s;
    }

    public static async Task ExecuteScriptAsync(
        TextReader reader,
        DatabaseEngine engine,
        Func<string, CancellationToken, Task> onStatement,
        Func<string, Func<TextWriter, CancellationToken, Task>, CancellationToken, Task>? onPostgresCopy = null,
        CancellationToken ct = default)
    {
        bool supportsMySqlExtras = engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb;
        bool supportsPostgresDollar = engine == DatabaseEngine.PostgreSql;

        string delimiter = ";";
        var buffer = new StringBuilder();
        bool inSingleQuote = false;
        bool singleQuoteBackslashEscape = false;
        bool inDoubleQuote = false;
        bool inBacktick = false;
        bool inBlockComment = false;
        bool blockCommentIsExecutable = false;
        string? dollarTag = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

            // Handle standalone DELIMITER directive when outside quotes/comments/current buffer
            if (supportsMySqlExtras
                && !inSingleQuote && !inDoubleQuote && !inBacktick && !inBlockComment && dollarTag is null
                && string.IsNullOrWhiteSpace(buffer.ToString()))
            {
                var delimMatch = MySqlDelimiterRegex().Match(line);
                if (delimMatch.Success)
                {
                    delimiter = delimMatch.Groups[1].Value;
                    buffer.Clear();
                    continue;
                }
            }

            int i = 0;
            int len = line.Length;
            while (i < len)
            {
                char c = line[i];

                if (inBlockComment)
                {
                    if (c == '*' && i + 1 < len && line[i + 1] == '/')
                    {
                        if (blockCommentIsExecutable)
                            buffer.Append("*/");
                        else
                            buffer.Append(' ');

                        inBlockComment = false;
                        blockCommentIsExecutable = false;
                        i += 2;
                        continue;
                    }

                    if (blockCommentIsExecutable)
                        buffer.Append(c);

                    i++;
                    continue;
                }

                if (dollarTag is not null)
                {
                    if (c == '$' && i + dollarTag.Length <= len
                        && line.AsSpan(i, dollarTag.Length).SequenceEqual(dollarTag))
                    {
                        buffer.Append(dollarTag);
                        i += dollarTag.Length;
                        dollarTag = null;
                        continue;
                    }

                    buffer.Append(c);
                    i++;
                    continue;
                }

                if (inSingleQuote)
                {
                    buffer.Append(c);
                    if (singleQuoteBackslashEscape && c == '\\' && i + 1 < len)
                    {
                        buffer.Append(line[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (c == '\'')
                    {
                        if (i + 1 < len && line[i + 1] == '\'')
                        {
                            buffer.Append('\'');
                            i += 2;
                            continue;
                        }
                        inSingleQuote = false;
                        singleQuoteBackslashEscape = false;
                    }

                    i++;
                    continue;
                }

                if (inDoubleQuote)
                {
                    buffer.Append(c);
                    if (c == '"')
                    {
                        if (i + 1 < len && line[i + 1] == '"')
                        {
                            buffer.Append('"');
                            i += 2;
                            continue;
                        }
                        inDoubleQuote = false;
                    }

                    i++;
                    continue;
                }

                if (inBacktick)
                {
                    buffer.Append(c);
                    if (c == '`')
                    {
                        if (i + 1 < len && line[i + 1] == '`')
                        {
                            buffer.Append('`');
                            i += 2;
                            continue;
                        }
                        inBacktick = false;
                    }

                    i++;
                    continue;
                }

                // Outside quotes/comments
                // Line comment --
                if (c == '-' && i + 1 < len && line[i + 1] == '-')
                    break;

                // MySQL # line comment
                if (supportsMySqlExtras && c == '#')
                    break;

                // Block comment /* ... */ or MySQL executable /*! ... */
                if (c == '/' && i + 1 < len && line[i + 1] == '*')
                {
                    inBlockComment = true;
                    blockCommentIsExecutable = supportsMySqlExtras && i + 2 < len && line[i + 2] == '!';
                    if (blockCommentIsExecutable)
                    {
                        buffer.Append("/*!");
                        i += 3;
                    }
                    else
                    {
                        i += 2;
                    }
                    continue;
                }

                // Single-quoted string (with Postgres E'...' support or MySQL backslash escape)
                if (c == '\'')
                {
                    inSingleQuote = true;
                    bool isPostgresEscapePrefix = supportsPostgresDollar
                        && i > 0
                        && (line[i - 1] == 'E' || line[i - 1] == 'e')
                        && (i == 1 || (!char.IsLetterOrDigit(line[i - 2]) && line[i - 2] != '_'));
                    singleQuoteBackslashEscape = supportsMySqlExtras || isPostgresEscapePrefix;
                    buffer.Append(c);
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inDoubleQuote = true;
                    buffer.Append(c);
                    i++;
                    continue;
                }

                if (c == '`')
                {
                    inBacktick = true;
                    buffer.Append(c);
                    i++;
                    continue;
                }

                if (supportsPostgresDollar && c == '$')
                {
                    int tagEnd = TryMatchDollarTag(line, i);
                    if (tagEnd > i)
                    {
                        dollarTag = line[i..tagEnd];
                        buffer.Append(dollarTag);
                        i = tagEnd;
                        continue;
                    }
                }

                // Active delimiter check
                if (delimiter.Length > 0
                    && i + delimiter.Length <= len
                    && line.AsSpan(i, delimiter.Length).SequenceEqual(delimiter))
                {
                    var stmt = ExtractExecutableStatement(buffer, supportsMySqlExtras);
                    buffer.Clear();
                    i += delimiter.Length;

                    if (stmt is not null)
                    {
                        if (engine == DatabaseEngine.PostgreSql
                            && onPostgresCopy is not null
                            && PostgresCopyFromStdinRegex().IsMatch(stmt))
                        {
                            // Ensure nothing remains on the line after ';' or ignore whitespace
                            await onPostgresCopy(
                                stmt,
                                (writer, copyCt) => StreamCopyLinesAsync(reader, writer, copyCt),
                                ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await onStatement(stmt, ct).ConfigureAwait(false);
                        }
                    }

                    continue;
                }

                buffer.Append(c);
                i++;
            }

            if (buffer.Length > 0)
                buffer.Append('\n');
        }

        var trailing = ExtractExecutableStatement(buffer, supportsMySqlExtras);
        if (trailing is not null)
            await onStatement(trailing, ct).ConfigureAwait(false);
    }

    private static async Task StreamCopyLinesAsync(TextReader reader, TextWriter writer, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var dataLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (dataLine is null || dataLine == @"\.")
                break;

            await writer.WriteLineAsync(dataLine.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    private static string? ExtractExecutableStatement(StringBuilder buffer, bool supportsMySqlExtras)
    {
        if (buffer.Length == 0)
            return null;

        var raw = buffer.ToString().Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (supportsMySqlExtras && raw.Contains("/*!", StringComparison.Ordinal))
            return raw;

        var stripped = SqlDialectHelper.StripLeadingCommentsAndWhitespace(raw);
        return string.IsNullOrWhiteSpace(stripped) ? null : raw;
    }

    private static int TryMatchDollarTag(string line, int start)
    {
        int i = start + 1;
        int len = line.Length;
        if (i < len && line[i] == '$')
            return i + 1; // $$

        if (i < len && (char.IsLetter(line[i]) || line[i] == '_'))
        {
            i++;
            while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                i++;
            if (i < len && line[i] == '$')
                return i + 1;
        }

        return -1;
    }
}
