using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public static class SqlScriptPreprocessor
{
    public static string PrepareForServerExecution(string sql, DatabaseEngine engine)
    {
        if (string.IsNullOrEmpty(sql) || engine is not (DatabaseEngine.MySql or DatabaseEngine.MariaDb))
            return sql;

        if (!sql.Contains("DELIMITER", StringComparison.OrdinalIgnoreCase))
            return sql;

        var sb = new StringBuilder(sql.Length);
        string delimiter = ";";
        bool atLineStart = true;
        bool matchedAnyDirective = false;
        int lineStartOutputIndex = 0;

        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];

            // Line breaks (preserve verbatim so server error line numbers match the editor)
            if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < len && sql[i + 1] == '\n')
                {
                    sb.Append("\r\n");
                    i += 2;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
                atLineStart = true;
                lineStartOutputIndex = sb.Length;
                continue;
            }

            // Horizontal whitespace (preserve atLineStart)
            if (c is ' ' or '\t')
            {
                sb.Append(c);
                i++;
                continue;
            }

            // Standalone DELIMITER <delim> directive (MySQL/MariaDB client-side directive)
            if (atLineStart && TryConsumeDelimiterDirective(sql, i, out string newDelimiter, out int nextIndex, out int eolStart, out int eolLength))
            {
                matchedAnyDirective = true;
                delimiter = newDelimiter;

                // Strip leading horizontal whitespace on the directive line, keeping the line ending.
                sb.Length = lineStartOutputIndex;
                if (eolLength > 0)
                    sb.Append(sql, eolStart, eolLength);

                i = nextIndex;
                atLineStart = true;
                lineStartOutputIndex = sb.Length;
                continue;
            }

            // Line comment -- ... (do not consume '\n')
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                int start = i;
                i += 2;
                while (i < len && sql[i] != '\n' && sql[i] != '\r')
                    i++;
                sb.Append(sql, start, i - start);
                atLineStart = false;
                continue;
            }

            // MySQL/MariaDB # line comment (do not consume '\n')
            if (c == '#')
            {
                int start = i;
                i++;
                while (i < len && sql[i] != '\n' && sql[i] != '\r')
                    i++;
                sb.Append(sql, start, i - start);
                atLineStart = false;
                continue;
            }

            // Block comment /* ... */ (including executable /*! ... */)
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                int start = i;
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                sb.Append(sql, start, i - start);
                atLineStart = false;
                continue;
            }

            // Quoted literals and identifiers (copy verbatim)
            if (c is '\'' or '"' or '`')
            {
                int start = i;
                i = SkipQuoted(sql, i, c);
                sb.Append(sql, start, i - start);
                atLineStart = false;
                continue;
            }

            // Active custom delimiter -> normalize to ';'
            if (delimiter != ";"
                && i + delimiter.Length <= len
                && sql.AsSpan(i, delimiter.Length).SequenceEqual(delimiter))
            {
                if (GetLastNonWhitespaceChar(sb) != ';')
                    sb.Append(';');

                i += delimiter.Length;
                atLineStart = false;
                continue;
            }

            sb.Append(c);
            atLineStart = false;
            i++;
        }

        return matchedAnyDirective ? sb.ToString() : sql;
    }

    private static char GetLastNonWhitespaceChar(StringBuilder sb)
    {
        for (int i = sb.Length - 1; i >= 0; i--)
        {
            char ch = sb[i];
            if (!char.IsWhiteSpace(ch))
                return ch;
        }
        return '\0';
    }

    private static int SkipQuoted(string sql, int start, char quote)
    {
        int i = start + 1;
        int len = sql.Length;
        while (i < len)
        {
            if (sql[i] == '\\' && quote is '\'' or '"' && i + 1 < len)
            {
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

    private static bool TryConsumeDelimiterDirective(
        string sql,
        int start,
        out string newDelimiter,
        out int nextIndex,
        out int eolStart,
        out int eolLength)
    {
        newDelimiter = string.Empty;
        nextIndex = start;
        eolStart = 0;
        eolLength = 0;

        const string keyword = "DELIMITER";
        int len = sql.Length;
        if (start + keyword.Length > len
            || !sql.AsSpan(start, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int i = start + keyword.Length;
        int wsStart = i;
        while (i < len && sql[i] is ' ' or '\t')
            i++;

        if (i == wsStart || i >= len || sql[i] is '\r' or '\n')
            return false;

        int delimStart = i;
        while (i < len && !char.IsWhiteSpace(sql[i]))
            i++;

        int delimEnd = i;
        if (delimEnd == delimStart)
            return false;

        while (i < len && sql[i] is ' ' or '\t')
            i++;

        if (i < len && sql[i] is not ('\r' or '\n'))
            return false;

        if (i < len)
        {
            eolStart = i;
            if (sql[i] == '\r')
            {
                i++;
                if (i < len && sql[i] == '\n')
                {
                    i++;
                    eolLength = 2;
                }
                else
                {
                    eolLength = 1;
                }
            }
            else if (sql[i] == '\n')
            {
                i++;
                eolLength = 1;
            }
        }

        newDelimiter = sql[delimStart..delimEnd];
        nextIndex = i;
        return true;
    }
}
