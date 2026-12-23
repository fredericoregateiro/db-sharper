using System.Globalization;
using System.Text;
using DbSharper.Core.Models;
using MySqlConnector;

namespace DbSharper.Core.Sql;

public static class SqlDialectHelper
{
    public static (char Open, char Close) GetIdentifierQuoteChars(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.MySql or DatabaseEngine.MariaDb => ('`', '`'),
        _ => ('"', '"')
    };

    public static string QuoteIdentifier(string identifier, char openQuote, char closeQuote)
    {
        var closeStr = closeQuote.ToString();
        return $"{openQuote}{identifier.Replace(closeStr, $"{closeQuote}{closeQuote}", StringComparison.Ordinal)}{closeQuote}";
    }

    public static string QuoteIdentifier(DatabaseEngine engine, string identifier)
    {
        var (open, close) = GetIdentifierQuoteChars(engine);
        return QuoteIdentifier(identifier, open, close);
    }

    public static string QualifyTable(DatabaseEngine engine, string? schema, string table)
    {
        if (string.IsNullOrWhiteSpace(schema))
            return QuoteIdentifier(engine, table);

        if (engine == DatabaseEngine.Sqlite && schema.Equals("main", StringComparison.OrdinalIgnoreCase))
            return QuoteIdentifier(engine, table);

        return $"{QuoteIdentifier(engine, schema)}.{QuoteIdentifier(engine, table)}";
    }

    public static string FormatLiteral(DatabaseEngine engine, object? value)
    {
        if (value is null || value is DBNull)
            return "NULL";

        switch (value)
        {
            case bool b:
                return engine == DatabaseEngine.Sqlite ? (b ? "1" : "0") : (b ? "TRUE" : "FALSE");
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
            case float f:
                return float.IsNaN(f) || float.IsInfinity(f)
                    ? "NULL"
                    : f.ToString("G9", CultureInfo.InvariantCulture);
            case double d:
                return double.IsNaN(d) || double.IsInfinity(d)
                    ? "NULL"
                    : d.ToString("G17", CultureInfo.InvariantCulture);
            case decimal m:
                return m.ToString(CultureInfo.InvariantCulture);
            case DateTime dt:
                return $"'{dt.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}'";
            case DateTimeOffset dto:
                return $"'{dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture)}'";
            case DateOnly dOnly:
                return $"'{dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'";
            case TimeOnly tOnly:
                return $"'{tOnly.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}'";
            case byte[] bytes:
                return engine switch
                {
                    DatabaseEngine.PostgreSql => $"'\\x{Convert.ToHexString(bytes)}'",
                    _ => $"X'{Convert.ToHexString(bytes)}'"
                };
            case Guid g:
                return $"'{g}'";
            case MySqlDateTime mdt:
                return $"'{FormatMySqlDateTimeValue(mdt)}'";
            case TimeSpan ts when engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb:
                return $"'{FormatMySqlTimeSpanValue(ts)}'";
            default:
                var str = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                return QuoteStringLiteral(engine, str);
        }
    }

    public static string FormatMySqlDateTimeValue(MySqlDateTime value, bool dateOnly = false)
    {
        if (dateOnly)
            return string.Create(CultureInfo.InvariantCulture, $"{value.Year:0000}-{value.Month:00}-{value.Day:00}");

        if (value.Microsecond > 0)
        {
            var frac = value.Microsecond.ToString("000000", CultureInfo.InvariantCulture).TrimEnd('0');
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{value.Year:0000}-{value.Month:00}-{value.Day:00} {value.Hour:00}:{value.Minute:00}:{value.Second:00}.{frac}");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{value.Year:0000}-{value.Month:00}-{value.Day:00} {value.Hour:00}:{value.Minute:00}:{value.Second:00}");
    }

    public static string FormatMySqlTimeSpanValue(TimeSpan value)
    {
        long totalTicks = value.Ticks;
        bool negative = totalTicks < 0;
        ulong absTicks = negative
            ? (ulong)(-(totalTicks + 1)) + 1UL
            : (ulong)totalTicks;

        ulong totalSeconds = absTicks / (ulong)TimeSpan.TicksPerSecond;
        ulong remTicks = absTicks % (ulong)TimeSpan.TicksPerSecond;
        ulong microseconds = remTicks / 10UL;

        ulong hours = totalSeconds / 3600UL;
        ulong minutes = (totalSeconds % 3600UL) / 60UL;
        ulong seconds = totalSeconds % 60UL;
        var sign = negative ? "-" : string.Empty;

        if (microseconds > 0)
        {
            var frac = microseconds.ToString("000000", CultureInfo.InvariantCulture).TrimEnd('0');
            return string.Create(CultureInfo.InvariantCulture, $"{sign}{hours:00}:{minutes:00}:{seconds:00}.{frac}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{sign}{hours:00}:{minutes:00}:{seconds:00}");
    }

    public static string QuoteStringLiteral(DatabaseEngine engine, string text)
    {
        if (engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb)
        {
            var sb = new StringBuilder(text.Length + 4);
            sb.Append('\'');
            foreach (var ch in text)
            {
                switch (ch)
                {
                    case '\'': sb.Append("''"); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\0': sb.Append("\\0"); break;
                    default: sb.Append(ch); break;
                }
            }
            sb.Append('\'');
            return sb.ToString();
        }

        return $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    public static int FindFirstExecutableIndex(string sql, int start = 0, int? end = null)
    {
        if (string.IsNullOrEmpty(sql))
            return 0;

        int len = Math.Min(end ?? sql.Length, sql.Length);
        int i = Math.Clamp(start, 0, len);
        while (i < len)
        {
            if (char.IsWhiteSpace(sql[i]))
            {
                i++;
                continue;
            }
            if (i + 1 < len && sql[i] == '-' && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                    i++;
                continue;
            }
            if (i + 1 < len && sql[i] == '/' && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                continue;
            }
            break;
        }
        return i;
    }

    public static string StripLeadingCommentsAndWhitespace(string sql)
    {
        if (string.IsNullOrEmpty(sql))
            return string.Empty;

        int i = FindFirstExecutableIndex(sql);
        return i >= sql.Length ? string.Empty : sql[i..];
    }
}
