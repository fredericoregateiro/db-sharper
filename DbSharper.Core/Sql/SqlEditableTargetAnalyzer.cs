using System.Text;

namespace DbSharper.Core.Sql;

public sealed record EditableProjection(
    string? BaseColumnName,
    string? OutputAlias,
    bool IsWildcard,
    bool IsReadOnly);

public sealed record EditableTargetAnalysis(
    bool IsCandidate,
    string? Schema,
    string? Table,
    string? TableAlias,
    bool HasWildcard,
    IReadOnlyList<EditableProjection> Projections,
    string? ReadOnlyReason);

public static class SqlEditableTargetAnalyzer
{
    private enum TokenKind
    {
        Word,
        QuotedIdentifier,
        StringLiteral,
        Symbol
    }

    private readonly record struct Token(TokenKind Kind, string Text, string UnquotedText)
    {
        public bool IsWord(string keyword) =>
            Kind == TokenKind.Word && string.Equals(UnquotedText, keyword, StringComparison.OrdinalIgnoreCase);

        public bool IsSymbol(string sym) =>
            Kind == TokenKind.Symbol && string.Equals(Text, sym, StringComparison.Ordinal);

        public bool IsIdentifier =>
            Kind == TokenKind.QuotedIdentifier
            || (Kind == TokenKind.Word && !char.IsDigit(Text[0]));

        public bool IsOutputAliasCandidate =>
            Kind == TokenKind.QuotedIdentifier
            || (Kind == TokenKind.Word && !char.IsDigit(Text[0]) && !ReservedAliasWords.Contains(UnquotedText));
    }

