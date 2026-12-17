using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlAutocompleteEngineTests
{
    private static DatabaseSchema CreateSchema() => new()
    {
        DatabaseName = "demo",
        Schemas =
        [
            new SchemaGroup
            {
                Name = "public",
                Tables =
                [
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "customers",
                        Columns =
                        [
                            new ColumnInfo { Name = "id", DataType = "INTEGER", IsPrimaryKey = true },
                            new ColumnInfo { Name = "email", DataType = "TEXT" }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "orders",
                        Columns =
                        [
                            new ColumnInfo { Name = "id", DataType = "INTEGER", IsPrimaryKey = true },
                            new ColumnInfo { Name = "customer_id", DataType = "INTEGER" },
                            new ColumnInfo { Name = "total_amount", DataType = "REAL" }
                        ],
                        ForeignKeys =
                        [
                            new ForeignKeyInfo
                            {
                                Name = "fk_orders_customer",
                                Column = "customer_id",
                                ReferencedSchema = "public",
                                ReferencedTable = "customers",
                                ReferencedColumn = "id"
                            }
                        ]
                    }
                ]
            }
        ]
    };

    [Fact]
    public void GetSuggestions_CompletesColumnsAfterTableAliasDot()
    {
        const string sql = "SELECT o. FROM orders o";
        int caret = sql.IndexOf("o.", StringComparison.Ordinal) + 2;

        var items = SqlAutocompleteEngine.GetSuggestions(sql, caret, CreateSchema());
        Assert.Contains(items, s => s.InsertText == "total_amount" && s.Kind == CompletionItemKind.Column);
        Assert.Contains(items, s => s.InsertText == "customer_id");
    }

    [Fact]
    public void GetSuggestions_SuggestsForeignKeyJoinOnClause()
    {
        const string sql = "SELECT * FROM customers c JOIN orders o ";
        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Contains(items, s =>
            s.Kind == CompletionItemKind.JoinCondition
            && s.InsertText == "ON o.customer_id = c.id");
    }
}
