using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using MySqlConnector;

namespace DbSharper.Core.Export;

public static class DataExporter
{
    public static string FormatCellDisplay(object? value)
    {
        if (value is null || value is DBNull)
            return string.Empty;

        return value switch
        {
            byte[] bytes => $"0x{Convert.ToHexString(bytes)}",
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            MySqlDateTime mdt => SqlDialectHelper.FormatMySqlDateTimeValue(mdt),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    public static void ExportCsv(QueryResult result, TextWriter writer, CsvExportOptions? options = null)
    {
        var opts = options ?? CsvExportOptions.Default;
        char sep = opts.EffectiveSeparator[0];

        WriteCsvHeaderRow(writer, result.Columns, sep);
        foreach (var row in result.Rows)
            WriteCsvDataRow(writer, result.Columns, row, sep, opts.QuoteTextColumns);
    }

    public static void ExportCsv(QueryResult result, Stream output, CsvExportOptions? options = null)
    {
        var opts = options ?? CsvExportOptions.Default;
        using var writer = new StreamWriter(output, opts.ResolveEncoding(), bufferSize: 4096, leaveOpen: true);
        ExportCsv(result, writer, opts);
        writer.Flush();
    }

    public static string RowToCsv(QueryResult result, object?[] row, CsvExportOptions? options = null)
    {
        var opts = options ?? CsvExportOptions.Default;
        char sep = opts.EffectiveSeparator[0];

        using var sw = new StringWriter();
        WriteCsvDataRow(sw, result.Columns, row, sep, opts.QuoteTextColumns);
        return sw.ToString().TrimEnd('\r', '\n');
    }

    public static void ExportJson(QueryResult result, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        writer.WriteStartArray();
        foreach (var row in result.Rows)
        {
            WriteJsonRowObject(writer, result.Columns, row);
        }
        writer.WriteEndArray();
        writer.Flush();
    }

    public static string RowToJson(QueryResult result, object?[] row)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            WriteJsonRowObject(writer, result.Columns, row);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string FormatJson(
        QueryResult result,
        IReadOnlyList<int>? rowIndices = null,
        bool indented = true,
        bool relaxedEscaping = true)
    {
        IEnumerable<object?[]> rows = rowIndices is null
            ? result.Rows
            : EnumerateRowsByIndex(result.Rows, rowIndices);

        return FormatJson(result.Columns, rows, indented, relaxedEscaping);
    }

    public static string FormatJson(
        IReadOnlyList<QueryColumn> columns,
        IEnumerable<object?[]> rows,
        bool indented = true,
        bool relaxedEscaping = true)
    {
        using var ms = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = relaxedEscaping ? JavaScriptEncoder.UnsafeRelaxedJsonEscaping : null
        };

        using (var writer = new Utf8JsonWriter(ms, options))
        {
            writer.WriteStartArray();
            foreach (var row in rows)
            {
                WriteJsonRowObject(writer, columns, row);
            }
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static IEnumerable<object?[]> EnumerateRowsByIndex(
        IReadOnlyList<object?[]> rows,
        IReadOnlyList<int> rowIndices)
    {
        for (int i = 0; i < rowIndices.Count; i++)
        {
            int idx = rowIndices[i];
            if (idx >= 0 && idx < rows.Count)
                yield return rows[idx];
        }
    }

    public static void ExportInsertSql(QueryResult result, DatabaseEngine engine, string tableName, TextWriter writer)
    {
        if (result.Columns.Count == 0)
            return;

        var quotedTable = SqlDialectHelper.QuoteIdentifier(engine, tableName);
        var colsSql = string.Join(", ", result.Columns.Select(c => SqlDialectHelper.QuoteIdentifier(engine, c.Name)));

        foreach (var row in result.Rows)
        {
            var valsSql = string.Join(", ", row.Select(v => SqlDialectHelper.FormatLiteral(engine, v)));
            writer.WriteLine($"INSERT INTO {quotedTable} ({colsSql}) VALUES ({valsSql});");
        }
    }

    private static void WriteCsvHeaderRow(TextWriter writer, IReadOnlyList<QueryColumn> columns, char separator)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (i > 0)
                writer.Write(separator);

            WriteCsvField(writer, columns[i].Name, separator, forceQuote: false);
        }
        writer.WriteLine();
    }

    private static void WriteCsvDataRow(
        TextWriter writer,
        IReadOnlyList<QueryColumn> columns,
        object?[] row,
        char separator,
        bool quoteTextColumns)
    {
        for (int i = 0; i < row.Length; i++)
        {
            if (i > 0)
                writer.Write(separator);

            var val = row[i];
            if (val is null || val is DBNull)
                continue;

            var formatted = FormatCellDisplay(val);
            bool forceQuote = false;
            if (quoteTextColumns)
            {
                var col = i < columns.Count ? columns[i] : null;
                forceQuote = IsTextColumnValue(col, val);
            }

            WriteCsvField(writer, formatted, separator, forceQuote);
        }
        writer.WriteLine();
    }

    private static void WriteCsvField(TextWriter writer, string field, char separator, bool forceQuote)
    {
        if (forceQuote || field.IndexOfAny([separator, '"', '\r', '\n']) >= 0)
        {
            writer.Write('"');
            writer.Write(field.Replace("\"", "\"\"", StringComparison.Ordinal));
            writer.Write('"');
        }
        else
        {
            writer.Write(field);
        }
    }

    private static bool IsTextColumnValue(QueryColumn? column, object? value)
    {
        if (column is not null && !ColumnTypeHelper.IsGenericOrEmptyTypeName(column.DataTypeName))
            return ColumnTypeHelper.IsTextTypeName(column.DataTypeName);

        return value is string or char;
    }

    private static void WriteJsonRowObject(Utf8JsonWriter writer, IReadOnlyList<QueryColumn> columns, object?[] row)
    {
        writer.WriteStartObject();
        for (int i = 0; i < columns.Count && i < row.Length; i++)
        {
            var name = columns[i].Name;
            var val = row[i];
            if (val is null || val is DBNull)
            {
                writer.WriteNull(name);
            }
            else
            {
                switch (val)
                {
                    case bool b: writer.WriteBoolean(name, b); break;
                    case int iv: writer.WriteNumber(name, iv); break;
                    case long lv: writer.WriteNumber(name, lv); break;
                    case short sv: writer.WriteNumber(name, sv); break;
                    case sbyte sbv: writer.WriteNumber(name, sbv); break;
                    case byte bv: writer.WriteNumber(name, bv); break;
                    case ushort usv: writer.WriteNumber(name, usv); break;
                    case uint uiv: writer.WriteNumber(name, uiv); break;
                    case ulong ulv: writer.WriteNumber(name, ulv); break;
                    case float fv when !float.IsNaN(fv) && !float.IsInfinity(fv): writer.WriteNumber(name, fv); break;
                    case double dv when !double.IsNaN(dv) && !double.IsInfinity(dv): writer.WriteNumber(name, dv); break;
                    case decimal mv: writer.WriteNumber(name, mv); break;
                    default: writer.WriteString(name, FormatCellDisplay(val)); break;
                }
            }
        }
        writer.WriteEndObject();
    }
}
