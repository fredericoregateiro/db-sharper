using System.Numerics;
using MySqlConnector;

namespace DbSharper.Core.Sql;

public static class ColumnTypeHelper
{
    public static bool IsGenericOrEmptyTypeName(string? dataTypeName)
    {
        if (string.IsNullOrWhiteSpace(dataTypeName))
            return true;

        var trimmed = dataTypeName.Trim().ToLowerInvariant();
        return trimmed is "null" or "any" or "object" or "unknown";
    }

    public static string FormatCompactTypeName(string? rawDataTypeName)
    {
        if (IsGenericOrEmptyTypeName(rawDataTypeName))
            return string.Empty;

        var normalized = NormalizeWhitespaceLower(rawDataTypeName!);
        if (normalized is "tinyint(1)" or "bit(1)")
            return "BOOL";

        var stripped = StripTypeModifiers(normalized);
        if (string.IsNullOrEmpty(stripped))
            return string.Empty;

        return stripped switch
        {
            "integer" or "int" or "int4" or "int32" or "mediumint" => "INT",
            "bigint" or "int8" or "int64" => "BIGINT",
            "smallint" or "int2" or "int16" => "SMALLINT",
            "tinyint" => "TINYINT",
            "serial" or "serial4" => "SERIAL",
            "bigserial" or "serial8" => "BIGSERIAL",
            "smallserial" or "serial2" => "SMALLSERIAL",
            "boolean" or "bool" => "BOOL",
            "character varying" or "varchar" or "nvarchar" => "VARCHAR",
            "character" or "char" or "nchar" or "bpchar" => "CHAR",
            "text" or "ntext" or "clob" or "tinytext" or "mediumtext" or "longtext" => "TEXT",
            "double precision" or "double" or "float8" => "DOUBLE",
            "real" or "float4" => "REAL",
            "float" => "FLOAT",
            "decimal" or "dec" or "fixed" => "DECIMAL",
            "numeric" or "number" => "NUMERIC",
            "money" => "MONEY",
            "smallmoney" => "SMALLMONEY",
            "timestamp without time zone" or "timestamp" => "TIMESTAMP",
            "timestamp with time zone" or "timestamptz" => "TIMESTAMPTZ",
            "time without time zone" or "time" => "TIME",
            "time with time zone" or "timetz" => "TIMETZ",
            "datetime" or "datetime2" or "smalldatetime" => "DATETIME",
            "date" => "DATE",
            "blob" or "tinyblob" or "mediumblob" or "longblob" => "BLOB",
            "bytea" => "BYTEA",
            "varbinary" or "binary" => "BINARY",
            "uuid" or "uniqueidentifier" => "UUID",
            "json" => "JSON",
            "jsonb" => "JSONB",
            "xml" => "XML",
            _ => stripped.ToUpperInvariant()
        };
    }

    public static bool IsNumericTypeName(string? dataTypeName)
    {
        if (IsGenericOrEmptyTypeName(dataTypeName))
            return false;

        var normalized = NormalizeWhitespaceLower(dataTypeName!);
        if (normalized is "bool" or "boolean" or "bit" or "tinyint(1)" or "bit(1)")
            return false;

        if (normalized.Contains("point", StringComparison.Ordinal)
            || normalized.Contains("interval", StringComparison.Ordinal)
            || normalized.Contains("inet", StringComparison.Ordinal)
            || normalized.Contains("cidr", StringComparison.Ordinal)
            || normalized.Contains("macaddr", StringComparison.Ordinal)
            || normalized.Contains("char", StringComparison.Ordinal)
            || normalized.Contains("text", StringComparison.Ordinal)
            || normalized.Contains("clob", StringComparison.Ordinal)
            || normalized.Contains("blob", StringComparison.Ordinal)
            || normalized.Contains("bytea", StringComparison.Ordinal)
            || normalized.Contains("binary", StringComparison.Ordinal)
            || normalized.Contains("date", StringComparison.Ordinal)
            || normalized.Contains("time", StringComparison.Ordinal)
            || normalized.Contains("uuid", StringComparison.Ordinal)
            || normalized.Contains("json", StringComparison.Ordinal)
            || normalized.Contains("xml", StringComparison.Ordinal)
            || normalized.Contains("enum", StringComparison.Ordinal)
            || normalized.Contains("set", StringComparison.Ordinal)
            || normalized.Contains("reg", StringComparison.Ordinal))
        {
            return false;
        }

        var stripped = StripTypeModifiers(normalized);
        if (stripped is "int" or "integer" or "bigint" or "smallint" or "tinyint" or "mediumint"
            or "int2" or "int4" or "int8" or "int16" or "int32" or "int64"
            or "uint" or "uint16" or "uint32" or "uint64"
            or "serial" or "bigserial" or "smallserial" or "serial2" or "serial4" or "serial8"
            or "rowid" or "decimal" or "dec" or "numeric" or "number" or "fixed"
            or "money" or "smallmoney" or "real" or "float" or "float4" or "float8"
            or "double" or "double precision" or "unsigned big int")
        {
            return true;
        }

        // Handle SQLite flexible numeric declarations such as "unsigned int" or "big int"
        foreach (var token in stripped.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token is "int" or "integer" or "real" or "float" or "double" or "numeric" or "decimal")
                return true;
        }

