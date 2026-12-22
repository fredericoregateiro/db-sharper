using System.Text;
using System.Text.RegularExpressions;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public sealed record PostgresColumnDdlSpec(
    string Name,
    string TypeSql,
    bool NotNull,
    string? DefaultExpr,
    char IdentityKind,
    char GeneratedKind);

public static partial class SqlDdlHelper
{
    [GeneratedRegex(@"^CREATE\s+(?:(?:GLOBAL|LOCAL)\s+)?(?:TEMPORARY\s+|TEMP\s+|UNLOGGED\s+)?TABLE\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTablePrefixRegex();

    [GeneratedRegex(@"^CREATE\s+(?:UNIQUE\s+)?INDEX\b(?:\s+CONCURRENTLY\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndexPrefixRegex();

    [GeneratedRegex(@"^\s+IF\s+NOT\s+EXISTS\b", RegexOptions.IgnoreCase)]
    private static partial Regex IfNotExistsPrefixRegex();

    [GeneratedRegex(@"\b(BEFORE|AFTER|INSTEAD\s+OF)\s+(INSERT|UPDATE|DELETE)(?:\s+OF\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex SqliteTriggerSummaryRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    public static string EnsureTrailingSemicolon(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return string.Empty;

        var trimmed = sql.TrimEnd();
        while (trimmed.EndsWith(';'))
            trimmed = trimmed[..^1].TrimEnd();

        return trimmed.Length == 0 ? string.Empty : $"{trimmed};";
    }

    public static string EnsureCreateTableIfNotExists(string rawCreateSql)
    {
        if (string.IsNullOrWhiteSpace(rawCreateSql))
            return string.Empty;

        int execIdx = SqlDialectHelper.FindFirstExecutableIndex(rawCreateSql);
        if (execIdx >= rawCreateSql.Length)
            return string.Empty;

        var prefix = rawCreateSql[..execIdx];
        var execPart = rawCreateSql[execIdx..];

        var match = CreateTablePrefixRegex().Match(execPart);
        if (match.Success)
        {
            var afterKeyword = execPart[match.Length..];
            if (!IfNotExistsPrefixRegex().IsMatch(afterKeyword))
            {
                execPart = string.Concat(execPart.AsSpan(0, match.Length), " IF NOT EXISTS", afterKeyword);
            }
        }

        return EnsureTrailingSemicolon(prefix + execPart);
    }

    public static string EnsureCreateIndexIfNotExists(string rawCreateIndexSql)
    {
        if (string.IsNullOrWhiteSpace(rawCreateIndexSql))
            return string.Empty;

        int execIdx = SqlDialectHelper.FindFirstExecutableIndex(rawCreateIndexSql);
        if (execIdx >= rawCreateIndexSql.Length)
            return string.Empty;

        var prefix = rawCreateIndexSql[..execIdx];
        var execPart = rawCreateIndexSql[execIdx..];

        var match = CreateIndexPrefixRegex().Match(execPart);
        if (match.Success)
        {
            var afterKeyword = execPart[match.Length..];
            if (!IfNotExistsPrefixRegex().IsMatch(afterKeyword))
            {
                execPart = string.Concat(execPart.AsSpan(0, match.Length), " IF NOT EXISTS", afterKeyword);
            }
        }

        return EnsureTrailingSemicolon(prefix + execPart);
    }

    public static string CombineTableDdlWithIndexes(string createTableSql, IEnumerable<string>? indexDdls)
    {
        var tableSql = EnsureCreateTableIfNotExists(createTableSql);
        if (indexDdls is null)
            return tableSql;

        var normalizedIndexes = new List<string>();
        foreach (var rawIndex in indexDdls)
        {
            if (string.IsNullOrWhiteSpace(rawIndex))
                continue;

            var normalized = EnsureCreateIndexIfNotExists(rawIndex);
            if (normalized.Length > 0)
                normalizedIndexes.Add(normalized);
        }

        if (normalizedIndexes.Count == 0)
            return tableSql;

        return $"{tableSql}\n\n{string.Join('\n', normalizedIndexes)}";
    }

    public static string BuildPostgresCreateTableSql(
        string schema,
        string tableName,
        IReadOnlyList<PostgresColumnDdlSpec> columns,
        IReadOnlyList<string> inlineConstraints,
        string? partitionByClause = null,
        IReadOnlyList<string>? secondaryIndexDdls = null)
    {
        var sb = new StringBuilder();
        var qualifiedTable = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, schema, tableName);
        sb.AppendLine($"CREATE TABLE IF NOT EXISTS {qualifiedTable} (");

        var bodyLines = new List<string>(columns.Count + inlineConstraints.Count);
        foreach (var col in columns)
        {
            var colSb = new StringBuilder();
            colSb.Append("    ");
            colSb.Append(SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, col.Name));
            colSb.Append(' ');
            colSb.Append(col.TypeSql);

            if (col.GeneratedKind == 's' && !string.IsNullOrWhiteSpace(col.DefaultExpr))
            {
                colSb.Append($" GENERATED ALWAYS AS ({col.DefaultExpr}) STORED");
            }
            else if (col.IdentityKind == 'a')
            {
                colSb.Append(" GENERATED ALWAYS AS IDENTITY");
            }
            else if (col.IdentityKind == 'd')
            {
                colSb.Append(" GENERATED BY DEFAULT AS IDENTITY");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(col.DefaultExpr))
                    colSb.Append($" DEFAULT {col.DefaultExpr}");
                if (col.NotNull)
                    colSb.Append(" NOT NULL");
            }

            bodyLines.Add(colSb.ToString());
        }

        foreach (var con in inlineConstraints)
        {
            if (!string.IsNullOrWhiteSpace(con))
                bodyLines.Add($"    {con}");
        }

        if (bodyLines.Count > 0)
            sb.AppendLine(string.Join(",\n", bodyLines));

        sb.Append(')');
        if (!string.IsNullOrWhiteSpace(partitionByClause))
            sb.Append($" PARTITION BY {partitionByClause.Trim()}");

        sb.Append(';');

        return CombineTableDdlWithIndexes(sb.ToString(), secondaryIndexDdls);
    }

    public static (string Timing, string Event) ParseSqliteTriggerSummary(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return (string.Empty, string.Empty);

        var match = SqliteTriggerSummaryRegex().Match(sql);
        if (!match.Success)
            return (string.Empty, string.Empty);

        var timing = WhitespaceRegex().Replace(match.Groups[1].Value.Trim(), " ").ToUpperInvariant();
        var ev = match.Groups[2].Value.Trim().ToUpperInvariant();
        return (timing, ev);
    }
}
