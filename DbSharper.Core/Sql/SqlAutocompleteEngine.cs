using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public sealed record SqlCompletionSuggestion(
    string InsertText,
    string DisplayText,
    string Description,
    CompletionItemKind Kind,
    int Priority = 0);

public sealed record SqlCompletionInsertion(string Text, int CaretOffset);

public static partial class SqlAutocompleteEngine
{
    public static SqlCompletionInsertion CreateCompletionInsertion(
        SqlCompletionSuggestion suggestion,
        char? nextChar = null)
    {
        var insertText = suggestion.InsertText;

        if (suggestion.Kind == CompletionItemKind.Function &&
            insertText.EndsWith("()", StringComparison.Ordinal))
        {
            return new SqlCompletionInsertion(insertText, insertText.Length - 1);
        }

        if (insertText.EndsWith(' '))
        {
            return new SqlCompletionInsertion(insertText, insertText.Length);
        }

        if (nextChar is ' ' or '\t')
        {
            return new SqlCompletionInsertion(insertText, insertText.Length + 1);
        }

        var textWithSpace = insertText + " ";
        return new SqlCompletionInsertion(textWithSpace, textWithSpace.Length);
    }

    private static readonly string[] Keywords =
    [
        "SELECT", "DISTINCT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS", "NULL",
        "JOIN", "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL OUTER JOIN", "CROSS JOIN", "ON",
        "GROUP BY", "HAVING", "ORDER BY", "ASC", "DESC", "LIMIT", "OFFSET",
        "INSERT INTO", "VALUES", "UPDATE", "SET", "DELETE FROM",
        "CREATE TABLE", "ALTER TABLE", "DROP TABLE", "CREATE INDEX",
        "AS", "CASE", "WHEN", "THEN", "ELSE", "END", "EXISTS", "BETWEEN", "LIKE", "UNION", "UNION ALL",
        "WITH", "EXPLAIN", "ANALYZE", "PRAGMA"
    ];

    private static readonly string[] Functions =
    [
        "COUNT(*)", "SUM()", "AVG()", "MIN()", "MAX()", "COALESCE()", "NULLIF()",
        "LOWER()", "UPPER()", "LENGTH()", "TRIM()", "SUBSTR()", "CAST()", "CURRENT_TIMESTAMP"
    ];