        return false;
    }

    public static bool IsTextTypeName(string? dataTypeName)
    {
        if (IsGenericOrEmptyTypeName(dataTypeName))
            return false;

        if (IsNumericTypeName(dataTypeName))
            return false;

        var normalized = NormalizeWhitespaceLower(dataTypeName!);
        if (normalized is "bool" or "boolean" or "bit" or "tinyint(1)" or "bit(1)"
            || normalized.Contains("blob", StringComparison.Ordinal)
            || normalized.Contains("bytea", StringComparison.Ordinal)
            || normalized.Contains("binary", StringComparison.Ordinal)
            || normalized.Contains("date", StringComparison.Ordinal)
            || normalized.Contains("time", StringComparison.Ordinal)
            || normalized.Contains("interval", StringComparison.Ordinal))
        {
            return false;
        }

        if (normalized.Contains("char", StringComparison.Ordinal)
            || normalized.Contains("text", StringComparison.Ordinal)
            || normalized.Contains("clob", StringComparison.Ordinal))
        {
            return true;
        }

        var stripped = StripTypeModifiers(normalized);
        return stripped is "string" or "name" or "enum" or "set"
            or "json" or "jsonb" or "xml" or "uuid" or "uniqueidentifier";
    }

    public static bool IsNumericValue(object? value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong
            or float or double or decimal or BigInteger;

    public static string InferTypeNameFromValue(object? value) =>
        value switch
        {
            null or DBNull => string.Empty,
            bool => "BOOL",
            sbyte or byte or short or ushort or int or uint or long or ulong => "INT",
            decimal => "DECIMAL",
            float or double => "REAL",
            BigInteger => "NUMERIC",
            DateTime => "DATETIME",
            DateTimeOffset => "TIMESTAMPTZ",
            DateOnly => "DATE",
            TimeOnly => "TIME",
            MySqlDateTime => "DATETIME",
            Guid => "UUID",
            byte[] => "BLOB",
            string => "TEXT",
            _ => string.Empty
        };

    public static string InferTypeNameFromClrType(Type? clrType)
    {
        if (clrType is null)
            return string.Empty;

        var effective = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (effective == typeof(bool)) return "BOOL";
        if (effective == typeof(sbyte) || effective == typeof(byte)
            || effective == typeof(short) || effective == typeof(ushort)
            || effective == typeof(int) || effective == typeof(uint)
            || effective == typeof(long) || effective == typeof(ulong))
            return "INT";
        if (effective == typeof(decimal)) return "DECIMAL";
        if (effective == typeof(float) || effective == typeof(double)) return "REAL";
        if (effective == typeof(BigInteger)) return "NUMERIC";
        if (effective == typeof(DateTime)) return "DATETIME";
        if (effective == typeof(DateTimeOffset)) return "TIMESTAMPTZ";
        if (effective == typeof(DateOnly)) return "DATE";
        if (effective == typeof(TimeOnly)) return "TIME";
        if (effective == typeof(MySqlDateTime)) return "DATETIME";
        if (effective == typeof(Guid)) return "UUID";
        if (effective == typeof(byte[])) return "BLOB";
        if (effective == typeof(string)) return "TEXT";

        return string.Empty;
    }

    private static string NormalizeWhitespaceLower(string raw)
    {
        var parts = raw.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    private static string StripTypeModifiers(string normalizedLower)
    {
        var s = normalizedLower;
        int parenIdx = s.IndexOf('(');
        if (parenIdx >= 0)
        {
            int closeIdx = s.IndexOf(')', parenIdx);
            if (closeIdx > parenIdx)
            {
                var before = s[..parenIdx].Trim();
                var after = s[(closeIdx + 1)..].Trim();
                s = string.IsNullOrEmpty(after) ? before : $"{before} {after}";
            }
            else
            {
                s = s[..parenIdx].Trim();
            }
        }

        // Remove trailing storage/sign modifiers (MySQL: "int unsigned zerofill")
        while (true)
        {
            if (s.EndsWith(" unsigned", StringComparison.Ordinal))
                s = s[..^" unsigned".Length].TrimEnd();
            else if (s.EndsWith(" signed", StringComparison.Ordinal))
                s = s[..^" signed".Length].TrimEnd();
            else if (s.EndsWith(" zerofill", StringComparison.Ordinal))
                s = s[..^" zerofill".Length].TrimEnd();
            else
                break;
        }

        return s;
    }
}
