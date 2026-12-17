using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class ResultGridSupportTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dbsharper_grid_test_{Guid.NewGuid():N}.sqlite");

    public void Dispose()
    {
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Theory]
    [InlineData("integer", "INT")]
    [InlineData("INTEGER", "INT")]
    [InlineData("int4", "INT")]
    [InlineData("int(11) unsigned", "INT")]
    [InlineData("bigint", "BIGINT")]
    [InlineData("int8", "BIGINT")]
    [InlineData("smallint", "SMALLINT")]
    [InlineData("int2", "SMALLINT")]
    [InlineData("tinyint(1)", "BOOL")]
    [InlineData("bit(1)", "BOOL")]
    [InlineData("boolean", "BOOL")]
    [InlineData("character varying(255)", "VARCHAR")]
    [InlineData("varchar(100)", "VARCHAR")]
    [InlineData("bpchar", "CHAR")]
    [InlineData("TEXT", "TEXT")]
    [InlineData("decimal(10, 2)", "DECIMAL")]
    [InlineData("numeric(18,4)", "NUMERIC")]
    [InlineData("double precision", "DOUBLE")]
    [InlineData("float8", "DOUBLE")]
    [InlineData("real", "REAL")]
    [InlineData("float4", "REAL")]
    [InlineData("timestamp without time zone", "TIMESTAMP")]
    [InlineData("timestamp with time zone", "TIMESTAMPTZ")]
    [InlineData("uuid", "UUID")]
    [InlineData("jsonb", "JSONB")]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("ANY", "")]
    [InlineData("NULL", "")]
    public void FormatCompactTypeName_NormalizesProviderTypes(string? raw, string expected)
    {
        Assert.Equal(expected, ColumnTypeHelper.FormatCompactTypeName(raw));
    }

    [Theory]
    [InlineData("int", true)]
    [InlineData("INTEGER", true)]
    [InlineData("int4", true)]
    [InlineData("bigint unsigned", true)]
    [InlineData("decimal(10,2)", true)]
    [InlineData("numeric", true)]
    [InlineData("real", true)]
    [InlineData("double precision", true)]
    [InlineData("float8", true)]
    [InlineData("serial", true)]
    [InlineData("money", true)]
    [InlineData("unsigned big int", true)]
    [InlineData("bool", false)]
    [InlineData("boolean", false)]
    [InlineData("tinyint(1)", false)]
    [InlineData("bit(1)", false)]
    [InlineData("point", false)]
    [InlineData("interval", false)]
    [InlineData("text", false)]
    [InlineData("varchar(50)", false)]
    [InlineData("timestamp", false)]
    [InlineData("date", false)]
    [InlineData("uuid", false)]
    [InlineData("json", false)]
    [InlineData("bytea", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsNumericTypeName_DistinguishesNumericFromNonNumeric(string? typeName, bool expected)
    {
        Assert.Equal(expected, ColumnTypeHelper.IsNumericTypeName(typeName));
    }

    [Fact]
    public void IsNumericValue_DetectsNumericClrTypes()
    {
        Assert.True(ColumnTypeHelper.IsNumericValue(42));
        Assert.True(ColumnTypeHelper.IsNumericValue(42L));
        Assert.True(ColumnTypeHelper.IsNumericValue(3.14m));
        Assert.True(ColumnTypeHelper.IsNumericValue(3.14));
        Assert.True(ColumnTypeHelper.IsNumericValue((byte)1));
        Assert.False(ColumnTypeHelper.IsNumericValue("123"));
        Assert.False(ColumnTypeHelper.IsNumericValue(true));
        Assert.False(ColumnTypeHelper.IsNumericValue(null));
        Assert.False(ColumnTypeHelper.IsNumericValue(DBNull.Value));
    }

    [Fact]
    public void GetSortedRowIndices_NumericSortHandlesMixedTypesAndNullsLast()
    {
        var result = new QueryResult
        {
            Columns = [new QueryColumn { Name = "val", DataTypeName = "REAL", Ordinal = 0 }],
            Rows =
            [
                [10L],
                [null],
                [2.5],
                [-3L],
                [DBNull.Value],
                [2L]
            ]
        };

        var asc = ResultRowSorter.GetSortedRowIndices(result, 0, descending: false);
        // -3, 2, 2.5, 10, null(1), null(4)
        Assert.Equal([3, 5, 2, 0, 1, 4], asc);

        var desc = ResultRowSorter.GetSortedRowIndices(result, 0, descending: true);
        // 10, 2.5, 2, -3, null(1), null(4) -- NULLS LAST preserved!
        Assert.Equal([0, 2, 5, 3, 1, 4], desc);
    }

    [Fact]
    public void GetSortedRowIndices_NumericStringsSortedNumericallyOnlyInNumericColumns()
    {
        var numericColResult = new QueryResult
        {
            Columns = [new QueryColumn { Name = "num", DataTypeName = "INT", Ordinal = 0 }],
            Rows = [["10"], ["2"], ["1"]]
        };

        Assert.Equal([2, 1, 0], ResultRowSorter.GetSortedRowIndices(numericColResult, 0, descending: false));

        var textColResult = new QueryResult
        {
            Columns = [new QueryColumn { Name = "txt", DataTypeName = "TEXT", Ordinal = 0 }],
            Rows = [["10"], ["2"], ["1"]]
        };

        // Lexicographical: "1", "10", "2"
        Assert.Equal([2, 0, 1], ResultRowSorter.GetSortedRowIndices(textColResult, 0, descending: false));
    }

    [Fact]
    public void GetSortedRowIndices_SupportsDatesBooleansBytesStabilityAndValueAccessor()
    {
        var d1 = new DateTime(2025, 1, 1);
        var d2 = new DateTime(2026, 1, 1);

        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "dt", DataTypeName = "DATETIME", Ordinal = 0 },
                new QueryColumn { Name = "flag", DataTypeName = "BOOL", Ordinal = 1 },
                new QueryColumn { Name = "bin", DataTypeName = "BLOB", Ordinal = 2 },
                new QueryColumn { Name = "name", DataTypeName = "TEXT", Ordinal = 3 }
            ],
            Rows =
            [
                [d2, true, new byte[] { 2, 1 }, "beta"],
                [d1, false, new byte[] { 1, 9 }, "Alpha"],
                [d1, true, new byte[] { 1, 2 }, "alpha"]
            ]
        };

        // Date ascending preserves stability on tie (row 1 before row 2)
        Assert.Equal([1, 2, 0], ResultRowSorter.GetSortedRowIndices(result, 0, descending: false));
        // Bool ascending: false (1), true (0), true (2)
        Assert.Equal([1, 0, 2], ResultRowSorter.GetSortedRowIndices(result, 1, descending: false));
        // Byte[] ascending: {1,2} (2), {1,9} (1), {2,1} (0)
        Assert.Equal([2, 1, 0], ResultRowSorter.GetSortedRowIndices(result, 2, descending: false));
        // Case-insensitive string tie-broken by Ordinal ("Alpha" < "alpha" in Ordinal: 'A'=65, 'a'=97)
        Assert.Equal([1, 2, 0], ResultRowSorter.GetSortedRowIndices(result, 3, descending: false));

        // Value accessor overrides row 0 name to "aardvark"
        var overridden = ResultRowSorter.GetSortedRowIndices(
            result,
            3,
            descending: false,
            rowIdx => rowIdx == 0 ? "aardvark" : result.Rows[rowIdx][3]);
        Assert.Equal([0, 1, 2], overridden);
    }

    [Fact]
    public async Task SqliteExecuteQuery_PopulatesColumnDataTypesForTableAndComputedExpressions()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        var res = await session.ExecuteQueryAsync(
            """
            SELECT
                category_id,
                COUNT(*) AS qtd,
                AVG(unit_price) AS avg_price,
                'sample' AS label
            FROM products
            GROUP BY category_id
            ORDER BY category_id;
            """);

        Assert.True(res.IsSuccess);
        Assert.Equal(4, res.Columns.Count);
        Assert.Equal("INT", ColumnTypeHelper.FormatCompactTypeName(res.Columns[0].DataTypeName));
        Assert.Equal("INT", ColumnTypeHelper.FormatCompactTypeName(res.Columns[1].DataTypeName));
        Assert.Equal("REAL", ColumnTypeHelper.FormatCompactTypeName(res.Columns[2].DataTypeName));
        Assert.Equal("TEXT", ColumnTypeHelper.FormatCompactTypeName(res.Columns[3].DataTypeName));

        Assert.True(ColumnTypeHelper.IsNumericTypeName(res.Columns[0].DataTypeName));
        Assert.True(ColumnTypeHelper.IsNumericTypeName(res.Columns[1].DataTypeName));
        Assert.True(ColumnTypeHelper.IsNumericTypeName(res.Columns[2].DataTypeName));
        Assert.False(ColumnTypeHelper.IsNumericTypeName(res.Columns[3].DataTypeName));

        var emptyRes = await session.ExecuteQueryAsync("SELECT id, name, unit_price FROM products WHERE 1 = 0;");
        Assert.True(emptyRes.IsSuccess);
        Assert.Empty(emptyRes.Rows);
        Assert.Equal("INT", ColumnTypeHelper.FormatCompactTypeName(emptyRes.Columns[0].DataTypeName));
        Assert.Equal("TEXT", ColumnTypeHelper.FormatCompactTypeName(emptyRes.Columns[1].DataTypeName));
        Assert.Equal("REAL", ColumnTypeHelper.FormatCompactTypeName(emptyRes.Columns[2].DataTypeName));
    }
}
