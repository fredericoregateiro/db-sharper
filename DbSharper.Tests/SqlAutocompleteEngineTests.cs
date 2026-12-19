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

    [Theory]
    [InlineData("SELECT", CompletionItemKind.Keyword)]
    [InlineData("customers", CompletionItemKind.Table)]
    [InlineData("active_users", CompletionItemKind.View)]
    [InlineData("total_amount", CompletionItemKind.Column)]
    [InlineData("ON o.customer_id = c.id", CompletionItemKind.JoinCondition)]
    public void CreateCompletionInsertion_AppendsSpaceAtEndOfDocument(string insertText, CompletionItemKind kind)
    {
        var suggestion = new SqlCompletionSuggestion(insertText, insertText, string.Empty, kind);

        var insertion = SqlAutocompleteEngine.CreateCompletionInsertion(suggestion, nextChar: null);

        Assert.Equal(insertText + " ", insertion.Text);
        Assert.Equal(insertText.Length + 1, insertion.CaretOffset);
    }

    [Theory]
    [InlineData('\n')]
    [InlineData('\r')]
    [InlineData(';')]
    public void CreateCompletionInsertion_AppendsSpaceBeforeNewlineOrSemicolon(char nextChar)
    {
        var suggestion = new SqlCompletionSuggestion("SELECT", "SELECT", "SQL Keyword", CompletionItemKind.Keyword);

        var insertion = SqlAutocompleteEngine.CreateCompletionInsertion(suggestion, nextChar);

        Assert.Equal("SELECT ", insertion.Text);
        Assert.Equal(7, insertion.CaretOffset);
    }

    [Theory]
    [InlineData(' ')]
    [InlineData('\t')]
    public void CreateCompletionInsertion_ReusesExistingWhitespace(char nextChar)
    {
        var suggestion = new SqlCompletionSuggestion("total_amount", "total_amount", "REAL (orders)", CompletionItemKind.Column);

        var insertion = SqlAutocompleteEngine.CreateCompletionInsertion(suggestion, nextChar);

        Assert.Equal("total_amount", insertion.Text);
        Assert.Equal("total_amount".Length + 1, insertion.CaretOffset);
    }

    [Theory]
    [InlineData("COUNT(*)", null, "COUNT(*) ", 9)]
    [InlineData("CURRENT_TIMESTAMP", null, "CURRENT_TIMESTAMP ", 18)]
    [InlineData("COUNT(*)", ' ', "COUNT(*)", 9)]
    [InlineData("CURRENT_TIMESTAMP", ' ', "CURRENT_TIMESTAMP", 18)]
    public void CreateCompletionInsertion_HandlesCompleteFunctions(
        string insertText,
        char? nextChar,
        string expectedText,
        int expectedCaretOffset)
    {
        var suggestion = new SqlCompletionSuggestion(insertText, insertText, "SQL Function", CompletionItemKind.Function);

        var insertion = SqlAutocompleteEngine.CreateCompletionInsertion(suggestion, nextChar);

        Assert.Equal(expectedText, insertion.Text);
        Assert.Equal(expectedCaretOffset, insertion.CaretOffset);
    }

    [Theory]
    [InlineData("SUM()", null)]
    [InlineData("COALESCE()", null)]
    [InlineData("SUM()", ' ')]
    [InlineData("COALESCE()", ' ')]
    public void CreateCompletionInsertion_PlacesCaretInsideEmptyParenthesesForFunctions(string insertText, char? nextChar)
    {
        var suggestion = new SqlCompletionSuggestion(insertText, insertText, "SQL Function", CompletionItemKind.Function);

        var insertion = SqlAutocompleteEngine.CreateCompletionInsertion(suggestion, nextChar);

        Assert.Equal(insertText, insertion.Text);
        Assert.Equal(insertText.Length - 1, insertion.CaretOffset);
    }

    private static DatabaseSchema CreateDottedMySqlSchema() => new()
    {
        DatabaseName = "erp",
        Schemas =
        [
            new SchemaGroup
            {
                Name = "erp",
                Tables =
                [
                    new TableInfo
                    {
                        Schema = "erp",
                        Name = "billing.billing_numbers",
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "bigint", IsPrimaryKey = true },
                            new ColumnInfo { Name = "OrganizationId", DataType = "bigint" },
                            new ColumnInfo { Name = "BillingOrgCode", DataType = "varchar(50)" },
                            new ColumnInfo { Name = "DocumentDate", DataType = "date" }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "erp",
                        Name = "org.address_structure",
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "bigint", IsPrimaryKey = true }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "erp",
                        Name = "org.app_links",
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "bigint", IsPrimaryKey = true }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "erp",
                        Name = "org.banks",
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "bigint", IsPrimaryKey = true }
                        ]
                    }
                ]
            }
        ]
    };

    [Fact]
    public void GetSuggestions_InWhereClauseForBacktickDottedTable_ReturnsMatchingColumnsAndNoTables()
    {
        const string sql = "SELECT * FROM `billing.billing_numbers` WHERE Org";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateDottedMySqlSchema());

        var columnNames = items
            .Where(s => s.Kind == CompletionItemKind.Column)
            .Select(s => s.InsertText)
            .ToList();

        Assert.Contains("OrganizationId", columnNames);
        Assert.Contains("BillingOrgCode", columnNames);
        Assert.True(columnNames.IndexOf("OrganizationId") < columnNames.IndexOf("BillingOrgCode"));

        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
        Assert.DoesNotContain(items, s => s.InsertText.StartsWith("org.", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("SELECT * FROM \"public\".\"customers\" WHERE em")]
    [InlineData("SELECT * FROM `public`.`customers` WHERE em")]
    [InlineData("SELECT * FROM [public].[customers] WHERE em")]
    [InlineData("SELECT * FROM customers c WHERE em")]
    public void GetSuggestions_InWhereClause_ResolvesQuotedSchemaQualifiedAndAliasedTables(string sql)
    {
        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Contains(items, s => s.InsertText == "email" && s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Fact]
    public void GetSuggestions_InWhereClauseWithCommaSeparatedFrom_ReturnsColumnsAndNoTables()
    {
        const string sql = "SELECT * FROM customers c, orders o WHERE tot";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Contains(items, s => s.InsertText == "total_amount" && s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Fact]
    public void GetSuggestions_InMultiStatementScript_ScopesToCurrentStatementOnly()
    {
        const string sql =
            "SELECT * FROM `org.banks`;\n" +
            "SELECT * FROM `billing.billing_numbers` WHERE Org";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateDottedMySqlSchema());

        Assert.Contains(items, s => s.InsertText == "OrganizationId" && s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Fact]
    public void GetSuggestions_AfterSemicolonInNewStatement_DoesNotLeakPreviousStatementColumns()
    {
        const string sql = "SELECT * FROM customers;\n";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.DoesNotContain(items, s => s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Fact]
    public void GetSuggestions_InOtherColumnExpressionClauses_ReturnsColumnsAndNoTables()
    {
        var schema = CreateSchema();

        const string selectSql = "SELECT em FROM customers";
        var selectItems = SqlAutocompleteEngine.GetSuggestions(
            selectSql,
            selectSql.IndexOf("em", StringComparison.Ordinal) + 2,
            schema);
        Assert.Contains(selectItems, s => s.InsertText == "email" && s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(selectItems, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);

        string[] queries =
        [
            "SELECT * FROM customers ORDER BY em",
            "SELECT * FROM customers GROUP BY em",
            "SELECT * FROM customers HAVING id > 0 AND em",
            "UPDATE customers SET em",
            "UPDATE customers SET email = 'x' WHERE em",
            "DELETE FROM customers WHERE em",
            "INSERT INTO customers (em"
        ];

        foreach (var query in queries)
        {
            var items = SqlAutocompleteEngine.GetSuggestions(query, query.Length, schema);
            Assert.Contains(items, s => s.InsertText == "email" && s.Kind == CompletionItemKind.Column);
            Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
        }
    }

    [Fact]
    public void GetSuggestions_AfterOrderByDesc_DoesNotMisclassifyDescAsDescribeTable()
    {
        const string sql = "SELECT * FROM customers ORDER BY email DESC ";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
        Assert.Contains(items, s => s.InsertText == "LIMIT" && s.Kind == CompletionItemKind.Keyword);
    }

    [Fact]
    public void GetSuggestions_InSubqueryFromAndFunctionCall_UsesInnerContext()
    {
        var schema = CreateSchema();

        const string subqueryFrom = "SELECT * FROM customers WHERE id IN (SELECT customer_id FROM ord";
        var tableItems = SqlAutocompleteEngine.GetSuggestions(subqueryFrom, subqueryFrom.Length, schema);
        Assert.Contains(tableItems, s => s.InsertText == "orders" && s.Kind == CompletionItemKind.Table);
        Assert.DoesNotContain(tableItems, s => s.Kind == CompletionItemKind.Column);

        const string funcCall = "SELECT * FROM customers WHERE LOWER(em";
        var colItems = SqlAutocompleteEngine.GetSuggestions(funcCall, funcCall.Length, schema);
        Assert.Contains(colItems, s => s.InsertText == "email" && s.Kind == CompletionItemKind.Column);
        Assert.DoesNotContain(colItems, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Theory]
    [InlineData("SELECT * FROM ord")]
    [InlineData("SELECT * FROM customers JOIN ord")]
    [InlineData("SELECT * FROM customers, ord")]
    public void GetSuggestions_InTableReferenceContext_ReturnsTablesAndNoColumns(string sql)
    {
        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Contains(items, s => s.InsertText == "orders" && s.Kind == CompletionItemKind.Table);
        Assert.DoesNotContain(items, s => s.Kind == CompletionItemKind.Column);
    }

    [Fact]
    public void GetSuggestions_AfterTableNameInFromClause_SuggestsKeywordsAndNotTables()
    {
        const string sql = "SELECT * FROM customers WH";

        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Contains(items, s => s.InsertText == "WHERE" && s.Kind == CompletionItemKind.Keyword);
        Assert.DoesNotContain(items, s => s.Kind is CompletionItemKind.Table or CompletionItemKind.View);
    }

    [Fact]
    public void GetSuggestions_DotCompletionAndFkJoinOn_SupportQuotedIdentifiers()
    {
        const string dottedSql = "SELECT `billing.billing_numbers`. FROM `billing.billing_numbers`";
        int dottedCaret = dottedSql.IndexOf("`.", StringComparison.Ordinal) + 2;
        var dottedItems = SqlAutocompleteEngine.GetSuggestions(dottedSql, dottedCaret, CreateDottedMySqlSchema());
        Assert.Contains(dottedItems, s => s.InsertText == "OrganizationId" && s.Kind == CompletionItemKind.Column);

        const string qualifiedSql = "SELECT \"public\".\"orders\". FROM \"public\".\"orders\"";
        int qualifiedCaret = qualifiedSql.IndexOf("\". ", StringComparison.Ordinal) + 2;
        var qualifiedItems = SqlAutocompleteEngine.GetSuggestions(qualifiedSql, qualifiedCaret, CreateSchema());
        Assert.Contains(qualifiedItems, s => s.InsertText == "total_amount" && s.Kind == CompletionItemKind.Column);

        const string joinSql = "SELECT * FROM `customers` c JOIN `orders` o ";
        var joinItems = SqlAutocompleteEngine.GetSuggestions(joinSql, joinSql.Length, CreateSchema());
        Assert.Contains(joinItems, s =>
            s.Kind == CompletionItemKind.JoinCondition
            && s.InsertText == "ON o.customer_id = c.id");
    }

    [Theory]
    [InlineData("SELECT * FROM customers WHERE email = 'em")]
    [InlineData("SELECT * FROM customers -- WHERE em")]
    [InlineData("SELECT * FROM customers /* WHERE em")]
    public void GetSuggestions_InsideStringOrComment_ReturnsEmpty(string sql)
    {
        var items = SqlAutocompleteEngine.GetSuggestions(sql, sql.Length, CreateSchema());

        Assert.Empty(items);
    }
}
