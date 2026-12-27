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

    public static string SelectionToTsv(
        GridSelectionExportData data,
        bool includeHeaders = false,
        string nullDisplay = "NULL")
    {
        if (data.Columns.Count == 0 || data.Rows.Count == 0)
            return string.Empty;

        if (!includeHeaders && data.Rows.Count == 1 && data.Columns.Count == 1)
        {
            if (data.IsCellIncluded is not null && !data.IsCellIncluded(0, 0))
                return string.Empty;

            var singleRow = data.Rows[0];
            var singleVal = singleRow.Length > 0 ? singleRow[0] : null;
            return singleVal is null || singleVal is DBNull ? nullDisplay : FormatCellDisplay(singleVal);
        }

        var sb = new StringBuilder();
        if (includeHeaders)
        {
            for (int c = 0; c < data.Columns.Count; c++)
            {
                if (c > 0)
                    sb.Append('\t');
                AppendTsvField(sb, data.Columns[c].Name);
            }
            sb.Append(Environment.NewLine);
        }

        for (int r = 0; r < data.Rows.Count; r++)
        {
            if (r > 0)
                sb.Append(Environment.NewLine);

            var row = data.Rows[r];
            for (int c = 0; c < data.Columns.Count; c++)
            {
                if (c > 0)
                    sb.Append('\t');

                if (data.IsCellIncluded is not null && !data.IsCellIncluded(r, c))
                    continue;

                var val = c < row.Length ? row[c] : null;
                var text = val is null || val is DBNull ? nullDisplay : FormatCellDisplay(val);
                AppendTsvField(sb, text);
            }
        }

        return sb.ToString();
    }

    public static string SelectionToCsv(
        GridSelectionExportData data,
        CsvExportOptions? options = null,
        bool includeHeaders = true)
    {
        if (data.Columns.Count == 0 || data.Rows.Count == 0)
            return string.Empty;

        var opts = options ?? CsvExportOptions.Default;
        char sep = opts.EffectiveSeparator[0];

        using var sw = new StringWriter();
        if (includeHeaders)
            WriteCsvHeaderRow(sw, data.Columns, sep);

        for (int r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            for (int c = 0; c < data.Columns.Count; c++)
            {
                if (c > 0)
                    sw.Write(sep);

                if (data.IsCellIncluded is not null && !data.IsCellIncluded(r, c))
                    continue;

                var val = c < row.Length ? row[c] : null;
                if (val is null || val is DBNull)
                    continue;

                var formatted = FormatCellDisplay(val);
                bool forceQuote = opts.QuoteTextColumns && IsTextColumnValue(data.Columns[c], val);
                WriteCsvField(sw, formatted, sep, forceQuote);
            }
            sw.WriteLine();
        }

        return sw.ToString().TrimEnd('\r', '\n');
    }

    public static string SelectionToJson(
        GridSelectionExportData data,
        bool indented = true,
        bool relaxedEscaping = true)
    {
        if (data.Columns.Count == 0 || data.Rows.Count == 0)
            return "[]";

        using var ms = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = relaxedEscaping ? JavaScriptEncoder.UnsafeRelaxedJsonEscaping : null
        };

        using (var writer = new Utf8JsonWriter(ms, options))
        {
            writer.WriteStartArray();
            for (int r = 0; r < data.Rows.Count; r++)
            {
                var row = data.Rows[r];
                writer.WriteStartObject();
                for (int c = 0; c < data.Columns.Count; c++)
                {
                    if (data.IsCellIncluded is not null && !data.IsCellIncluded(r, c))
                        continue;

                    var val = c < row.Length ? row[c] : null;
                    WriteJsonProperty(writer, data.Columns[c].Name, val);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public static string SelectionToInsertSql(
        GridSelectionExportData data,
        DatabaseEngine engine,
        string? schemaName,
        string? tableName)
    {
        if (data.Columns.Count == 0 || data.Rows.Count == 0)
            return string.Empty;

        var targetTable = !string.IsNullOrWhiteSpace(tableName)
            ? SqlDialectHelper.QualifyTable(engine, schemaName, tableName)
            : SqlDialectHelper.QuoteIdentifier(engine, "exported_table");

        string? uniformColsSql = null;
        if (data.IsCellIncluded is null)
            uniformColsSql = string.Join(", ", data.Columns.Select(c => SqlDialectHelper.QuoteIdentifier(engine, c.Name)));

        var sb = new StringBuilder();
        bool wroteLine = false;

        for (int r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            string colsSql;
            string valsSql;

            if (uniformColsSql is not null)
            {
                colsSql = uniformColsSql;
                var vals = new string[data.Columns.Count];
                for (int c = 0; c < data.Columns.Count; c++)
                {
                    var val = c < row.Length ? row[c] : null;
                    vals[c] = SqlDialectHelper.FormatLiteral(engine, val);
                }
                valsSql = string.Join(", ", vals);
            }
            else
            {
                var cols = new List<string>(data.Columns.Count);
                var vals = new List<string>(data.Columns.Count);
                for (int c = 0; c < data.Columns.Count; c++)
                {
                    if (!data.IsCellIncluded!(r, c))
                        continue;

                    cols.Add(SqlDialectHelper.QuoteIdentifier(engine, data.Columns[c].Name));
                    var val = c < row.Length ? row[c] : null;
                    vals.Add(SqlDialectHelper.FormatLiteral(engine, val));
                }

                if (cols.Count == 0)
                    continue;

                colsSql = string.Join(", ", cols);
                valsSql = string.Join(", ", vals);
            }

            if (wroteLine)
                sb.Append(Environment.NewLine);

            sb.Append("INSERT INTO ")
                .Append(targetTable)
                .Append(" (")
                .Append(colsSql)
                .Append(") VALUES (")
                .Append(valsSql)
                .Append(");");
            wroteLine = true;
        }

        return sb.ToString();
    }

    public static string SelectionToSqlInClause(GridSelectionExportData data, DatabaseEngine engine)
    {
        if (data.Columns.Count != 1 || data.Rows.Count == 0)
            return string.Empty;

        var literals = new List<string>(data.Rows.Count);
        for (int r = 0; r < data.Rows.Count; r++)
        {
            if (data.IsCellIncluded is not null && !data.IsCellIncluded(r, 0))
                continue;

            var row = data.Rows[r];
            var val = row.Length > 0 ? row[0] : null;
            if (val is null || val is DBNull)
                continue;

            literals.Add(SqlDialectHelper.FormatLiteral(engine, val));
        }

        return literals.Count == 0 ? string.Empty : $"({string.Join(", ", literals)})";
    }

    private static void AppendTsvField(StringBuilder sb, string field)
    {
        if (field.IndexOfAny(['\t', '\r', '\n', '"']) >= 0)
        {
            sb.Append('"');
            sb.Append(field.Replace("\"", "\"\"", StringComparison.Ordinal));
            sb.Append('"');
        }
        else
        {
            sb.Append(field);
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
            WriteJsonProperty(writer, columns[i].Name, row[i]);
        }
        writer.WriteEndObject();
    }

    private static void WriteJsonProperty(Utf8JsonWriter writer, string name, object? val)
    {
        if (val is null || val is DBNull)
        {
            writer.WriteNull(name);
            return;
        }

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

public sealed record GridSelectionExportData(
    IReadOnlyList<QueryColumn> Columns,
    IReadOnlyList<object?[]> Rows,
    Func<int, int, bool>? IsCellIncluded = null);
