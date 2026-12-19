using System.Globalization;
using System.Numerics;
using DbSharper.Core.Export;
using DbSharper.Core.Models;
using MySqlConnector;

namespace DbSharper.Core.Sql;

public static class ResultRowSorter
{
    public static int[] GetSortedRowIndices(
        QueryResult result,
        int columnIndex,
        bool descending,
        Func<int, object?>? valueAccessor = null)
    {
        int rowCount = result.Rows.Count;
        if (rowCount == 0)
            return [];

        var indices = new int[rowCount];
        for (int i = 0; i < rowCount; i++)
            indices[i] = i;

        if (columnIndex < 0 || columnIndex >= result.Columns.Count)
            return indices;

        var values = new object?[rowCount];
        for (int i = 0; i < rowCount; i++)
        {
            object? raw = valueAccessor is not null
                ? valueAccessor(i)
                : (columnIndex < result.Rows[i].Length ? result.Rows[i][columnIndex] : null);
            values[i] = raw is DBNull ? null : raw;
        }

        bool isNumericColumn = ColumnTypeHelper.IsNumericTypeName(result.Columns[columnIndex].DataTypeName);

        Array.Sort(indices, (a, b) =>
        {
            var va = values[a];
            var vb = values[b];

            if (va is null && vb is null)
                return a.CompareTo(b);
            if (va is null)
                return 1; // NULLS LAST in both ASC and DESC
            if (vb is null)
                return -1; // NULLS LAST in both ASC and DESC

            int cmp = CompareNonNullValues(va, vb, isNumericColumn);
            if (descending)
                cmp = -cmp;

            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        return indices;
    }

    private static int CompareNonNullValues(object a, object b, bool isNumericColumn)
    {
        if (TryToNumeric(a, isNumericColumn, out var decA, out var dblA)
            && TryToNumeric(b, isNumericColumn, out var decB, out var dblB))
        {
            if (decA.HasValue && decB.HasValue)
                return decA.Value.CompareTo(decB.Value);

            return dblA.CompareTo(dblB);
        }

        if (a is bool ba && b is bool bb)
            return ba.CompareTo(bb);

        if (a is DateTime dta && b is DateTime dtb)
            return dta.CompareTo(dtb);

        if (a is DateTimeOffset dtoa && b is DateTimeOffset dtob)
            return dtoa.CompareTo(dtob);

        if (a is DateOnly doa && b is DateOnly dob)
            return doa.CompareTo(dob);

        if (a is TimeOnly toa && b is TimeOnly tob)
            return toa.CompareTo(tob);

        if (a is MySqlDateTime mdta && b is MySqlDateTime mdtb)
        {
            return (mdta.Year, mdta.Month, mdta.Day, mdta.Hour, mdta.Minute, mdta.Second, mdta.Microsecond)
                .CompareTo((mdtb.Year, mdtb.Month, mdtb.Day, mdtb.Hour, mdtb.Minute, mdtb.Second, mdtb.Microsecond));
        }

        if (a is Guid ga && b is Guid gb)
            return ga.CompareTo(gb);

        if (a is byte[] bytesA && b is byte[] bytesB)
            return bytesA.AsSpan().SequenceCompareTo(bytesB.AsSpan());

        var sa = DataExporter.FormatCellDisplay(a);
        var sb = DataExporter.FormatCellDisplay(b);
        int textCmp = StringComparer.OrdinalIgnoreCase.Compare(sa, sb);
        return textCmp != 0 ? textCmp : StringComparer.Ordinal.Compare(sa, sb);
    }

    private static bool TryToNumeric(object value, bool allowNumericString, out decimal? decimalVal, out double doubleVal)
    {
        switch (value)
        {
            case decimal m:
                decimalVal = m;
                doubleVal = (double)m;
                return true;
            case long l:
                decimalVal = l;
                doubleVal = l;
                return true;
            case int i:
                decimalVal = i;
                doubleVal = i;
                return true;
            case ulong ul:
                decimalVal = ul;
                doubleVal = ul;
                return true;
            case uint ui:
                decimalVal = ui;
                doubleVal = ui;
                return true;
            case short s:
                decimalVal = s;
                doubleVal = s;
                return true;
            case ushort us:
                decimalVal = us;
                doubleVal = us;
                return true;
            case sbyte sb:
                decimalVal = sb;
                doubleVal = sb;
                return true;
            case byte b:
                decimalVal = b;
                doubleVal = b;
                return true;
            case double d:
                decimalVal = null;
                doubleVal = d;
                return true;
            case float f:
                decimalVal = null;
                doubleVal = f;
                return true;
            case BigInteger bi:
                if (bi <= (BigInteger)decimal.MaxValue && bi >= (BigInteger)decimal.MinValue)
                {
                    decimalVal = (decimal)bi;
                    doubleVal = (double)bi;
                }
                else
                {
                    decimalVal = null;
                    doubleVal = (double)bi;
                }
                return true;
            case string str when allowNumericString:
                var trimmed = str.Trim();
                if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                {
                    decimalVal = parsedDec;
                    doubleVal = (double)parsedDec;
                    return true;
                }
                if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsedDbl)
                    && !double.IsNaN(parsedDbl))
                {
                    decimalVal = null;
                    doubleVal = parsedDbl;
                    return true;
                }
                break;
        }

        decimalVal = null;
        doubleVal = 0;
        return false;
    }
}
