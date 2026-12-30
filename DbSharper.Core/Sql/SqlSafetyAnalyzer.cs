using System.Text.RegularExpressions;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public sealed record SafetyCheckResult(
    SqlDangerLevel DangerLevel,
    bool IsBlocked,
    bool RequiresConfirmation,
    string Reason);

public static partial class SqlSafetyAnalyzer
{
    public static SqlDangerLevel Classify(string sql)
    {
        var body = SqlDialectHelper.StripLeadingCommentsAndWhitespace(sql).Trim();
        if (string.IsNullOrEmpty(body))
            return SqlDangerLevel.SafeRead;

        var firstToken = ExtractFirstWord(body).ToUpperInvariant();

        switch (firstToken)
        {
            case "SELECT":
            case "VALUES":
            case "EXPLAIN":
            case "SHOW":
            case "DESCRIBE":
            case "DESC":
            case "USE":
            case "CHECK":
                return SqlDangerLevel.SafeRead;

            case "PRAGMA":
            {
                // PRAGMA name = value is a write; PRAGMA optimize updates sqlite_stat1; other PRAGMAs are reads
                if (body.Contains('=', StringComparison.Ordinal))
                    return SqlDangerLevel.Write;

                var pragmaBody = SqlDialectHelper.StripLeadingCommentsAndWhitespace(body["PRAGMA".Length..]).Trim();
                var pragmaName = ExtractFirstWord(pragmaBody);
                return pragmaName.Equals("optimize", StringComparison.OrdinalIgnoreCase)
                    ? SqlDangerLevel.Write
                    : SqlDangerLevel.SafeRead;
            }

            case "VACUUM":
            {
                var rest = SqlDialectHelper.StripLeadingCommentsAndWhitespace(body["VACUUM".Length..]).Trim();
                var secondWord = ExtractFirstWord(rest);
                return secondWord.Equals("FULL", StringComparison.OrdinalIgnoreCase)
                    ? SqlDangerLevel.Destructive
                    : SqlDangerLevel.Write;
            }

            case "REINDEX":
                return SqlDangerLevel.Destructive;

            case "WITH":
                return ContainsWriteKeywordOutsideLiterals(body)
                    ? (ContainsDestructiveKeywordOutsideLiterals(body) ? SqlDangerLevel.Destructive : SqlDangerLevel.Write)
                    : SqlDangerLevel.SafeRead;

            case "INSERT":
            case "REPLACE":
                return SqlDangerLevel.Write;

            case "UPDATE":
                return HasTopLevelWhereClause(body) ? SqlDangerLevel.Write : SqlDangerLevel.Destructive;

            case "DELETE":
                return HasTopLevelWhereClause(body) ? SqlDangerLevel.Write : SqlDangerLevel.Destructive;

            case "DROP":
            case "TRUNCATE":
            case "ALTER":
            case "GRANT":
            case "REVOKE":
            case "CREATE":
            case "RENAME":
                return SqlDangerLevel.Destructive;

            default:
                return SqlDangerLevel.Write;
        }
    }

    public static bool MayModifySchema(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return false;

        var masked = MaskLiteralsAndComments(sql);
        return SchemaModifyKeywordRegex().IsMatch(masked);
    }

    public static SafetyCheckResult Evaluate(IEnumerable<string> statements, AccessMode mode)
    {
        SqlDangerLevel highest = SqlDangerLevel.SafeRead;
        string? destructiveReason = null;

        foreach (var stmt in statements)
        {
            var level = Classify(stmt);
            if (level > highest)
                highest = level;

            if (level == SqlDangerLevel.Destructive && destructiveReason is null)
                destructiveReason = DescribeDestructiveReason(stmt);
        }

        return mode switch
        {
            AccessMode.ReadOnly when highest != SqlDangerLevel.SafeRead => new SafetyCheckResult(
                highest,
                IsBlocked: true,
                RequiresConfirmation: false,
                Reason: "Connection is in Read-Only mode. Write or DDL statements are blocked."),

            AccessMode.ReadWriteSafe when highest == SqlDangerLevel.Destructive => new SafetyCheckResult(
                highest,
                IsBlocked: false,
                RequiresConfirmation: true,
                Reason: destructiveReason ?? "Destructive SQL detected (DDL or UPDATE/DELETE without WHERE)."),

            _ => new SafetyCheckResult(highest, IsBlocked: false, RequiresConfirmation: false, Reason: string.Empty)
        };
    }

    private static string DescribeDestructiveReason(string stmt)
    {
        var body = SqlDialectHelper.StripLeadingCommentsAndWhitespace(stmt).Trim();
        var word = ExtractFirstWord(body).ToUpperInvariant();
        if (word is "UPDATE" or "DELETE")
            return $"{word} statement has no WHERE clause and may affect every row in the table.";
        return $"Statement starts with '{word}', which modifies schema, permissions, or bulk data.";
    }

    private static string ExtractFirstWord(string text)
    {
        int i = 0;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            i++;
        return i == 0 ? string.Empty : text[..i];
    }

    private static bool HasTopLevelWhereClause(string sql)
    {
        var masked = MaskLiteralsAndComments(sql);
        return WhereRegex().IsMatch(masked);
    }

    private static bool ContainsWriteKeywordOutsideLiterals(string sql)
    {
        var masked = MaskLiteralsAndComments(sql);
        return WriteKeywordRegex().IsMatch(masked);
    }

    private static bool ContainsDestructiveKeywordOutsideLiterals(string sql)
    {
        var masked = MaskLiteralsAndComments(sql);
        return DestructiveKeywordRegex().IsMatch(masked);
    }

    private static string MaskLiteralsAndComments(string sql)
    {
        Span<char> buf = sql.Length <= 4096 ? stackalloc char[sql.Length] : new char[sql.Length];
        int depth = 0;
        int i = 0;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                while (i < len && sql[i] != '\n') buf[i++] = ' ';
                continue;
            }
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                buf[i++] = ' ';
                if (i < len) buf[i++] = ' ';
                while (i < len)
                {
                    if (sql[i] == '*' && i + 1 < len && sql[i + 1] == '/')
                    {
                        buf[i++] = ' ';
                        buf[i++] = ' ';
                        break;
                    }
                    buf[i++] = ' ';
                }
                continue;
            }
            if (c is '\'' or '"' or '`')
            {
                char q = c;
                buf[i++] = ' ';
                while (i < len)
                {
                    char curr = sql[i];
                    buf[i++] = ' ';
                    if (curr == q)
                    {
                        if (i < len && sql[i] == q)
                        {
                            buf[i++] = ' ';
                            continue;
                        }
                        break;
                    }
                }
                continue;
            }

            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;

            buf[i] = depth == 0 ? c : ' ';
            i++;
        }

        return new string(buf);
    }

    [GeneratedRegex(@"\bWHERE\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhereRegex();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|DROP|TRUNCATE|ALTER|CREATE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WriteKeywordRegex();

    [GeneratedRegex(@"\b(DROP|TRUNCATE|ALTER)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DestructiveKeywordRegex();

    [GeneratedRegex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SchemaModifyKeywordRegex();
}
