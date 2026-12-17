namespace DbSharper.Core.Sql;

public readonly record struct SqlStatementSpan(int Start, int Length, string Text);

public static class SqlStatementSplitter
{
    public static IReadOnlyList<SqlStatementSpan> Split(string sql)
    {
        var results = new List<SqlStatementSpan>();
        if (string.IsNullOrWhiteSpace(sql))
            return results;

        int start = 0;
        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];

            // Line comment -- ...
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                    i++;
                continue;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                continue;
            }

            // Single-quoted string
            if (c == '\'')
            {
                i = SkipQuoted(sql, i, '\'');
                continue;
            }

            // Double-quoted identifier
            if (c == '"')
            {
                i = SkipQuoted(sql, i, '"');
                continue;
            }

            // Backtick identifier
            if (c == '`')
            {
                i = SkipQuoted(sql, i, '`');
                continue;
            }

            // PostgreSQL dollar-quoted block $tag$...$tag$
            if (c == '$')
            {
                var tagEnd = TryMatchDollarTag(sql, i);
                if (tagEnd > i)
                {
                    var tag = sql[i..tagEnd];
                    int closeIdx = sql.IndexOf(tag, tagEnd, StringComparison.Ordinal);
                    if (closeIdx >= 0)
                    {
                        i = closeIdx + tag.Length;
                        continue;
                    }
                }
            }

            if (c == ';')
            {
                AddIfNonEmpty(sql, start, i, results);
                start = i + 1;
            }

            i++;
        }

        if (start < len)
            AddIfNonEmpty(sql, start, len, results);

        return results;
    }

    public static string GetStatementAtCaret(string sql, int caretOffset)
    {
        var spans = Split(sql);
        if (spans.Count == 0)
            return string.Empty;

        int clamped = Math.Clamp(caretOffset, 0, sql.Length);

        foreach (var span in spans)
        {
            if (clamped >= span.Start && clamped <= span.Start + span.Length)
                return span.Text;
        }

        // Caret may be in whitespace/semicolon after a statement
        SqlStatementSpan? preceding = null;
        foreach (var span in spans)
        {
            if (span.Start <= clamped)
                preceding = span;
            else
                break;
        }

        return preceding?.Text ?? spans[0].Text;
    }

    public static IReadOnlyDictionary<int, SqlStatementSpan> GetStatementsByStartLine(string sql)
    {
        var result = new Dictionary<int, SqlStatementSpan>();
        if (string.IsNullOrWhiteSpace(sql))
            return result;

        var spans = Split(sql);
        if (spans.Count == 0)
            return result;

        int currentOffset = 0;
        int currentLine = 1;

        foreach (var span in spans)
        {
            int tokenOffset = SqlDialectHelper.FindFirstExecutableIndex(sql, span.Start, span.Start + span.Length);
            if (tokenOffset >= span.Start + span.Length)
                continue;

            while (currentOffset < tokenOffset)
            {
                char ch = sql[currentOffset];
                if (ch == '\r')
                {
                    currentLine++;
                    if (currentOffset + 1 < tokenOffset && sql[currentOffset + 1] == '\n')
                        currentOffset++;
                }
                else if (ch == '\n')
                {
                    currentLine++;
                }
                currentOffset++;
            }

            result.TryAdd(currentLine, span);
        }

        return result;
    }

    private static void AddIfNonEmpty(string sql, int start, int end, List<SqlStatementSpan> results)
    {
        int s = start;
        int e = end;
        while (s < e && char.IsWhiteSpace(sql[s])) s++;
        while (e > s && char.IsWhiteSpace(sql[e - 1])) e--;

        if (e > s)
        {
            var text = sql[s..e];
            if (!string.IsNullOrWhiteSpace(SqlDialectHelper.StripLeadingCommentsAndWhitespace(text)))
                results.Add(new SqlStatementSpan(s, e - s, text));
        }
    }

    private static int SkipQuoted(string sql, int start, char quote)
    {
        int i = start + 1;
        int len = sql.Length;
        while (i < len)
        {
            if (sql[i] == '\\' && quote == '\'' && i + 1 < len)
            {
                // Peek: only treat backslash as escape if next char isn't quote followed by anything ambiguous;
                // standard '' still handled below. Skip escaped char cleanly.
                i += 2;
                continue;
            }
            if (sql[i] == quote)
            {
                if (i + 1 < len && sql[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static int TryMatchDollarTag(string sql, int start)
    {
        int i = start + 1;
        int len = sql.Length;
        if (i < len && sql[i] == '$')
            return i + 1; // $$

        if (i < len && (char.IsLetter(sql[i]) || sql[i] == '_'))
        {
            i++;
            while (i < len && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
                i++;
            if (i < len && sql[i] == '$')
                return i + 1;
        }
        return -1;
    }
}
