using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqliteProviderTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dbsharper_test_{Guid.NewGuid():N}.sqlite");

    public void Dispose()
    {
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Fact]
    public async Task DemoDatabase_SchemaIntrospection_LoadsTablesViewsColumnsIndexesAndFks()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile
        {
            Name = "Demo",
            Engine = DatabaseEngine.Sqlite,
            FilePath = _dbPath
        };

        var provider = DatabaseProviderFactory.Create(DatabaseEngine.Sqlite);
        await provider.TestConnectionAsync(profile, null);

        await using var session = await provider.OpenSessionAsync(profile, null);
        Assert.Equal(DatabaseEngine.Sqlite, session.EffectiveEngine);
        Assert.False(session.SupportsDatabaseSwitching);
        Assert.Equal(Path.GetFileName(_dbPath), session.CurrentDatabase);
        var dbs = await session.ListDatabasesAsync();
        Assert.Equal([Path.GetFileName(_dbPath)], dbs);

        var schema = await session.LoadSchemaAsync();

        var main = Assert.Single(schema.Schemas);
        Assert.Equal("main", main.Name);

        var orders = main.Tables.Single(t => t.Name == "orders");
        Assert.False(orders.IsView);
        Assert.Contains(orders.Columns, c => c.Name == "id" && c.IsPrimaryKey);
        Assert.Contains(orders.ForeignKeys, fk => fk.Column == "customer_id" && fk.ReferencedTable == "customers");
        Assert.Contains(orders.Indexes, idx => idx.Name == "idx_orders_customer");

        var view = main.Tables.Single(t => t.Name == "v_order_summary");
        Assert.True(view.IsView);
    }

    [Fact]
    public async Task BrowseTable_PaginationSortingAndFiltering_WorksCorrectly()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        var page1 = await session.BrowseTableAsync("main", "orders", limit: 10, offset: 0, sortColumn: "total_amount", sortDescending: true, whereFilter: "status = 'paid'");
        Assert.True(page1.IsSuccess);
        Assert.True(page1.IsEditable);
        Assert.True(page1.Rows.Count <= 10);
        Assert.True(page1.TotalRowCount > 0);

        if (page1.Rows.Count >= 2)
        {
            int amtIdx = page1.Columns.FindIndex(c => c.Name == "total_amount");
            Assert.True(Convert.ToDouble(page1.Rows[0][amtIdx]) >= Convert.ToDouble(page1.Rows[1][amtIdx]));
        }
    }

    [Fact]
    public async Task ExplainQueryPlan_ReturnsStructuredNodes()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        var plan = await session.ExplainAsync("SELECT * FROM orders WHERE customer_id = 5");
        Assert.True(plan.IsSuccess);
        Assert.NotEmpty(plan.Roots);
        Assert.Contains("idx_orders_customer", plan.RawPlanText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteNonQueryBatch_RollsBackOnFailure()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        await Assert.ThrowsAnyAsync<Exception>(() => session.ExecuteNonQueryBatchAsync([
            "INSERT INTO categories (name, description) VALUES ('TempCat', 'Temp');",
            "INSERT INTO nonexistent_table (x) VALUES (1);"
        ]));

        var check = await session.ExecuteQueryAsync("SELECT COUNT(*) FROM categories WHERE name = 'TempCat'");
        Assert.Equal(0L, Convert.ToInt64(check.Rows[0][0]));
    }

    [Fact]
    public async Task ExecuteQuery_SingleTableSelect_ResolvesEditabilityAndReadOnlyRules()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        // 1. Simple wildcard SELECT is editable
        var full = await session.ExecuteQueryAsync("SELECT * FROM categories ORDER BY id");
        Assert.True(full.IsSuccess);
        Assert.True(full.IsEditable);
        Assert.Equal("categories", full.SourceTable);
        Assert.Equal([0], full.PrimaryKeyColumnIndices);
        Assert.Null(full.ReadOnlyReason);

        // 2. Aliased column + computed expression
        var aliased = await session.ExecuteQueryAsync(
            "SELECT id, name AS cat_name, length(name) AS name_len FROM categories ORDER BY id");
        Assert.True(aliased.IsEditable);
        Assert.Equal("name", aliased.Columns[1].BaseColumnName);
        Assert.False(aliased.Columns[1].IsReadOnly);
        Assert.Null(aliased.Columns[2].BaseColumnName);
        Assert.True(aliased.Columns[2].IsReadOnly);

        // 3. Missing PK column -> read-only with reason
        var noPkSelected = await session.ExecuteQueryAsync("SELECT name, description FROM categories");
        Assert.True(noPkSelected.IsSuccess);
        Assert.False(noPkSelected.IsEditable);
        Assert.Contains("id", noPkSelected.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);

        // 4. View -> read-only
        var viewRes = await session.ExecuteQueryAsync("SELECT * FROM v_order_summary LIMIT 10");
        Assert.True(viewRes.IsSuccess);
        Assert.False(viewRes.IsEditable);
        Assert.Contains("view", viewRes.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);

        // 5. JOIN -> read-only
        var joinRes = await session.ExecuteQueryAsync(
            "SELECT o.id, c.full_name FROM orders o JOIN customers c ON c.id = o.customer_id LIMIT 10");
        Assert.True(joinRes.IsSuccess);
        Assert.False(joinRes.IsEditable);
        Assert.Contains("JOIN", joinRes.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteQuery_CompositePkAndNoPkTables_EnforcesCompletePkRule()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        await session.ExecuteNonQueryBatchAsync([
            "CREATE TABLE comp_pk (a INTEGER NOT NULL, b TEXT NOT NULL, val TEXT, PRIMARY KEY (a, b));",
            "INSERT INTO comp_pk (a, b, val) VALUES (1, 'x', 'hello');",
            "CREATE TABLE no_pk (code TEXT, label TEXT);",
            "INSERT INTO no_pk (code, label) VALUES ('k1', 'v1');"
        ]);

        var partialPk = await session.ExecuteQueryAsync("SELECT a, val FROM comp_pk");
        Assert.False(partialPk.IsEditable);
        Assert.Contains("b", partialPk.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);

        var fullCompPk = await session.ExecuteQueryAsync("SELECT a, b, val FROM comp_pk");
        Assert.True(fullCompPk.IsEditable);
        Assert.Equal([0, 1], fullCompPk.PrimaryKeyColumnIndices);

        var noPk = await session.ExecuteQueryAsync("SELECT * FROM no_pk");
        Assert.False(noPk.IsEditable);
        Assert.Contains("no primary key", noPk.ReadOnlyReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MetadataCache_PrepopulatesFromSchemaAndInvalidatesOnDdl()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        // Pre-populate metadata cache from LoadSchemaAsync
        await session.LoadSchemaAsync();

        var page1 = await session.BrowseTableAsync("main", "categories", limit: 10, offset: 0);
        Assert.True(page1.IsSuccess);
        Assert.True(page1.IsEditable);

        var page2 = await session.BrowseTableAsync("main", "categories", limit: 10, offset: 0);
        Assert.True(page2.IsSuccess);
        Assert.True(page2.IsEditable);

        // Create a new table via ExecuteQueryAsync (destructive DDL should invalidate cache)
        var createRes = await session.ExecuteQueryAsync("CREATE TABLE cache_test (id INTEGER PRIMARY KEY, label TEXT);");
        Assert.True(createRes.IsSuccess);

        await session.ExecuteQueryAsync("INSERT INTO cache_test (id, label) VALUES (1, 'a');");

        var initialSelect = await session.ExecuteQueryAsync("SELECT id, label FROM cache_test;");
        Assert.True(initialSelect.IsSuccess);
        Assert.True(initialSelect.IsEditable);

        // Alter table to add a column and verify cache invalidates cleanly
        var alterRes = await session.ExecuteQueryAsync("ALTER TABLE cache_test ADD COLUMN extra TEXT;");
        Assert.True(alterRes.IsSuccess);

        var afterAlter = await session.ExecuteQueryAsync("SELECT id, label, extra FROM cache_test;");
        Assert.True(afterAlter.IsSuccess);
        Assert.True(afterAlter.IsEditable);
        Assert.False(afterAlter.Columns[2].IsReadOnly);
    }

    [Fact]
    public async Task LoadSchemaAndGetObjectDdl_LoadsTriggersAndReturnsIdempotentCreateTableIfNotExists()
    {
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        await session.ExecuteNonQueryBatchAsync([
            """
            CREATE TABLE customers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                email TEXT NOT NULL UNIQUE
            );
            """,
            """
            CREATE TABLE orders (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                customer_id INTEGER NOT NULL REFERENCES customers(id),
                total_amount REAL NOT NULL CHECK (total_amount >= 0)
            );
            """,
            "CREATE INDEX idx_orders_customer ON orders(customer_id);",
            "CREATE VIEW v_orders AS SELECT id, customer_id, total_amount FROM orders;",
            """
            CREATE TRIGGER trg_orders_after_insert AFTER INSERT ON orders
            BEGIN
                SELECT 1;
            END;
            """
        ]);

        var schema = await session.LoadSchemaAsync();
        var main = Assert.Single(schema.Schemas);

        var trig = Assert.Single(main.Triggers);
        Assert.Equal("trg_orders_after_insert", trig.Name);
        Assert.Equal("orders", trig.TableName);
        Assert.Equal("AFTER", trig.Timing);
        Assert.Equal("INSERT", trig.Event);

        var tableDdl = await session.GetObjectDdlAsync(new SchemaObjectRef(SchemaObjectKind.Table, "main", "orders"));
        Assert.StartsWith("CREATE TABLE IF NOT EXISTS orders", tableDdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("REFERENCES customers(id)", tableDdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CHECK (total_amount >= 0)", tableDdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE INDEX IF NOT EXISTS idx_orders_customer ON orders(customer_id);", tableDdl, StringComparison.OrdinalIgnoreCase);

        // Execute the generated DDL back against the same DB to verify it is valid and idempotent
        var statements = SqlStatementSplitter.Split(tableDdl).Select(s => s.Text).ToList();
        Assert.Equal(2, statements.Count);
        await session.ExecuteNonQueryBatchAsync(statements);

        var viewDdl = await session.GetObjectDdlAsync(new SchemaObjectRef(SchemaObjectKind.View, "main", "v_orders"));
        Assert.Contains("CREATE VIEW v_orders", viewDdl, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(";", viewDdl);

        var triggerDdl = await session.GetObjectDdlAsync(new SchemaObjectRef(SchemaObjectKind.Trigger, "main", "trg_orders_after_insert"));
        Assert.Contains("CREATE TRIGGER trg_orders_after_insert", triggerDdl, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(";", triggerDdl);
    }

    [Fact]
    public async Task ExecuteQuery_MultiStatementScript_ReturnsAllResultSetsExecutesTrailingStatementsAndCountsAffectedRows()
    {
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        const string script = """
            CREATE TEMP TABLE batch_demo (id INTEGER PRIMARY KEY, label TEXT);
            INSERT INTO batch_demo VALUES (1, 'a'), (2, 'b');
            INSERT INTO batch_demo VALUES (3, 'c');
            SELECT COUNT(*) AS cnt FROM batch_demo;
            SELECT id, label FROM batch_demo ORDER BY id;
            DROP TABLE batch_demo;
            """;

        var res = await session.ExecuteQueryAsync(script);

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(2, res.ResultSets.Count);
        Assert.False(res.IsEditable);
        Assert.Equal(3, res.RowsAffected);

        var first = res.ResultSets[0];
        Assert.False(first.IsEditable);
        Assert.Equal("cnt", first.Columns[0].Name);
        Assert.Equal(3L, Convert.ToInt64(Assert.Single(first.Rows)[0]));

        var second = res.ResultSets[1];
        Assert.False(second.IsEditable);
        Assert.Equal(3, second.Rows.Count);
        Assert.Equal("a", second.Rows[0][1]);
        Assert.Equal("c", second.Rows[2][1]);

        // Trailing DROP TABLE must have executed after both SELECT statements.
        var tempCheck = await session.ExecuteQueryAsync(
            "SELECT COUNT(*) FROM sqlite_temp_master WHERE type = 'table' AND name = 'batch_demo';");
        Assert.True(tempCheck.IsSuccess);
        Assert.Equal(0L, Convert.ToInt64(tempCheck.Rows[0][0]));
    }

    [Fact]
    public async Task ExecuteQuery_MultiStatementScriptErrorAfterSelect_PreservesPartialResults()
    {
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        var res = await session.ExecuteQueryAsync("SELECT 1 AS a; SELECT * FROM missing_table_xyz;");

        Assert.False(res.IsSuccess);
        Assert.Contains("missing_table_xyz", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        var partial = Assert.Single(res.ResultSets);
        Assert.False(partial.IsEditable);
        Assert.Equal(1L, Convert.ToInt64(Assert.Single(partial.Rows)[0]));
    }

    [Fact]
    public async Task ExecuteQuery_MultiStatementScriptWithDdlAfterSelect_InvalidatesMetadataCache()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

        await session.LoadSchemaAsync();

        var scriptRes = await session.ExecuteQueryAsync("""
            SELECT COUNT(*) FROM categories;
            CREATE TABLE multi_cache_test (id INTEGER PRIMARY KEY, label TEXT);
            ALTER TABLE multi_cache_test ADD COLUMN extra TEXT;
            """);
        Assert.True(scriptRes.IsSuccess, scriptRes.ErrorMessage);

        var check = await session.ExecuteQueryAsync("SELECT id, label, extra FROM multi_cache_test;");
        Assert.True(check.IsSuccess, check.ErrorMessage);
        Assert.True(check.IsEditable);
        Assert.False(check.Columns[2].IsReadOnly);
    }
}
