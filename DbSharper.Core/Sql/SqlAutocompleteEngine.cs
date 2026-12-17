using System.Text.RegularExpressions;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public sealed record SqlCompletionSuggestion(
    string InsertText,
    string DisplayText,
    string Description,
    CompletionItemKind Kind,
    int Priority = 0);

public static partial class SqlAutocompleteEngine
{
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

    public static IReadOnlyList<SqlCompletionSuggestion> GetSuggestions(
        string sql,
        int caretOffset,
        DatabaseSchema? schema)
    {
        if (string.IsNullOrEmpty(sql))
            sql = string.Empty;

        int clampedCaret = Math.Clamp(caretOffset, 0, sql.Length);
        var beforeCaret = sql[..clampedCaret];
        var currentStatement = SqlStatementSplitter.GetStatementAtCaret(sql, clampedCaret);

        // Extract alias -> TableInfo mappings in current statement
        var allTables = schema?.AllTables().ToList() ?? [];
        var tableLookup = BuildTableLookup(allTables);
        var aliasMap = ExtractAliases(currentStatement, tableLookup);

        // 1. Check dot-completion: e.g. "u." or "users." or "public.users."
        var dotMatch = DotPrefixRegex().Match(beforeCaret);
        if (dotMatch.Success)
        {
            var qualifier = dotMatch.Groups[1].Value;
            var colPrefix = dotMatch.Groups[2].Value;
            TableInfo? targetTable = null;

            if (aliasMap.TryGetValue(qualifier, out var aliased))
                targetTable = aliased;
            else if (tableLookup.TryGetValue(qualifier, out var direct))
                targetTable = direct;

            if (targetTable is not null)
            {
                return targetTable.Columns
                    .Where(c => string.IsNullOrEmpty(colPrefix) || c.Name.StartsWith(colPrefix, StringComparison.OrdinalIgnoreCase))
                    .Select(c => new SqlCompletionSuggestion(
                        c.Name,
                        c.Name,
                        $"{c.DataType}{(c.IsPrimaryKey ? " [PK]" : "")}{(c.IsNullable ? "" : " NOT NULL")} ({targetTable.Name})",
                        CompletionItemKind.Column,
                        Priority: 100))
                    .ToList();
            }

            // Maybe qualifier is a schema name? e.g. "public."
            var schemaGroup = schema?.Schemas.FirstOrDefault(s => s.Name.Equals(qualifier, StringComparison.OrdinalIgnoreCase));
            if (schemaGroup is not null)
            {
                return schemaGroup.Tables
                    .Where(t => string.IsNullOrEmpty(colPrefix) || t.Name.StartsWith(colPrefix, StringComparison.OrdinalIgnoreCase))
                    .Select(t => new SqlCompletionSuggestion(
                        t.Name,
                        t.Name,
                        t.IsView ? "View" : $"Table ({t.Columns.Count} cols)",
                        t.IsView ? CompletionItemKind.View : CompletionItemKind.Table,
                        Priority: 95))
                    .ToList();
            }

            return [];
        }

        // Current word being typed
        var wordMatch = CurrentWordRegex().Match(beforeCaret);
        var prefix = wordMatch.Success ? wordMatch.Groups[1].Value : string.Empty;

        var suggestions = new List<SqlCompletionSuggestion>();

        // 2. Check FK JOIN ON suggestions: "... JOIN orders o " or "... JOIN orders ON "
        var joinMatch = JoinContextRegex().Match(beforeCaret);
        if (joinMatch.Success && schema is not null)
        {
            var joinedTableName = joinMatch.Groups[1].Value;
            var joinedAlias = joinMatch.Groups[2].Success ? joinMatch.Groups[2].Value : joinedTableName;
            var hasOnKeyword = beforeCaret.TrimEnd().EndsWith("ON", StringComparison.OrdinalIgnoreCase);

            if (tableLookup.TryGetValue(joinedTableName, out var joinedTable))
            {
                foreach (var fk in joinedTable.ForeignKeys)
                {
                    if (FindAliasOrTableName(aliasMap, fk.ReferencedTable) is { } refAlias)
                    {
                        var expr = $"{joinedAlias}.{fk.Column} = {refAlias}.{fk.ReferencedColumn}";
                        var insert = hasOnKeyword ? expr : $"ON {expr}";
                        suggestions.Add(new SqlCompletionSuggestion(
                            insert,
                            insert,
                            $"FK {joinedTable.Name}.{fk.Column} -> {fk.ReferencedTable}.{fk.ReferencedColumn}",
                            CompletionItemKind.JoinCondition,
                            Priority: 110));
                    }
                }

                // Also reverse FKs from already-referenced tables to joinedTable
                foreach (var kv in aliasMap)
                {
                    var existingTable = kv.Value;
                    var existingAlias = kv.Key;
                    if (existingTable.Name.Equals(joinedTable.Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (var fk in existingTable.ForeignKeys)
                    {
                        if (fk.ReferencedTable.Equals(joinedTable.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            var expr = $"{joinedAlias}.{fk.ReferencedColumn} = {existingAlias}.{fk.Column}";
                            var insert = hasOnKeyword ? expr : $"ON {expr}";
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

        // 3. Check FROM / JOIN table context
        if (FromOrJoinPrefixRegex().IsMatch(beforeCaret))
        {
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
        }

        // 4. Columns from tables already in current statement
        foreach (var kv in aliasMap)
        {
            foreach (var col in kv.Value.Columns)
            {
                if (MatchesPrefix(col.Name, prefix))
                {
                    suggestions.Add(new SqlCompletionSuggestion(
                        col.Name,
                        col.Name,
                        $"{col.DataType} ({kv.Value.Name})",
                        CompletionItemKind.Column,
                        Priority: 80));
                }
            }
        }

        // 5. All tables
        foreach (var t in allTables)
        {
            if (MatchesPrefix(t.Name, prefix) && suggestions.All(s => !s.InsertText.Equals(t.Name, StringComparison.OrdinalIgnoreCase)))
            {
                suggestions.Add(new SqlCompletionSuggestion(
                    t.Name,
                    t.Name,
                    t.IsView ? $"View ({t.Schema})" : $"Table ({t.Columns.Count} cols)",
                    t.IsView ? CompletionItemKind.View : CompletionItemKind.Table,
                    Priority: 60));
            }
        }

        // 6. SQL keywords & functions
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

        return suggestions
            .GroupBy(s => s.InsertText, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.Priority).First())
            .OrderByDescending(s => s.Priority)
            .ThenBy(s => s.DisplayText, StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();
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

    private static Dictionary<string, TableInfo> ExtractAliases(string sql, Dictionary<string, TableInfo> tableLookup)
    {
        var result = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in TableAliasRegex().Matches(sql))
        {
            var tableName = match.Groups[1].Value;
            if (!tableLookup.TryGetValue(tableName, out var table))
            {
                var dotIdx = tableName.LastIndexOf('.');
                if (dotIdx > 0)
                    tableLookup.TryGetValue(tableName[(dotIdx + 1)..], out table);
            }

            if (table is null)
                continue;

            result.TryAdd(table.Name, table);
            if (match.Groups[2].Success)
            {
                var alias = match.Groups[2].Value;
                if (!IsReservedClauseWord(alias))
                    result[alias] = table;
            }
        }
        return result;
    }

    private static string? FindAliasOrTableName(Dictionary<string, TableInfo> aliasMap, string tableName)
    {
        // Prefer short alias over full table name if an alias exists
        string? fallback = null;
        foreach (var kv in aliasMap)
        {
            if (kv.Value.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))
            {
                if (!kv.Key.Equals(tableName, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
                fallback = kv.Key;
            }
        }
        return fallback;
    }

    private static bool IsReservedClauseWord(string word) => word.ToUpperInvariant() is
        "WHERE" or "JOIN" or "INNER" or "LEFT" or "RIGHT" or "FULL" or "CROSS" or "ON" or
        "GROUP" or "ORDER" or "HAVING" or "LIMIT" or "OFFSET" or "UNION" or "SET" or "VALUES";

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z0-9_]*)$")]
    private static partial Regex DotPrefixRegex();

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_]*)$")]
    private static partial Regex CurrentWordRegex();

    [GeneratedRegex(@"\b(?:FROM|JOIN)\s+([`""\[]?[A-Za-z_][A-Za-z0-9_\.]*[`""\]]?)(?:\s+(?:AS\s+)?([A-Za-z_][A-Za-z0-9_]*))?", RegexOptions.IgnoreCase)]
    private static partial Regex TableAliasRegex();

    [GeneratedRegex(@"\b(?:FROM|JOIN)\s+[A-Za-z0-9_]*$", RegexOptions.IgnoreCase)]
    private static partial Regex FromOrJoinPrefixRegex();

    [GeneratedRegex(@"\bJOIN\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)?([A-Za-z_][A-Za-z0-9_]*)(?:\s+(?:AS\s+)?([A-Za-z_][A-Za-z0-9_]*))?\s+(?:ON\s+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex JoinContextRegex();
}
