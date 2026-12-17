using System.Text;

namespace DbSharper.Core.Sql;

public static class SqlFormatter
{
    private static readonly HashSet<string> UppercaseKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "DISTINCT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS", "NULL",
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON",
        "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "LIMIT", "OFFSET",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE",
        "CREATE", "TABLE", "ALTER", "DROP", "TRUNCATE", "INDEX",
        "AS", "CASE", "WHEN", "THEN", "ELSE", "END", "EXISTS", "BETWEEN", "LIKE",
        "UNION", "ALL", "WITH", "EXPLAIN", "ANALYZE", "BEGIN", "COMMIT", "ROLLBACK"
    };

    private static readonly HashSet<string> NewlineBeforeKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "JOIN",
        "GROUP", "HAVING", "ORDER", "LIMIT", "OFFSET", "UNION", "VALUES", "SET"
    };

    public static string Format(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return string.Empty;

        var tokens = Tokenize(sql);
        var sb = new StringBuilder(sql.Length + 32);
        bool atLineStart = true;
        int parenDepth = 0;

        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.Whitespace)
                continue;

            if (token.Kind == TokenKind.Comment)
            {
                if (!atLineStart) sb.Append(' ');
                sb.Append(token.Text.TrimEnd());
                sb.AppendLine();
                atLineStart = true;
                continue;
            }

            if (token.Kind == TokenKind.Symbol)
            {
                if (token.Text == "(")
                {
                    if (!atLineStart && i > 0 && tokens[i - 1].Kind == TokenKind.Word)
                    {
                        // Keep function calls tight, space before subqueries
                        var prev = tokens[i - 1].Text;
                        if (UppercaseKeywords.Contains(prev))
                            sb.Append(' ');
                    }
                    sb.Append('(');
                    parenDepth++;
                    atLineStart = false;
                    continue;
                }
                if (token.Text == ")")
                {
                    if (parenDepth > 0) parenDepth--;
                    sb.Append(')');
                    atLineStart = false;
                    continue;
                }
                if (token.Text == ",")
                {
                    sb.Append(", ");
                    atLineStart = false;
                    continue;
                }
                if (token.Text == ";")
                {
                    sb.Append(';');
                    sb.AppendLine();
                    sb.AppendLine();
                    atLineStart = true;
                    continue;
                }
                if (token.Text == ".")
                {
                    sb.Append('.');
                    atLineStart = false;
                    continue;
                }
            }

            var text = token.Kind == TokenKind.Word && UppercaseKeywords.Contains(token.Text)
                ? token.Text.ToUpperInvariant()
                : token.Text;

            bool isNewlineClause = parenDepth == 0
                && token.Kind == TokenKind.Word
                && NewlineBeforeKeywords.Contains(token.Text)
                && !(token.Text.Equals("JOIN", StringComparison.OrdinalIgnoreCase) && IsJoinModifier(PreviousNonWs(tokens, i)));

            if (isNewlineClause && !atLineStart)
            {
                sb.AppendLine();
                atLineStart = true;
            }
            else if (!atLineStart && !(i > 0 && PreviousNonWs(tokens, i)?.Text is "(" or "."))
            {
                sb.Append(' ');
            }

            sb.Append(text);
            atLineStart = false;
        }

        return sb.ToString().Trim();
    }

    private static bool IsJoinModifier(Token? prev) =>
        prev is { Kind: TokenKind.Word } &&
        prev.Value.Text.ToUpperInvariant() is "INNER" or "LEFT" or "RIGHT" or "FULL" or "OUTER" or "CROSS";

    private static Token? PreviousNonWs(List<Token> tokens, int idx)
    {
        for (int j = idx - 1; j >= 0; j--)
        {
            if (tokens[j].Kind != TokenKind.Whitespace)
                return tokens[j];
        }
        return null;
    }

    private enum TokenKind { Word, LiteralOrQuoted, Symbol, Comment, Whitespace }
    private readonly record struct Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string sql)
    {
        var list = new List<Token>();
        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(sql[i])) i++;
                list.Add(new Token(TokenKind.Whitespace, sql[s..i]));
                continue;
            }
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                int s = i;
                while (i < len && sql[i] != '\n') i++;
                list.Add(new Token(TokenKind.Comment, sql[s..i]));
                continue;
            }
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                int s = i;
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = Math.Min(i + 2, len);
                list.Add(new Token(TokenKind.Comment, sql[s..i]));
                continue;
            }
            if (c is '\'' or '"' or '`')
            {
                int s = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == c)
                    {
                        if (i + 1 < len && sql[i + 1] == c) { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                list.Add(new Token(TokenKind.LiteralOrQuoted, sql[s..i]));
                continue;
            }
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                int s = i;
                while (i < len && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                list.Add(new Token(TokenKind.Word, sql[s..i]));
                continue;
            }

            list.Add(new Token(TokenKind.Symbol, sql[i].ToString()));
            i++;
        }

        return list;
    }
}
