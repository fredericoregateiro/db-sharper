using System.Globalization;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public static class CellValueConverter
{
    public static object? ConvertForColumn(string? text, QueryColumn column, object? originalValue)
    {
        if (text is null)
            return null;

        var dt = (column.DataTypeName ?? string.Empty).Trim().ToLowerInvariant();
        var trimmed = text.Trim();

        if (IsBooleanType(dt, originalValue))
        {
            if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
                return true;
            if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
                return false;
            return text;
        }

        if (IsIntegerType(dt, originalValue))
        {
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                return intVal;
            return text;
        }

        if (IsDecimalType(dt, originalValue))
        {
            if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
                return decVal;
            return text;
        }

        if (IsFloatingPointType(dt, originalValue))
        {
            if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var dblVal))
                return dblVal;
            return text;
        }

        return text;
    }

    private static bool IsBooleanType(string dt, object? originalValue)
    {
        if (originalValue is bool)
            return true;

        return dt is "bool" or "boolean" or "bit(1)";
    }

    private static bool IsIntegerType(string dt, object? originalValue)
    {
        if (originalValue is byte or sbyte or short or ushort or int or uint or long or ulong)
            return true;

        if (string.IsNullOrEmpty(dt) || dt.Contains("point", StringComparison.Ordinal) || dt.Contains("interval", StringComparison.Ordinal))
            return false;

        return dt.Contains("int", StringComparison.Ordinal) || dt.Contains("serial", StringComparison.Ordinal);
    }

    private static bool IsDecimalType(string dt, object? originalValue)
    {
        if (originalValue is decimal)
            return true;

        return dt.StartsWith("decimal", StringComparison.Ordinal)
            || dt.StartsWith("numeric", StringComparison.Ordinal)
            || dt.StartsWith("money", StringComparison.Ordinal)
            || dt.StartsWith("smallmoney", StringComparison.Ordinal);
    }

    private static bool IsFloatingPointType(string dt, object? originalValue)
    {
        if (originalValue is float or double)
            return true;

        return dt.StartsWith("real", StringComparison.Ordinal)
            || dt.StartsWith("double", StringComparison.Ordinal)
            || dt.StartsWith("float", StringComparison.Ordinal);
    }
}
