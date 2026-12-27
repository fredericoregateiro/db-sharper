using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class ResultGridSelectionAndCopyTests
{
    [Fact]
    public void SelectionModel_SingleCellAndRectangularExtensionInAllDirections()
    {
        var model = new ResultGridSelectionModel();
        Assert.True(model.IsEmpty);
        Assert.False(model.HasSelection);
        Assert.Equal(0, model.SelectedCellCount);

        model.SelectSingleCell(3, 2);
        Assert.True(model.HasSelection);
        Assert.Equal(1, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(3, 2));
        Assert.False(model.IsCellSelected(3, 3));

        // Down-right
        model.ExtendCellRangeTo(5, 4);
        Assert.Equal(9, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(3, 2));
        Assert.True(model.IsCellSelected(5, 4));
        Assert.False(model.IsCellSelected(2, 2));

        // Up-left
        model.ExtendCellRangeTo(1, 0);
        Assert.Equal(9, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(1, 0));
        Assert.True(model.IsCellSelected(3, 2));
        Assert.False(model.IsCellSelected(4, 3));

        // Up-right
        model.ExtendCellRangeTo(1, 4);
        Assert.Equal(9, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(1, 4));
        Assert.True(model.IsCellSelected(3, 2));

        // Down-left
        model.ExtendCellRangeTo(5, 0);
        Assert.Equal(9, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(5, 0));
        Assert.True(model.IsCellSelected(3, 2));
        Assert.Equal(5, model.ActiveRow);
        Assert.Equal(0, model.ActiveColumn);
        Assert.Equal(3, model.AnchorRow);
        Assert.Equal(2, model.AnchorColumn);
    }

    [Fact]
    public void SelectionModel_RowsColumnsAndSelectAll()
    {
        var model = new ResultGridSelectionModel();

        // Single row
        model.SelectRow(2, totalColumns: 5);
        Assert.Equal(5, model.SelectedCellCount);
        Assert.True(model.IsRowFullySelected(2, 5));
        Assert.False(model.IsRowFullySelected(1, 5));
        Assert.True(model.HasSelectedCellInRow(2));
        Assert.Equal(5, model.GetSelectedColumnCount(10, 5));

        // Extend rows upward
        model.ExtendRowRangeTo(0, totalColumns: 5);
        Assert.Equal(15, model.SelectedCellCount);
        Assert.True(model.IsRowFullySelected(0, 5));
        Assert.True(model.IsRowFullySelected(1, 5));
        Assert.True(model.IsRowFullySelected(2, 5));
        Assert.False(model.IsRowFullySelected(3, 5));

        // Single column
        model.SelectColumn(1, totalRows: 4);
        Assert.Equal(4, model.SelectedCellCount);
        Assert.True(model.IsColumnFullySelected(1, 4));
        Assert.False(model.IsColumnFullySelected(0, 4));
        Assert.True(model.HasSelectedCellInColumn(1));
        Assert.Equal(1, model.GetSelectedColumnCount(4, 5));

        // Extend columns rightward
        model.ExtendColumnRangeTo(3, totalRows: 4);
        Assert.Equal(12, model.SelectedCellCount);
        Assert.True(model.IsColumnFullySelected(1, 4));
        Assert.True(model.IsColumnFullySelected(2, 4));
        Assert.True(model.IsColumnFullySelected(3, 4));
        Assert.Equal(3, model.GetSelectedColumnCount(4, 5));

        // SelectAll preserves active cell if valid
        model.SelectSingleCell(2, 3);
        model.SelectAll(totalRows: 10, totalColumns: 5);
        Assert.Equal(50, model.SelectedCellCount);
        Assert.Equal(2, model.ActiveRow);
        Assert.Equal(3, model.ActiveColumn);
        Assert.True(model.IsRowFullySelected(9, 5));
        Assert.True(model.IsColumnFullySelected(4, 10));

        // Collapse returns to active cell
        model.CollapseToActiveCell();
        Assert.Equal(1, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(2, 3));
        Assert.False(model.IsCellSelected(0, 0));
    }

    [Fact]
    public void SelectionModel_ToggleOrAdd_SupportsNonContiguousAndSplitting()
    {
        var model = new ResultGridSelectionModel();

        // Start with 3x3 rectangle (rows 0..2, cols 0..2)
        model.SelectSingleCell(0, 0);
        model.ExtendCellRangeTo(2, 2);
        Assert.Equal(9, model.SelectedCellCount);

        // Toggle off center cell (1,1) -> splits into disjoint strips, count = 8
        bool added = model.ToggleOrAddCell(1, 1);
        Assert.False(added);
        Assert.Equal(8, model.SelectedCellCount);
        Assert.False(model.IsCellSelected(1, 1));
        Assert.True(model.IsCellSelected(0, 0));
        Assert.True(model.IsCellSelected(1, 0));
        Assert.True(model.IsCellSelected(1, 2));
        Assert.True(model.IsCellSelected(2, 2));

        var (rows, cols, isUniform) = model.GetSelectedRowAndColumnIndices(5, 5);
        Assert.Equal([0, 1, 2], rows);
        Assert.Equal([0, 1, 2], cols);
        Assert.False(isUniform);

        // Add disjoint cell (4,4)
        Assert.True(model.ToggleOrAddCell(4, 4));
        Assert.Equal(9, model.SelectedCellCount);
        Assert.True(model.IsCellSelected(4, 4));

        // Row toggle-off inside multi-row selection
        model.SelectRow(0, 4);
        model.ExtendRowRangeTo(2, 4);
        Assert.Equal(12, model.SelectedCellCount);
        Assert.False(model.ToggleOrAddRow(1, 4));
        Assert.Equal(8, model.SelectedCellCount);
        Assert.True(model.IsRowFullySelected(0, 4));
        Assert.False(model.HasSelectedCellInRow(1));
        Assert.True(model.IsRowFullySelected(2, 4));

        // Column toggle-off inside multi-column selection
        model.SelectColumn(0, 5);
        model.ExtendColumnRangeTo(3, 5);
        Assert.Equal(20, model.SelectedCellCount);
        Assert.False(model.ToggleOrAddColumn(2, 5));
        Assert.Equal(15, model.SelectedCellCount);
        Assert.True(model.IsColumnFullySelected(0, 5));
        Assert.True(model.IsColumnFullySelected(1, 5));
        Assert.False(model.HasSelectedCellInColumn(2));
        Assert.True(model.IsColumnFullySelected(3, 5));
        Assert.Equal(3, model.GetSelectedColumnCount(5, 5));

        var (colRows, colIndices, colsUniform) = model.GetSelectedRowAndColumnIndices(5, 5);
        Assert.Equal([0, 1, 2, 3, 4], colRows);
        Assert.Equal([0, 1, 3], colIndices);
        Assert.True(colsUniform);
    }

    [Fact]
    public void SelectionModel_ClampToBounds_TrimsOrClearsOutOfRangeSelection()
    {
        var model = new ResultGridSelectionModel();
        model.SelectSingleCell(2, 1);
        model.ExtendCellRangeTo(9, 4);

        model.ClampToBounds(totalRows: 5, totalColumns: 3);
        Assert.Equal(6, model.SelectedCellCount); // rows 2..4 (3) x cols 1..2 (2)
        var (rows, cols, isUniform) = model.GetSelectedRowAndColumnIndices(5, 3);
        Assert.Equal([2, 3, 4], rows);
        Assert.Equal([1, 2], cols);
        Assert.True(isUniform);

        model.ClampToBounds(totalRows: 0, totalColumns: 3);
        Assert.True(model.IsEmpty);
    }

    [Fact]
    public void SelectionModel_LargeGrid_SelectAllAndSelectColumnAreConstantTime()
    {
        var model = new ResultGridSelectionModel();

        model.SelectAll(100_000, 50);
        Assert.Equal(5_000_000L, model.SelectedCellCount);
        Assert.True(model.IsRowFullySelected(99_999, 50));
        Assert.True(model.IsColumnFullySelected(49, 100_000));
        Assert.Equal(50, model.GetSelectedColumnCount(100_000, 50));

        model.SelectColumn(2, 100_000);
        Assert.Equal(100_000L, model.SelectedCellCount);
        Assert.True(model.IsColumnFullySelected(2, 100_000));
        Assert.False(model.IsColumnFullySelected(1, 100_000));
        Assert.Equal(1, model.GetSelectedColumnCount(100_000, 50));
    }

    [Fact]
    public void SelectionToTsv_FormatsSingleCellMultiCellHeadersQuotingAndSparse()
    {
        var cols = new[]
        {
            new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
            new QueryColumn { Name = "note", DataTypeName = "TEXT", Ordinal = 1 }
        };

        // Single cell with newline - raw, no quoting
        var singleNewline = new GridSelectionExportData([cols[1]], [["line1\nline2"]]);
        Assert.Equal("line1\nline2", DataExporter.SelectionToTsv(singleNewline));

        // Single NULL cell - keeps "NULL"
        var singleNull = new GridSelectionExportData([cols[1]], [[null]]);
        Assert.Equal("NULL", DataExporter.SelectionToTsv(singleNull));

        // Multi-cell with headers and TSV quoting
        var multi = new GridSelectionExportData(
            cols,
            [
                [1, "has\ttab and \"quote\""],
                [2, null],
                [3, "line1\nline2"]
            ]);
        var tsv = DataExporter.SelectionToTsv(multi, includeHeaders: true);
        var expected = string.Join(
            Environment.NewLine,
            "id\tnote",
            "1\t\"has\ttab and \"\"quote\"\"\"",
            "2\tNULL",
            "3\t\"line1\nline2\"");
        Assert.Equal(expected, tsv);

        // Single column with multiple rows
        var singleCol = new GridSelectionExportData([cols[0]], [[10], [20], [30]]);
        Assert.Equal($"10{Environment.NewLine}20{Environment.NewLine}30", DataExporter.SelectionToTsv(singleCol));

        // Sparse selection leaves unselected cells empty
        var sparse = new GridSelectionExportData(
            cols,
            [[1, "a"], [2, "b"]],
            IsCellIncluded: (r, c) => (r == 0 && c == 0) || (r == 1 && c == 1));
        Assert.Equal($"1\t{Environment.NewLine}\tb", DataExporter.SelectionToTsv(sparse));
    }

    [Fact]
    public void SelectionToCsv_IncludesHeadersHonorsOptionsAndHandlesSubsetsAndNulls()
    {
        var cols = new[]
        {
            new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
            new QueryColumn { Name = "name", DataTypeName = "VARCHAR(50)", Ordinal = 1 }
        };

        var data = new GridSelectionExportData(
            cols,
            [
                [1, "Ada; \"Lovelace\""],
                [2, null]
            ]);

        var opts = new CsvExportOptions(Separator: ";", QuoteTextColumns: true);
        var csv = DataExporter.SelectionToCsv(data, opts, includeHeaders: true);
        var lines = csv.Split(["\r\n", "\n"], StringSplitOptions.None);
        Assert.Equal(["id;name", "1;\"Ada; \"\"Lovelace\"\"\"", "2;"], lines);

        var noHeaderCsv = DataExporter.SelectionToCsv(data, CsvExportOptions.Default, includeHeaders: false);
        var noHeaderLines = noHeaderCsv.Split(["\r\n", "\n"], StringSplitOptions.None);
        Assert.Equal(["1,\"Ada; \"\"Lovelace\"\"\"", "2,"], noHeaderLines);
    }

    [Fact]
    public void SelectionToJson_AlwaysReturnsArrayAndHandlesSparseAndUtf8()
    {
        var cols = new[]
        {
            new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
            new QueryColumn { Name = "city", DataTypeName = "TEXT", Ordinal = 1 },
            new QueryColumn { Name = "active", DataTypeName = "BOOL", Ordinal = 2 }
        };

        // Single row -> still a JSON array with 1 object
        var singleRow = new GridSelectionExportData(cols, [[1, "São Paulo", true]]);
        var singleJson = DataExporter.SelectionToJson(singleRow);
        Assert.StartsWith("[", singleJson.TrimStart());
        Assert.EndsWith("]", singleJson.TrimEnd());
        Assert.Contains("\"id\": 1", singleJson);
        Assert.Contains("\"city\": \"São Paulo\"", singleJson);
        Assert.DoesNotContain("\\u00e3", singleJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"active\": true", singleJson);

        // Sparse selection omits unselected keys
        var sparse = new GridSelectionExportData(
            cols,
            [[1, "Lisbon", true], [2, null, false]],
            IsCellIncluded: (r, c) => (r == 0 && c != 2) || (r == 1 && c == 1));
        var sparseJson = DataExporter.SelectionToJson(sparse, indented: false);
        Assert.Equal("[{\"id\":1,\"city\":\"Lisbon\"},{\"city\":null}]", sparseJson);

        // Empty selection
        var empty = new GridSelectionExportData([], []);
        Assert.Equal("[]", DataExporter.SelectionToJson(empty));
    }

    [Fact]
    public void SelectionToInsertSql_RespectsDialectsFallbackAndSparse()
    {
        var cols = new[]
        {
            new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
            new QueryColumn { Name = "name", DataTypeName = "TEXT", Ordinal = 1 },
            new QueryColumn { Name = "active", DataTypeName = "BOOL", Ordinal = 2 }
        };

        var data = new GridSelectionExportData(
            cols,
            [
                [1, "O'Brien\\dev", true],
                [2, null, false]
            ]);

        var pgSql = DataExporter.SelectionToInsertSql(data, DatabaseEngine.PostgreSql, "public", "users");
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "INSERT INTO \"public\".\"users\" (\"id\", \"name\", \"active\") VALUES (1, 'O''Brien\\dev', TRUE);",
                "INSERT INTO \"public\".\"users\" (\"id\", \"name\", \"active\") VALUES (2, NULL, FALSE);"),
            pgSql);

        var mySql = DataExporter.SelectionToInsertSql(data, DatabaseEngine.MySql, null, "users");
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "INSERT INTO `users` (`id`, `name`, `active`) VALUES (1, 'O''Brien\\\\dev', TRUE);",
                "INSERT INTO `users` (`id`, `name`, `active`) VALUES (2, NULL, FALSE);"),
            mySql);

        var sqliteFallback = DataExporter.SelectionToInsertSql(data, DatabaseEngine.Sqlite, null, null);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "INSERT INTO \"exported_table\" (\"id\", \"name\", \"active\") VALUES (1, 'O''Brien\\dev', 1);",
                "INSERT INTO \"exported_table\" (\"id\", \"name\", \"active\") VALUES (2, NULL, 0);"),
            sqliteFallback);

        // Sparse selection emits only included columns per row
        var sparse = new GridSelectionExportData(
            cols,
            [[1, "Alice", true], [2, "Bob", false]],
            IsCellIncluded: (r, c) => (r == 0 && c == 0) || (r == 1 && c == 1));
        var sparseSql = DataExporter.SelectionToInsertSql(sparse, DatabaseEngine.Sqlite, "main", "users");
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "INSERT INTO \"users\" (\"id\") VALUES (1);",
                "INSERT INTO \"users\" (\"name\") VALUES ('Bob');"),
            sparseSql);
    }

    [Fact]
    public void SelectionToSqlInClause_FormatsLiteralsSkipsNullsAndHandlesAllNull()
    {
        var intCol = new[] { new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 } };
        var intData = new GridSelectionExportData(intCol, [[1], [null], [2], [DBNull.Value], [3]]);
        Assert.Equal("(1, 2, 3)", DataExporter.SelectionToSqlInClause(intData, DatabaseEngine.PostgreSql));

        var strCol = new[] { new QueryColumn { Name = "code", DataTypeName = "TEXT", Ordinal = 0 } };
        var strData = new GridSelectionExportData(strCol, [["A'1"], ["B\\2"], [null]]);
        Assert.Equal("('A''1', 'B\\\\2')", DataExporter.SelectionToSqlInClause(strData, DatabaseEngine.MySql));
        Assert.Equal("('A''1', 'B\\2')", DataExporter.SelectionToSqlInClause(strData, DatabaseEngine.Sqlite));

        var allNull = new GridSelectionExportData(intCol, [[null], [DBNull.Value]]);
        Assert.Equal(string.Empty, DataExporter.SelectionToSqlInClause(allNull, DatabaseEngine.Sqlite));
    }
}