    private static readonly HashSet<string> ReservedClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL",
        "STRAIGHT_JOIN", "ON", "USING", "GROUP", "ORDER", "HAVING", "LIMIT", "OFFSET",
        "FETCH", "FOR", "UNION", "INTERSECT", "EXCEPT", "SET", "VALUES", "SELECT", "INTO",
        "WINDOW", "RETURNING", "AND", "OR", "WHEN", "THEN", "ELSE", "END"
    };

    private static readonly HashSet<string> UpdateModifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ONLY", "LOW_PRIORITY", "IGNORE"
    };

    private enum SqlTokenKind
    {
        Word,
        QuotedIdentifier,
        StringLiteral,
        Symbol
    }

    private readonly record struct SqlToken(
        SqlTokenKind Kind,
        string RawText,
        string UnquotedText,
        int Start,
        int End,
        bool IsClosed)
    {
        public bool IsWord(string keyword) =>
            Kind == SqlTokenKind.Word && UnquotedText.Equals(keyword, StringComparison.OrdinalIgnoreCase);

        public bool IsSymbol(string sym) =>
            Kind == SqlTokenKind.Symbol && string.Equals(RawText, sym, StringComparison.Ordinal);

        public bool IsIdentifier =>
            Kind == SqlTokenKind.QuotedIdentifier
            || (Kind == SqlTokenKind.Word && RawText.Length > 0 && !char.IsDigit(RawText[0]));
    }

    private sealed class TableScope
    {
        public Dictionary<string, TableInfo> AliasMap { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<TableInfo> ReferencedTables { get; } = [];
        public List<(TableInfo Table, string? Alias)> References { get; } = [];
    }

    private enum SqlCompletionContext
    {
        General,
        TableReference,
        ColumnExpression,
        ClauseTransition
    }

    private enum ClauseKind
    {
        From,
        Join,
        Update,
        Into,
        DdlTable,
        ColumnExpression,
        ClauseTransition
    }

    public static IReadOnlyList<SqlCompletionSuggestion> GetSuggestions(
        string sql,
        int caretOffset,
        DatabaseSchema? schema)
    {
        if (string.IsNullOrEmpty(sql))
            sql = string.Empty;

        int clampedCaret = Math.Clamp(caretOffset, 0, sql.Length);
        var (fullStatement, beforeCaret) = GetStatementContext(sql, clampedCaret);

        var (tokensBeforeCaret, endsInUnclosedStringOrComment) = Tokenize(beforeCaret);
        if (endsInUnclosedStringOrComment)
            return [];

        var allTables = schema?.AllTables().ToList() ?? [];
        var tableLookup = BuildTableLookup(allTables);
        var (statementTokens, _) = Tokenize(fullStatement);
        var scope = ExtractTableScope(statementTokens, tableLookup);

        // 1. Dot-completion: e.g. "u.", "users.", "`billing.billing_numbers`.", "public.users.", "public."
        if (TryGetDotSuggestions(beforeCaret, tokensBeforeCaret, scope, tableLookup, schema, out var dotSuggestions))
            return dotSuggestions;

        // 2. Current prefix & context tokens
        bool endsWithWhitespace = beforeCaret.Length > 0 && char.IsWhiteSpace(beforeCaret[^1]);
        string prefix = string.Empty;
        int contextTokenCount = tokensBeforeCaret.Count;

        if (!endsWithWhitespace && tokensBeforeCaret.Count > 0)
        {
            var last = tokensBeforeCaret[^1];
            if (last.End == beforeCaret.Length
                && (last.Kind == SqlTokenKind.Word
                    || (last.Kind == SqlTokenKind.QuotedIdentifier && !last.IsClosed)))
            {
                prefix = last.UnquotedText;
                contextTokenCount = tokensBeforeCaret.Count - 1;
            }
        }

        var contextTokens = contextTokenCount == tokensBeforeCaret.Count
            ? tokensBeforeCaret
            : tokensBeforeCaret.GetRange(0, contextTokenCount);

        var suggestions = new List<SqlCompletionSuggestion>();

        // 3. FK JOIN ON suggestions: "... JOIN orders o " or "... JOIN orders ON "
        if (schema is not null)
            AddJoinSuggestions(contextTokens, endsWithWhitespace, prefix, scope, tableLookup, suggestions);

        // 4. Clause-aware suggestions
        var clauseContext = DetermineClauseContext(contextTokens);

        switch (clauseContext)
        {
            case SqlCompletionContext.TableReference:
                foreach (var t in allTables)
                {
                    if (MatchesPrefix(t.Name, prefix))
                    {
                        suggestions.Add(new SqlCompletionSuggestion(
                            t.Name,
                            t.Name,
                            t.IsView ? $"View ({t.Schema})" : $"Table ({t.Columns.Count} cols)",
                            t.IsView ? CompletionItemKind.View : CompletionItemKind.Table,
                            Priority: 90));
                    }
                }
                break;

            case SqlCompletionContext.ColumnExpression:
                foreach (var table in scope.ReferencedTables)
                {
                    foreach (var col in table.Columns)
                    {
                        if (MatchesPrefix(col.Name, prefix))
                        {
                            suggestions.Add(new SqlCompletionSuggestion(
                                col.Name,
                                col.Name,
                                $"{col.DataType} ({table.Name})",
                                CompletionItemKind.Column,
                                Priority: 80));
                        }
                    }
                }
                AddKeywordsAndFunctions(prefix, suggestions);
                break;

            case SqlCompletionContext.ClauseTransition:
            case SqlCompletionContext.General:
                AddKeywordsAndFunctions(prefix, suggestions);
                break;
        }

        return suggestions
            .GroupBy(s => s.InsertText, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.Priority).First())
            .OrderByDescending(s => s.Priority)
            .ThenByDescending(s => !string.IsNullOrEmpty(prefix)
                && s.DisplayText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.DisplayText, StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();
    }

    private static void AddKeywordsAndFunctions(string prefix, List<SqlCompletionSuggestion> suggestions)
    {
        foreach (var kw in Keywords)
        {
            if (MatchesPrefix(kw, prefix))
                suggestions.Add(new SqlCompletionSuggestion(kw, kw, "SQL Keyword", CompletionItemKind.Keyword, Priority: 50));
        }

        foreach (var fn in Functions)
        {
            if (MatchesPrefix(fn, prefix))
                suggestions.Add(new SqlCompletionSuggestion(fn, fn, "SQL Function", CompletionItemKind.Function, Priority: 40));
        }
    }

    private static (string FullStatement, string BeforeCaret) GetStatementContext(string sql, int clampedCaret)
    {
        var spans = SqlStatementSplitter.Split(sql);
        if (spans.Count == 0)
            return (string.Empty, string.Empty);

        foreach (var span in spans)
        {
            if (clampedCaret >= span.Start && clampedCaret <= span.Start + span.Length)
                return (span.Text, span.Text[..(clampedCaret - span.Start)]);
        }

        SqlStatementSpan? preceding = null;
        foreach (var span in spans)
        {
            if (span.Start <= clampedCaret)
                preceding = span;
            else
                break;
        }

        if (preceding is null)
            return (string.Empty, string.Empty);

        var p = preceding.Value;
        var gap = sql[(p.Start + p.Length)..clampedCaret];
        if (gap.Contains(';', StringComparison.Ordinal))
            return (string.Empty, string.Empty);

        return (p.Text, sql[p.Start..clampedCaret]);
    }

    private static (List<SqlToken> Tokens, bool EndsInUnclosedStringOrComment) Tokenize(string sql)
    {
        var tokens = new List<SqlToken>();
        bool endsInUnclosedStringOrComment = false;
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

            // Line comment -- ...
            if (ch == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                bool foundNewline = false;
                while (i < len)
                {
                    if (sql[i] == '\n')
                    {
                        i++;
                        foundNewline = true;
                        break;
                    }
                    i++;
                }
                if (!foundNewline)
                    endsInUnclosedStringOrComment = true;
                continue;
            }

            // Block comment /* ... */
            if (ch == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i += 2;
                bool closed = false;
                while (i + 1 < len)
                {
                    if (sql[i] == '*' && sql[i + 1] == '/')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed)
                {
                    i = len;
                    endsInUnclosedStringOrComment = true;
                }
                continue;
            }

            // Single-quoted string literal '...'
            if (ch == '\'')
            {
                int start = i++;
                bool closed = false;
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
                        closed = true;
                        break;
                    }
                    i++;
                }
                var raw = sql[start..i];
                var inner = closed && raw.Length >= 2
                    ? raw[1..^1].Replace("''", "'", StringComparison.Ordinal)
                    : (raw.Length > 1 ? raw[1..] : string.Empty);
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, raw, inner, start, i, closed));
                if (!closed)
                    endsInUnclosedStringOrComment = true;
                continue;
            }

            // Delimited identifiers: `...`, "...", [...]
            if (ch == '`')
            {
                var (raw, unquoted, next, closed) = ReadDelimitedIdentifier(sql, i, '`');
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, raw, unquoted, i, next, closed));
                i = next;
                continue;
            }

            if (ch == '"')
            {
                var (raw, unquoted, next, closed) = ReadDelimitedIdentifier(sql, i, '"');
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, raw, unquoted, i, next, closed));
                i = next;
                continue;
            }

            if (ch == '[')
            {
                var (raw, unquoted, next, closed) = ReadDelimitedIdentifier(sql, i, ']');
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, raw, unquoted, i, next, closed));
                i = next;
                continue;
            }

            // Unquoted word / identifier
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '$')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$'))
                    i++;
                var word = sql[start..i];
                tokens.Add(new SqlToken(SqlTokenKind.Word, word, word, start, i, IsClosed: true));
                continue;
            }

            // Symbol
            var sym = sql[i].ToString();
            tokens.Add(new SqlToken(SqlTokenKind.Symbol, sym, sym, i, i + 1, IsClosed: true));
            i++;
        }

        return (tokens, endsInUnclosedStringOrComment);
    }

    private static (string Raw, string Unquoted, int NextIndex, bool IsClosed) ReadDelimitedIdentifier(
        string sql,
        int start,
        char close)
    {
        int i = start + 1;
        int len = sql.Length;
        var sb = new StringBuilder();
        bool closed = false;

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
                closed = true;
                break;
            }
            sb.Append(sql[i]);
            i++;
        }

        return (sql[start..i], sb.ToString(), i, closed);
    }

    private static bool TryGetDotSuggestions(
        string beforeCaret,
        List<SqlToken> tokensBeforeCaret,
        TableScope scope,
        Dictionary<string, TableInfo> tableLookup,
        DatabaseSchema? schema,
        out IReadOnlyList<SqlCompletionSuggestion> suggestions)
    {
        suggestions = [];
        if (beforeCaret.Length == 0 || char.IsWhiteSpace(beforeCaret[^1]) || tokensBeforeCaret.Count < 2)
            return false;

        int dotIdx;
        string colPrefix;

        if (tokensBeforeCaret[^1].IsSymbol(".") && tokensBeforeCaret[^1].End == beforeCaret.Length)
        {
            dotIdx = tokensBeforeCaret.Count - 1;
            colPrefix = string.Empty;
        }
        else if (tokensBeforeCaret.Count >= 3
            && tokensBeforeCaret[^2].IsSymbol(".")
            && tokensBeforeCaret[^1].IsIdentifier
            && tokensBeforeCaret[^1].End == beforeCaret.Length
            && (tokensBeforeCaret[^1].Kind == SqlTokenKind.Word || !tokensBeforeCaret[^1].IsClosed))
        {
            dotIdx = tokensBeforeCaret.Count - 2;
            colPrefix = tokensBeforeCaret[^1].UnquotedText;
        }
        else
        {
            return false;
        }

        if (dotIdx < 1 || !tokensBeforeCaret[dotIdx - 1].IsIdentifier)
            return false;

        TableInfo? targetTable = null;
        string singleQualifier = tokensBeforeCaret[dotIdx - 1].UnquotedText;

        if (dotIdx >= 3 && tokensBeforeCaret[dotIdx - 2].IsSymbol(".") && tokensBeforeCaret[dotIdx - 3].IsIdentifier)
        {
            var qualified = $"{tokensBeforeCaret[dotIdx - 3].UnquotedText}.{singleQualifier}";
            if (!scope.AliasMap.TryGetValue(qualified, out targetTable))
                tableLookup.TryGetValue(qualified, out targetTable);
        }

        if (targetTable is null)
        {
            if (!scope.AliasMap.TryGetValue(singleQualifier, out targetTable))
                tableLookup.TryGetValue(singleQualifier, out targetTable);
        }

        if (targetTable is not null)
        {
            suggestions = targetTable.Columns
                .Where(c => string.IsNullOrEmpty(colPrefix) || c.Name.StartsWith(colPrefix, StringComparison.OrdinalIgnoreCase))
                .Select(c => new SqlCompletionSuggestion(
                    c.Name,
                    c.Name,
                    $"{c.DataType}{(c.IsPrimaryKey ? " [PK]" : "")}{(c.IsNullable ? "" : " NOT NULL")} ({targetTable.Name})",
                    CompletionItemKind.Column,
                    Priority: 100))
                .ToList();
            return true;
        }

        // Maybe qualifier is a schema name? e.g. "public."
        var schemaGroup = schema?.Schemas.FirstOrDefault(s => s.Name.Equals(singleQualifier, StringComparison.OrdinalIgnoreCase));
        if (schemaGroup is not null)
        {
            suggestions = schemaGroup.Tables
                .Where(t => string.IsNullOrEmpty(colPrefix) || t.Name.StartsWith(colPrefix, StringComparison.OrdinalIgnoreCase))
                .Select(t => new SqlCompletionSuggestion(
                    t.Name,
                    t.Name,
                    t.IsView ? "View" : $"Table ({t.Columns.Count} cols)",
                    t.IsView ? CompletionItemKind.View : CompletionItemKind.Table,
                    Priority: 95))
                .ToList();
            return true;
        }

        return true;
    }

    private static TableScope ExtractTableScope(List<SqlToken> tokens, Dictionary<string, TableInfo> tableLookup)
    {
        var scope = new TableScope();
        int i = 0;

        while (i < tokens.Count)
        {
            var token = tokens[i];

            if (token.IsWord("FROM"))
            {
                i++;
                TryParseTableRefAndAlias(tokens, ref i, tableLookup, scope);
                while (i < tokens.Count && tokens[i].IsSymbol(","))
                {
                    i++;
                    if (i < tokens.Count && tokens[i].IsSymbol("("))
                        break;
                    TryParseTableRefAndAlias(tokens, ref i, tableLookup, scope);
                }
                continue;
            }

            if (token.IsWord("JOIN") || token.IsWord("STRAIGHT_JOIN"))
            {
                i++;
                TryParseTableRefAndAlias(tokens, ref i, tableLookup, scope);
                continue;
            }

            if (token.IsWord("UPDATE"))
            {
                i++;
                while (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && UpdateModifiers.Contains(tokens[i].UnquotedText))
                    i++;
                TryParseTableRefAndAlias(tokens, ref i, tableLookup, scope);
                continue;
            }

            if (token.IsWord("INTO"))
            {
                i++;
                TryParseTableRefAndAlias(tokens, ref i, tableLookup, scope);
                continue;
            }

            i++;
        }

        return scope;
    }

    private static void TryParseTableRefAndAlias(
        List<SqlToken> tokens,
        ref int i,
        Dictionary<string, TableInfo> tableLookup,
        TableScope scope)
    {
        if (!TryParseTableReference(tokens, ref i, tableLookup, out var table))
            return;

        string? alias = null;
        if (i < tokens.Count)
        {
            if (tokens[i].IsWord("AS") && i + 1 < tokens.Count && tokens[i + 1].IsIdentifier)
            {
                alias = tokens[i + 1].UnquotedText;
                i += 2;
            }
            else if (tokens[i].IsIdentifier
                && (tokens[i].Kind == SqlTokenKind.QuotedIdentifier || !IsReservedClauseWord(tokens[i].UnquotedText)))
            {
                alias = tokens[i].UnquotedText;
                i++;
            }
        }

        if (table is null)
            return;

        scope.AliasMap.TryAdd(table.Name, table);
        if (!string.IsNullOrEmpty(table.Schema))
            scope.AliasMap.TryAdd(table.QualifiedDisplayName, table);
        if (alias is not null)
            scope.AliasMap[alias] = table;

        if (!scope.ReferencedTables.Contains(table))
            scope.ReferencedTables.Add(table);

        scope.References.Add((table, alias));
    }

    private static bool TryParseTableReference(
        List<SqlToken> tokens,
        ref int i,
        Dictionary<string, TableInfo> tableLookup,
        out TableInfo? table)
    {
        table = null;
        if (i >= tokens.Count || !tokens[i].IsIdentifier || tokens[i].IsWord("SELECT"))
            return false;

        if (i + 2 < tokens.Count && tokens[i + 1].IsSymbol(".") && tokens[i + 2].IsIdentifier)
        {
            var qualified = $"{tokens[i].UnquotedText}.{tokens[i + 2].UnquotedText}";
            if (!tableLookup.TryGetValue(qualified, out table))
                tableLookup.TryGetValue(tokens[i + 2].UnquotedText, out table);
            i += 3;
            return true;
        }

        var name = tokens[i].UnquotedText;
        if (!tableLookup.TryGetValue(name, out table))
        {
            var dotIdx = name.LastIndexOf('.');
            if (dotIdx > 0)
                tableLookup.TryGetValue(name[(dotIdx + 1)..], out table);
        }

        i++;
        return true;
    }

    private static void AddJoinSuggestions(
        IReadOnlyList<SqlToken> contextTokens,
        bool endsWithWhitespace,
        string prefix,
        TableScope scope,
        Dictionary<string, TableInfo> tableLookup,
        List<SqlCompletionSuggestion> suggestions)
    {
        if (contextTokens.Count < 2)
            return;

        bool hasOnKeyword = contextTokens[^1].IsWord("ON");
        int endIdx = hasOnKeyword ? contextTokens.Count - 1 : contextTokens.Count;

        if (!hasOnKeyword && !endsWithWhitespace)
            return;

        if (!TryMatchTrailingJoin(contextTokens, endIdx, tableLookup, out var joinedTable, out var joinedAlias)
            || joinedTable is null)
        {
            return;
        }

        var effectiveJoinedAlias = joinedAlias ?? joinedTable.Name;

        foreach (var fk in joinedTable.ForeignKeys)
        {
            if (FindAliasOrTableName(scope, fk.ReferencedTable) is { } refAlias)
            {
                var expr = $"{effectiveJoinedAlias}.{fk.Column} = {refAlias}.{fk.ReferencedColumn}";
                var insert = hasOnKeyword ? expr : $"ON {expr}";
                if (MatchesPrefix(insert, prefix))
                {
                    suggestions.Add(new SqlCompletionSuggestion(
                        insert,
                        insert,
                        $"FK {joinedTable.Name}.{fk.Column} -> {fk.ReferencedTable}.{fk.ReferencedColumn}",
                        CompletionItemKind.JoinCondition,
                        Priority: 110));
                }
            }
        }

        // Also reverse FKs from already-referenced tables to joinedTable
        foreach (var (existingTable, explicitAlias) in scope.References)
        {
            if (existingTable.Name.Equals(joinedTable.Name, StringComparison.OrdinalIgnoreCase))
                continue;

            var existingAlias = explicitAlias ?? existingTable.Name;
            foreach (var fk in existingTable.ForeignKeys)
            {
                if (fk.ReferencedTable.Equals(joinedTable.Name, StringComparison.OrdinalIgnoreCase))
                {
                    var expr = $"{effectiveJoinedAlias}.{fk.ReferencedColumn} = {existingAlias}.{fk.Column}";
                    var insert = hasOnKeyword ? expr : $"ON {expr}";
                    if (MatchesPrefix(insert, prefix))
                    {
                        suggestions.Add(new SqlCompletionSuggestion(
                            insert,
                            insert,
                            $"FK {existingTable.Name}.{fk.Column} -> {joinedTable.Name}.{fk.ReferencedColumn}",
                            CompletionItemKind.JoinCondition,
                            Priority: 110));
                    }
                }
            }
        }
    }

    private static bool TryMatchTrailingJoin(
        IReadOnlyList<SqlToken> tokens,
        int endIdx,
        Dictionary<string, TableInfo> tableLookup,
        out TableInfo? joinedTable,
        out string? joinedAlias)
    {
        joinedTable = null;
        joinedAlias = null;

        if (endIdx < 2)
            return false;

        // Case 1: ... JOIN <tableRef>
        if (TryMatchTrailingTableRef(tokens, endIdx, tableLookup, out var directTable, out var directJoinIdx)
            && IsJoinKeywordAt(tokens, directJoinIdx))
        {
            joinedTable = directTable;
            return joinedTable is not null;
        }

        // Case 2: ... JOIN <tableRef> [AS] <alias>
        var aliasToken = tokens[endIdx - 1];
        if (!aliasToken.IsIdentifier)
            return false;

        bool isQuotedAlias = aliasToken.Kind == SqlTokenKind.QuotedIdentifier;
        if (!isQuotedAlias && IsReservedClauseWord(aliasToken.UnquotedText))
            return false;

        int beforeAliasIdx = endIdx - 1;
        if (beforeAliasIdx > 0 && tokens[beforeAliasIdx - 1].IsWord("AS"))
            beforeAliasIdx--;

        if (TryMatchTrailingTableRef(tokens, beforeAliasIdx, tableLookup, out var aliasedTable, out var aliasedJoinIdx)
            && IsJoinKeywordAt(tokens, aliasedJoinIdx))
        {
            joinedTable = aliasedTable;
            joinedAlias = aliasToken.UnquotedText;
            return joinedTable is not null;
        }

        return false;
    }

    private static bool TryMatchTrailingTableRef(
        IReadOnlyList<SqlToken> tokens,
        int endIdx,
        Dictionary<string, TableInfo> tableLookup,
        out TableInfo? table,
        out int keywordIdx)
    {
        table = null;
        keywordIdx = -1;

        if (endIdx < 1 || !tokens[endIdx - 1].IsIdentifier)
            return false;

        if (endIdx >= 3 && tokens[endIdx - 2].IsSymbol(".") && tokens[endIdx - 3].IsIdentifier)
        {
            var qualified = $"{tokens[endIdx - 3].UnquotedText}.{tokens[endIdx - 1].UnquotedText}";
            if (!tableLookup.TryGetValue(qualified, out table))
                tableLookup.TryGetValue(tokens[endIdx - 1].UnquotedText, out table);
            keywordIdx = endIdx - 4;
            return true;
        }

        var name = tokens[endIdx - 1].UnquotedText;
        if (!tableLookup.TryGetValue(name, out table))
        {
            var dotIdx = name.LastIndexOf('.');
            if (dotIdx > 0)
                tableLookup.TryGetValue(name[(dotIdx + 1)..], out table);
        }

        keywordIdx = endIdx - 2;
        return true;
    }

    private static bool IsJoinKeywordAt(IReadOnlyList<SqlToken> tokens, int idx) =>
        idx >= 0 && idx < tokens.Count && (tokens[idx].IsWord("JOIN") || tokens[idx].IsWord("STRAIGHT_JOIN"));

    private static SqlCompletionContext DetermineClauseContext(IReadOnlyList<SqlToken> contextTokens)
    {
        if (contextTokens.Count == 0)
            return SqlCompletionContext.General;

        var openParens = new Stack<int>();
        for (int i = 0; i < contextTokens.Count; i++)
        {
            if (contextTokens[i].IsSymbol("("))
                openParens.Push(i);
            else if (contextTokens[i].IsSymbol(")") && openParens.Count > 0)
                openParens.Pop();
        }

        int scopeStart = openParens.Count > 0 ? openParens.Peek() + 1 : 0;

        int subDepth = 0;
        int lastClauseIndex = -1;
        ClauseKind? lastClauseKind = null;

        for (int i = scopeStart; i < contextTokens.Count; i++)
        {
            var tok = contextTokens[i];
            if (tok.IsSymbol("("))
            {
                subDepth++;
                continue;
            }
            if (tok.IsSymbol(")"))
            {
                if (subDepth > 0)
                    subDepth--;
                continue;
            }

            if (subDepth != 0 || tok.Kind != SqlTokenKind.Word)
                continue;

            ClauseKind? kind = null;
            if (tok.IsWord("FROM"))
                kind = ClauseKind.From;
            else if (tok.IsWord("JOIN") || tok.IsWord("STRAIGHT_JOIN"))
                kind = ClauseKind.Join;
            else if (tok.IsWord("UPDATE"))
                kind = ClauseKind.Update;
            else if (tok.IsWord("INTO"))
                kind = ClauseKind.Into;
            else if (tok.IsWord("TABLE") && i > scopeStart
                && (contextTokens[i - 1].IsWord("ALTER")
                    || contextTokens[i - 1].IsWord("DROP")
                    || contextTokens[i - 1].IsWord("TRUNCATE")))
                kind = ClauseKind.DdlTable;
            else if (i == scopeStart && (tok.IsWord("TRUNCATE") || tok.IsWord("DESCRIBE") || tok.IsWord("DESC")))
                kind = ClauseKind.DdlTable;
            else if (tok.IsWord("WHERE") || tok.IsWord("SELECT") || tok.IsWord("ON")
                || tok.IsWord("HAVING") || tok.IsWord("SET") || tok.IsWord("RETURNING"))
                kind = ClauseKind.ColumnExpression;
            else if (tok.IsWord("BY") && i > scopeStart
                && (contextTokens[i - 1].IsWord("GROUP") || contextTokens[i - 1].IsWord("ORDER")))
                kind = ClauseKind.ColumnExpression;
            else if (tok.IsWord("GROUP") || tok.IsWord("ORDER") || tok.IsWord("LIMIT")
                || tok.IsWord("OFFSET") || tok.IsWord("VALUES") || tok.IsWord("UNION")
                || tok.IsWord("INTERSECT") || tok.IsWord("EXCEPT") || tok.IsWord("DELETE")
                || tok.IsWord("INSERT"))
                kind = ClauseKind.ClauseTransition;

            if (kind is not null)
            {
                lastClauseIndex = i;
                lastClauseKind = kind;
            }
        }

        if (lastClauseKind is null)
        {
            if (scopeStart > 0)
            {
                int parenIdx = scopeStart - 1;
                if (IsInsertIntoColumnList(contextTokens, parenIdx))
                    return SqlCompletionContext.ColumnExpression;

                var outer = new List<SqlToken>(parenIdx);
                for (int i = 0; i < parenIdx; i++)
                    outer.Add(contextTokens[i]);
                return DetermineClauseContext(outer);
            }

            return SqlCompletionContext.General;
        }

        switch (lastClauseKind.Value)
        {
            case ClauseKind.ColumnExpression:
                return SqlCompletionContext.ColumnExpression;

            case ClauseKind.ClauseTransition:
                return SqlCompletionContext.ClauseTransition;

            case ClauseKind.From:
                if (lastClauseIndex == contextTokens.Count - 1)
                    return SqlCompletionContext.TableReference;
                if (subDepth == 0 && contextTokens[^1].IsSymbol(","))
                    return SqlCompletionContext.TableReference;
                return SqlCompletionContext.ClauseTransition;

            case ClauseKind.Join:
            case ClauseKind.Into:
                return lastClauseIndex == contextTokens.Count - 1
                    ? SqlCompletionContext.TableReference
                    : SqlCompletionContext.ClauseTransition;

            case ClauseKind.Update:
                for (int i = lastClauseIndex + 1; i < contextTokens.Count; i++)
                {
                    if (contextTokens[i].Kind != SqlTokenKind.Word || !UpdateModifiers.Contains(contextTokens[i].UnquotedText))
                        return SqlCompletionContext.ClauseTransition;
                }
                return SqlCompletionContext.TableReference;

            case ClauseKind.DdlTable:
                if (lastClauseIndex == contextTokens.Count - 1)
                    return SqlCompletionContext.TableReference;
                if (contextTokens[lastClauseIndex].IsWord("TABLE")
                    && lastClauseIndex > scopeStart
                    && contextTokens[lastClauseIndex - 1].IsWord("DROP")
                    && contextTokens.Count == lastClauseIndex + 3
                    && contextTokens[lastClauseIndex + 1].IsWord("IF")
                    && contextTokens[lastClauseIndex + 2].IsWord("EXISTS"))
                    return SqlCompletionContext.TableReference;
                return SqlCompletionContext.ClauseTransition;

            default:
                return SqlCompletionContext.General;
        }
    }

    private static bool IsInsertIntoColumnList(IReadOnlyList<SqlToken> tokens, int openParenIdx)
    {
        if (openParenIdx < 2 || !tokens[openParenIdx - 1].IsIdentifier)
            return false;

        int kwIdx = openParenIdx - 2;
        if (openParenIdx >= 4 && tokens[openParenIdx - 2].IsSymbol(".") && tokens[openParenIdx - 3].IsIdentifier)
            kwIdx = openParenIdx - 4;

        return kwIdx >= 0 && tokens[kwIdx].IsWord("INTO");
    }

    private static bool MatchesPrefix(string candidate, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return true;
        return candidate.Contains(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, TableInfo> BuildTableLookup(IEnumerable<TableInfo> tables)
    {
        var map = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
        {
            map.TryAdd(t.Name, t);
            if (!string.IsNullOrEmpty(t.Schema))
                map[t.QualifiedDisplayName] = t;
        }
        return map;
    }

    private static string? FindAliasOrTableName(TableScope scope, string tableName)
    {
        string? fallback = null;
        foreach (var (table, alias) in scope.References)
        {
            if (table.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(alias))
                    return alias;
                fallback ??= table.Name;
            }
        }
        return fallback;
    }

    private static bool IsReservedClauseWord(string word) => ReservedClauseWords.Contains(word);
}