    private static readonly HashSet<string> ClauseKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "ORDER", "LIMIT", "OFFSET", "FETCH", "FOR",
        "GROUP", "HAVING", "JOIN", "INNER", "LEFT", "RIGHT",
        "FULL", "CROSS", "NATURAL", "STRAIGHT_JOIN", "UNION",
        "INTERSECT", "EXCEPT", "WINDOW", "INTO", "ON", "USING"
    };

    private static readonly HashSet<string> ReservedAliasWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AS", "FROM", "WHERE", "GROUP", "HAVING", "ORDER", "LIMIT",
        "OFFSET", "UNION", "INTERSECT", "EXCEPT", "AND", "OR", "NOT",
        "NULL", "TRUE", "FALSE", "IS", "IN", "LIKE", "ILIKE", "BETWEEN",
        "CASE", "WHEN", "THEN", "ELSE", "END", "OVER", "DISTINCT", "ALL"
    };

    private static readonly HashSet<string> JoinKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "NATURAL", "STRAIGHT_JOIN"
    };

    private static readonly HashSet<string> SetKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "UNION", "INTERSECT", "EXCEPT"
    };

    private static readonly HashSet<string> AggregateFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "COUNT", "SUM", "AVG", "MIN", "MAX"
    };

    public static EditableTargetAnalysis Analyze(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return NonEditable("Only SELECT queries can be edited.");

        var tokens = Tokenize(sql);
        while (tokens.Count > 0 && tokens[^1].IsSymbol(";"))
            tokens.RemoveAt(tokens.Count - 1);

        if (tokens.Any(t => t.IsSymbol(";")))
            return NonEditable("Multi-statement scripts are read-only.");

        if (tokens.Count == 0 || !tokens[0].IsWord("SELECT"))
            return NonEditable("Only SELECT queries can be edited.");

        int projStart = 1;
        if (projStart < tokens.Count && tokens[projStart].IsWord("DISTINCT"))
            return NonEditable("SELECT DISTINCT results are read-only.");

        if (projStart < tokens.Count && tokens[projStart].IsWord("ALL"))
            projStart++;

        int fromIndex = FindTopLevelKeyword(tokens, projStart, "FROM");
        if (fromIndex < 0)
            return NonEditable("Query has no source table.");

        if (fromIndex <= projStart)
            return NonEditable("Query has no selected columns.");

        int pos = fromIndex + 1;
        if (pos >= tokens.Count)
            return NonEditable("Query has no source table.");

        if (tokens[pos].IsSymbol("("))
            return NonEditable("Subquery sources are read-only.");

        if (!TryParseTableReference(tokens, ref pos, out var schema, out var table))
            return NonEditable("Query has no source table.");

        string? tableAlias = null;
        if (pos < tokens.Count)
        {
            if (tokens[pos].IsWord("AS"))
            {
                if (pos + 1 < tokens.Count && tokens[pos + 1].IsIdentifier)
                {
                    tableAlias = tokens[pos + 1].UnquotedText;
                    pos += 2;
                }
            }
            else if (tokens[pos].IsIdentifier && !ClauseKeywords.Contains(tokens[pos].UnquotedText))
            {
                tableAlias = tokens[pos].UnquotedText;
                pos++;
            }
        }

        if (pos < tokens.Count && tokens[pos].IsSymbol(","))
            return NonEditable("Multi-table queries are read-only.");

        int depth = 0;
        for (int i = pos; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.IsSymbol("("))
            {
                depth++;
                continue;
            }
            if (tok.IsSymbol(")"))
            {
                if (depth > 0) depth--;
                continue;
            }
            if (depth != 0 || tok.Kind != TokenKind.Word)
                continue;

            if (JoinKeywords.Contains(tok.UnquotedText))
                return NonEditable("JOIN queries are read-only.");
            if (tok.IsWord("GROUP") || tok.IsWord("HAVING"))
                return NonEditable("Aggregated queries are read-only.");
            if (SetKeywords.Contains(tok.UnquotedText))
                return NonEditable("Set-operation queries are read-only.");
            if (tok.IsWord("WINDOW"))
                return NonEditable("Windowed queries are read-only.");
        }

        var projSlices = SplitTopLevelComma(tokens, projStart, fromIndex);
        if (projSlices.Count == 0)
            return NonEditable("Query has no selected columns.");

        var projections = new List<EditableProjection>(projSlices.Count);
        bool hasWildcard = false;

        foreach (var slice in projSlices)
        {
            if (slice.Count == 0)
                return NonEditable("Invalid projection in SELECT list.");

            if (ContainsAggregateCallWithoutOver(slice))
                return NonEditable("Aggregated queries are read-only.");

            var proj = ParseProjection(slice, schema, table, tableAlias);
            if (proj.IsWildcard)
                hasWildcard = true;

            projections.Add(proj);
        }

        return new EditableTargetAnalysis(
            IsCandidate: true,
            Schema: schema,
            Table: table,
            TableAlias: tableAlias,
            HasWildcard: hasWildcard,
            Projections: projections,
            ReadOnlyReason: null);
    }

    private static EditableTargetAnalysis NonEditable(string reason) =>
        new(false, null, null, null, false, [], reason);

    private static int FindTopLevelKeyword(List<Token> tokens, int startIndex, string keyword)
    {
        int depth = 0;
        for (int i = startIndex; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.IsSymbol("("))
                depth++;
            else if (t.IsSymbol(")"))
            {
                if (depth > 0) depth--;
            }
            else if (depth == 0 && t.IsWord(keyword))
                return i;
        }
        return -1;
    }

    private static bool TryParseTableReference(List<Token> tokens, ref int pos, out string? schema, out string table)
    {
        schema = null;
        table = string.Empty;

        if (pos >= tokens.Count || !tokens[pos].IsIdentifier)
            return false;

        var first = tokens[pos].UnquotedText;
        if (pos + 2 < tokens.Count && tokens[pos + 1].IsSymbol(".") && tokens[pos + 2].IsIdentifier)
        {
            schema = first;
            table = tokens[pos + 2].UnquotedText;
            pos += 3;
            return true;
        }

        table = first;
        pos++;
        return true;
    }

    private static List<List<Token>> SplitTopLevelComma(List<Token> tokens, int start, int end)
    {
        var result = new List<List<Token>>();
        var current = new List<Token>();
        int depth = 0;

        for (int i = start; i < end; i++)
        {
            var tok = tokens[i];
            if (tok.IsSymbol("("))
                depth++;
            else if (tok.IsSymbol(")") && depth > 0)
                depth--;

            if (depth == 0 && tok.IsSymbol(","))
            {
                result.Add(current);
                current = [];
            }
            else
            {
                current.Add(tok);
            }
        }

        if (current.Count > 0 || result.Count > 0)
            result.Add(current);

        return result;
    }

    private static bool ContainsAggregateCallWithoutOver(List<Token> slice)
    {
        int depth = 0;
        for (int i = 0; i < slice.Count; i++)
        {
            var tok = slice[i];
            if (tok.IsSymbol("("))
            {
                depth++;
                continue;
            }
            if (tok.IsSymbol(")"))
            {
                if (depth > 0) depth--;
                continue;
            }

            if (depth == 0
                && tok.Kind == TokenKind.Word
                && AggregateFunctions.Contains(tok.UnquotedText)
                && i + 1 < slice.Count
                && slice[i + 1].IsSymbol("("))
            {
                int callDepth = 1;
                int closeIdx = i + 2;
                while (closeIdx < slice.Count && callDepth > 0)
                {
                    if (slice[closeIdx].IsSymbol("(")) callDepth++;
                    else if (slice[closeIdx].IsSymbol(")")) callDepth--;
                    closeIdx++;
                }

                if (closeIdx < slice.Count && slice[closeIdx].IsWord("OVER"))
                    continue;

                return true;
            }
        }

        return false;
    }

    private static EditableProjection ParseProjection(
        List<Token> slice,
        string? schema,
        string table,
        string? tableAlias)
    {
        if (slice.Count == 1 && slice[0].IsSymbol("*"))
            return new EditableProjection(null, null, IsWildcard: true, IsReadOnly: false);

        if (slice.Count == 3
            && slice[0].IsIdentifier
            && slice[1].IsSymbol(".")
            && slice[2].IsSymbol("*")
            && QualifierMatches(slice[0].UnquotedText, table, tableAlias))
        {
            return new EditableProjection(null, null, IsWildcard: true, IsReadOnly: false);
        }

        int exprEnd = slice.Count;
        string? outputAlias = null;

        if (slice.Count >= 3 && slice[^2].IsWord("AS") && (slice[^1].IsIdentifier || slice[^1].Kind == TokenKind.StringLiteral))
        {
            outputAlias = slice[^1].UnquotedText;
            exprEnd = slice.Count - 2;
        }
        else if (slice.Count >= 2
            && slice[^1].IsOutputAliasCandidate
            && !slice[^2].IsSymbol(".")
            && !IsBinaryOperator(slice[^2])
            && !slice[^2].IsWord("CASE")
            && !slice[^2].IsWord("ELSE")
            && !slice[^2].IsWord("THEN")
            && !slice[^2].IsWord("WHEN"))
        {
            outputAlias = slice[^1].UnquotedText;
            exprEnd = slice.Count - 1;
        }

        if (exprEnd == 1 && slice[0].IsIdentifier)
        {
            return new EditableProjection(
                slice[0].UnquotedText,
                outputAlias ?? slice[0].UnquotedText,
                IsWildcard: false,
                IsReadOnly: false);
        }

        if (exprEnd == 3
            && slice[0].IsIdentifier
            && slice[1].IsSymbol(".")
            && slice[2].IsIdentifier
            && QualifierMatches(slice[0].UnquotedText, table, tableAlias))
        {
            return new EditableProjection(
                slice[2].UnquotedText,
                outputAlias ?? slice[2].UnquotedText,
                IsWildcard: false,
                IsReadOnly: false);
        }

        if (exprEnd == 5
            && slice[0].IsIdentifier
            && slice[1].IsSymbol(".")
            && slice[2].IsIdentifier
            && slice[3].IsSymbol(".")
            && slice[4].IsIdentifier
            && !string.IsNullOrWhiteSpace(schema)
            && string.Equals(slice[0].UnquotedText, schema, StringComparison.OrdinalIgnoreCase)
            && string.Equals(slice[2].UnquotedText, table, StringComparison.OrdinalIgnoreCase))
        {
            return new EditableProjection(
                slice[4].UnquotedText,
                outputAlias ?? slice[4].UnquotedText,
                IsWildcard: false,
                IsReadOnly: false);
        }

        return new EditableProjection(
            BaseColumnName: null,
            OutputAlias: outputAlias,
            IsWildcard: false,
            IsReadOnly: true);
    }

    private static bool QualifierMatches(string qualifier, string table, string? tableAlias)
    {
        if (!string.IsNullOrWhiteSpace(tableAlias)
            && string.Equals(qualifier, tableAlias, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(qualifier, table, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBinaryOperator(Token token)
    {
        if (token.Kind != TokenKind.Symbol)
            return false;

        return token.Text is "+" or "-" or "*" or "/" or "%" or "=" or "<" or ">" or "<=" or ">=" or "<>" or "!=" or "||" or "&" or "|";
    }

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                    i++;
                continue;
            }

            if (ch == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                continue;
            }

            if (ch == '\'')
            {
                int start = i++;
                while (i < len)
                {
                    if (sql[i] == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }
                    if (sql[i] == '\'')
                    {
                        i++;
                        if (i < len && sql[i] == '\'')
                        {
                            i++;
                            continue;
                        }
                        break;
                    }
                    i++;
                }
                var raw = sql[start..i];
                var inner = raw.Length >= 2 ? raw[1..^1].Replace("''", "'", StringComparison.Ordinal) : string.Empty;
                tokens.Add(new Token(TokenKind.StringLiteral, raw, inner));
                continue;
            }

            if (ch == '"')
            {
                var (raw, unquoted, next) = ReadEscapedDelimited(sql, i, '"');
                i = next;
                tokens.Add(new Token(TokenKind.QuotedIdentifier, raw, unquoted));
                continue;
            }

            if (ch == '`')
            {
                var (raw, unquoted, next) = ReadEscapedDelimited(sql, i, '`');
                i = next;
                tokens.Add(new Token(TokenKind.QuotedIdentifier, raw, unquoted));
                continue;
            }

            if (ch == '[')
            {
                var (raw, unquoted, next) = ReadEscapedDelimited(sql, i, ']');
                i = next;
                tokens.Add(new Token(TokenKind.QuotedIdentifier, raw, unquoted));
                continue;
            }

            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '$')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$'))
                    i++;
                var word = sql[start..i];
                tokens.Add(new Token(TokenKind.Word, word, word));
                continue;
            }

            if (i + 1 < len)
            {
                var two = sql.Substring(i, 2);
                if (two is "<=" or ">=" or "<>" or "!=" or "||" or "::")
                {
                    tokens.Add(new Token(TokenKind.Symbol, two, two));
                    i += 2;
                    continue;
                }
            }

            var sym = sql[i].ToString();
            tokens.Add(new Token(TokenKind.Symbol, sym, sym));
            i++;
        }

        return tokens;
    }

    private static (string Raw, string Unquoted, int NextIndex) ReadEscapedDelimited(string sql, int start, char close)
    {
        int i = start + 1;
        int len = sql.Length;
        var sb = new StringBuilder();

        while (i < len)
        {
            if (sql[i] == close)
            {
                if (i + 1 < len && sql[i + 1] == close)
                {
                    sb.Append(close);
                    i += 2;
                    continue;
                }
                i++;
                break;
            }
            sb.Append(sql[i]);
            i++;
        }

        return (sql[start..i], sb.ToString(), i);
    }
}
