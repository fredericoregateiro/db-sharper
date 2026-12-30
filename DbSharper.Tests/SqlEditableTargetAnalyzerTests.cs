using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlEditableTargetAnalyzerTests
{
    [Fact]
    public void Analyze_SimpleWildcardSelect_IsCandidate()
    {
        var analysis = SqlEditableTargetAnalyzer.Analyze("SELECT * FROM customers LIMIT 50;");
        Assert.True(analysis.IsCandidate);
        Assert.Null(analysis.Schema);
        Assert.Equal("customers", analysis.Table);
        Assert.True(analysis.HasWildcard);
        Assert.Single(analysis.Projections);
        Assert.True(analysis.Projections[0].IsWildcard);
    }

    [Fact]
    public void Analyze_QualifiedTableAndLeadingComments_ParsesSchemaTableAndAliases()
    {
        var sql = """
            -- Get products with aliases and computed expression
            /* block comment */
            SELECT
                p.id,
                p.name AS product_name,
                p.unit_price * 2 AS doubled_price
            FROM "shop"."products" p
            WHERE p.is_active = 1;
            """;

        var analysis = SqlEditableTargetAnalyzer.Analyze(sql);
        Assert.True(analysis.IsCandidate);
        Assert.Equal("shop", analysis.Schema);
        Assert.Equal("products", analysis.Table);
        Assert.Equal("p", analysis.TableAlias);
        Assert.False(analysis.HasWildcard);
        Assert.Equal(3, analysis.Projections.Count);

        Assert.Equal("id", analysis.Projections[0].BaseColumnName);
        Assert.False(analysis.Projections[0].IsReadOnly);

        Assert.Equal("name", analysis.Projections[1].BaseColumnName);
        Assert.Equal("product_name", analysis.Projections[1].OutputAlias);
        Assert.False(analysis.Projections[1].IsReadOnly);

        Assert.Null(analysis.Projections[2].BaseColumnName);
        Assert.Equal("doubled_price", analysis.Projections[2].OutputAlias);
        Assert.True(analysis.Projections[2].IsReadOnly);
    }

    [Fact]
    public void Analyze_BacktickQuotedIdentifiers_ParsesSchemaAndTable()
    {
        var analysis = SqlEditableTargetAnalyzer.Analyze("SELECT `id`, `status` FROM `app`.`orders`;");
        Assert.True(analysis.IsCandidate);
        Assert.Equal("app", analysis.Schema);
        Assert.Equal("orders", analysis.Table);
        Assert.Equal(2, analysis.Projections.Count);
        Assert.Equal("id", analysis.Projections[0].BaseColumnName);
        Assert.Equal("status", analysis.Projections[1].BaseColumnName);
    }

    [Theory]
    [InlineData("SELECT DISTINCT country FROM customers", "DISTINCT")]
    [InlineData("SELECT o.id, c.full_name FROM orders o JOIN customers c ON c.id = o.customer_id", "JOIN")]
    [InlineData("SELECT * FROM orders, customers", "Multi-table")]
    [InlineData("SELECT status, COUNT(*) FROM orders GROUP BY status", "Aggregated")]
    [InlineData("SELECT COUNT(*) FROM orders", "Aggregated")]
    [InlineData("SELECT status FROM orders HAVING COUNT(*) > 1", "Aggregated")]
    [InlineData("SELECT id FROM orders UNION SELECT id FROM customers", "Set-operation")]
    [InlineData("SELECT * FROM (SELECT id FROM orders) sub", "Subquery")]
    [InlineData("SELECT * FROM categories; SELECT 1;", "Multi-statement")]
    [InlineData("UPDATE orders SET status = 'paid' WHERE id = 1", "Only SELECT")]
    public void Analyze_NonEditableQueries_AreRejectedWithReason(string sql, string expectedReasonFragment)
    {
        var analysis = SqlEditableTargetAnalyzer.Analyze(sql);
        Assert.False(analysis.IsCandidate);
        Assert.NotNull(analysis.ReadOnlyReason);
        Assert.Contains(expectedReasonFragment, analysis.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CellValueConverter_ConvertsTypedValuesAndPreservesStrings()
    {
        var intCol = new QueryColumn { Name = "qty", DataTypeName = "INTEGER" };
        Assert.Equal(42L, CellValueConverter.ConvertForColumn("42", intCol, 1L));
        Assert.Equal("not_a_number", CellValueConverter.ConvertForColumn("not_a_number", intCol, 1L));

        var decCol = new QueryColumn { Name = "price", DataTypeName = "DECIMAL(10,2)" };
        Assert.Equal(19.95m, CellValueConverter.ConvertForColumn("19.95", decCol, 10m));

        var dblCol = new QueryColumn { Name = "total", DataTypeName = "REAL" };
        Assert.Equal(12.5d, CellValueConverter.ConvertForColumn("12.5", dblCol, 1.0d));

        var boolCol = new QueryColumn { Name = "active", DataTypeName = "BOOLEAN" };
        Assert.Equal(true, CellValueConverter.ConvertForColumn("true", boolCol, false));
        Assert.Equal(false, CellValueConverter.ConvertForColumn("0", boolCol, true));

        var textCol = new QueryColumn { Name = "notes", DataTypeName = "TEXT" };
        Assert.Equal("  keep spaces  ", CellValueConverter.ConvertForColumn("  keep spaces  ", textCol, "old"));
        Assert.Null(CellValueConverter.ConvertForColumn(null, textCol, "old"));
    }
}
