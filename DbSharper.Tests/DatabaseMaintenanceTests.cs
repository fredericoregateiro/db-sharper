using DbSharper.Core.Maintenance;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using Xunit;

namespace DbSharper.Tests;

public sealed class DatabaseMaintenanceTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dbsharper_maint_{Guid.NewGuid():N}.sqlite");

    public void Dispose()
    {
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Theory]
    [InlineData(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database, new[] { "Integrity Check", "Quick Check", "Foreign Key Check", "Vacuum", "Analyze", "Reindex" })]
    [InlineData(DatabaseEngine.Sqlite, MaintenanceTargetScope.Table, new[] { "Foreign Key Check", "Analyze Table", "Reindex Table" })]
    [InlineData(DatabaseEngine.PostgreSql, MaintenanceTargetScope.Database, new[] { "Health & Bloat Check", "Vacuum", "Vacuum Analyze", "Analyze", "Vacuum Full", "Reindex Database" })]
    [InlineData(DatabaseEngine.PostgreSql, MaintenanceTargetScope.Table, new[] { "Table Health & Bloat", "Vacuum", "Vacuum Analyze", "Analyze", "Vacuum Full", "Reindex Table" })]
    [InlineData(DatabaseEngine.MySql, MaintenanceTargetScope.Database, new[] { "Check All Tables", "Analyze All Tables", "Optimize All Tables" })]
    [InlineData(DatabaseEngine.MySql, MaintenanceTargetScope.Table, new[] { "Check Table", "Analyze Table", "Optimize Table", "Repair Table" })]
    [InlineData(DatabaseEngine.MariaDb, MaintenanceTargetScope.Database, new[] { "Check All Tables", "Analyze All Tables", "Optimize All Tables" })]
    [InlineData(DatabaseEngine.MariaDb, MaintenanceTargetScope.Table, new[] { "Check Table", "Analyze Table", "Optimize Table", "Repair Table" })]
    public void GetOperations_ReturnsExpectedDescriptorsForEngineAndScope(
        DatabaseEngine engine,
        MaintenanceTargetScope scope,
        string[] expectedNames)
    {
        var ops = DatabaseMaintenanceCatalog.GetOperations(engine, scope);
        Assert.Equal(expectedNames, ops.Select(o => o.DisplayName).ToArray());
        Assert.All(ops, op =>
        {
            Assert.Equal(engine, op.Engine);
            Assert.Equal(scope, op.Scope);
        });
    }

    [Fact]
    public void BuildPreviewSql_QuotesSpecialIdentifiersSafely()
    {
        var sqliteTableOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteForeignKeyCheck);
        var sqliteReq = new DatabaseMaintenanceRequest
        {
            Profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = "test.sqlite" },
            SchemaName = "main",
            TableName = "my \"quoted\" table",
            Operation = sqliteTableOp
        };
        Assert.Equal("PRAGMA foreign_key_check(\"my \"\"quoted\"\" table\");", DatabaseMaintenanceCatalog.BuildPreviewSql(sqliteReq));

        var pgReindexDbOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.PostgreSql, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.PostgresReindex);
        var pgDbReq = new DatabaseMaintenanceRequest
        {
            Profile = new ConnectionProfile { Engine = DatabaseEngine.PostgreSql, Database = "app\"db" },
            DatabaseName = "app\"db",
            Operation = pgReindexDbOp
        };
        Assert.Equal("REINDEX DATABASE \"app\"\"db\";", DatabaseMaintenanceCatalog.BuildPreviewSql(pgDbReq));

        var pgVacTblOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.PostgreSql, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.PostgresVacuumAnalyze);
        var pgTblReq = new DatabaseMaintenanceRequest
        {
            Profile = new ConnectionProfile { Engine = DatabaseEngine.PostgreSql, Database = "app" },
            SchemaName = "sales data",
            TableName = "order items",
            Operation = pgVacTblOp
        };
        Assert.Equal("VACUUM ANALYZE \"sales data\".\"order items\";", DatabaseMaintenanceCatalog.BuildPreviewSql(pgTblReq));

        var mysqlOptTblOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.MariaDb, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.MySqlOptimizeTables);
        var mysqlReq = new DatabaseMaintenanceRequest
        {
            Profile = new ConnectionProfile { Engine = DatabaseEngine.MariaDb, Database = "shop`db" },
            DatabaseName = "shop`db",
            SchemaName = "shop`db",
            TableName = "line`items",
            Operation = mysqlOptTblOp
        };
        Assert.Equal("OPTIMIZE TABLE `shop``db`.`line``items`;", DatabaseMaintenanceCatalog.BuildPreviewSql(mysqlReq));
    }

    [Fact]
    public void FormattingHelpers_FormatBytesSizeDeltaAndTableCleanly()
    {
        Assert.Equal("512 B", DatabaseMaintenanceCatalog.FormatBytes(512));
        Assert.Equal("2 KB", DatabaseMaintenanceCatalog.FormatBytes(2048));
        Assert.Contains("reclaimed 512 KB", DatabaseMaintenanceCatalog.FormatSizeDelta(1024 * 1024, 512 * 1024));
        Assert.Contains("unchanged", DatabaseMaintenanceCatalog.FormatSizeDelta(4096, 4096));

        var formatted = DatabaseMaintenanceCatalog.FormatResultTable(
            ["table", "status"],
            [["orders", "OK"], ["line_items", "OK"]]);
        Assert.Contains("table      | status", formatted);
        Assert.Contains("-----------+-------", formatted);
        Assert.Contains("line_items | OK", formatted);
    }

    [Fact]
    public async Task Sqlite_IntegrityCheckAndQuickCheck_PassWithConcurrentOpenSession()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile
        {
            Name = "Demo",
            Engine = DatabaseEngine.Sqlite,
            FilePath = _dbPath
        };

        // Keep an active session open while running maintenance (matches connected UI state)
        await using var activeSession = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);
        var service = new DatabaseMaintenanceService();

        var integrityOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteIntegrityCheck);
        var integrityRes = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            Operation = integrityOp
        });

        Assert.Equal(MaintenanceOutcome.Healthy, integrityRes.Outcome);
        Assert.Single(integrityRes.Rows);
        Assert.Equal("ok", integrityRes.Rows[0][0], ignoreCase: true);

        var quickOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteQuickCheck);
        var quickRes = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            Operation = quickOp
        });

        Assert.Equal(MaintenanceOutcome.Healthy, quickRes.Outcome);
        Assert.Single(quickRes.Rows);
        Assert.Equal("ok", quickRes.Rows[0][0], ignoreCase: true);
    }

    [Fact]
    public async Task Sqlite_ForeignKeyCheck_DetectsViolationsAtDatabaseAndTableScope()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        var service = new DatabaseMaintenanceService();

        var dbFkOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteForeignKeyCheck);
        var cleanRes = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            Operation = dbFkOp
        });
        Assert.Equal(MaintenanceOutcome.Healthy, cleanRes.Outcome);
        Assert.Empty(cleanRes.Rows);

        // Insert a broken FK row while foreign_keys enforcement is disabled
        await using (var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null))
        {
            var fkOffRes = await session.ExecuteQueryAsync("PRAGMA foreign_keys = OFF;");
            Assert.True(fkOffRes.IsSuccess, fkOffRes.ErrorMessage);
            var insertRes = await session.ExecuteQueryAsync(
                "INSERT INTO orders (customer_id, status, total_amount, ordered_at) VALUES (999999, 'pending', 10.0, '2026-01-01');");
            Assert.True(insertRes.IsSuccess, insertRes.ErrorMessage);
        }

        var brokenDbRes = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            Operation = dbFkOp
        });
        Assert.Equal(MaintenanceOutcome.IssuesFound, brokenDbRes.Outcome);
        Assert.NotEmpty(brokenDbRes.Rows);
        Assert.Contains(brokenDbRes.Rows, r => r[0] == "orders");

        var tblFkOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteForeignKeyCheck);
        var brokenTblRes = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            SchemaName = "main",
            TableName = "orders",
            Operation = tblFkOp
        });
        Assert.Equal(MaintenanceOutcome.IssuesFound, brokenTblRes.Outcome);
        Assert.NotEmpty(brokenTblRes.Rows);
    }

    [Fact]
    public async Task Sqlite_Vacuum_ReclaimsSpaceAfterBulkDeleteWithConcurrentOpenSession()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };

        await using var activeSession = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);
        await activeSession.ExecuteQueryAsync("CREATE TABLE bloat_test (id INTEGER PRIMARY KEY, payload TEXT);");
        await activeSession.ExecuteNonQueryBatchAsync([
            .. Enumerable.Range(1, 200).Select(i => $"INSERT INTO bloat_test (id, payload) VALUES ({i}, '{new string('x', 1000)}');")
        ]);
        await activeSession.ExecuteQueryAsync("DELETE FROM bloat_test;");

        var vacuumOp = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteVacuum);
        var service = new DatabaseMaintenanceService();

        var res = await service.ExecuteAsync(new DatabaseMaintenanceRequest
        {
            Profile = profile,
            EffectiveEngine = DatabaseEngine.Sqlite,
            Operation = vacuumOp
        });

        Assert.Equal(MaintenanceOutcome.Healthy, res.Outcome);
        Assert.NotNull(res.SizeBeforeBytes);
        Assert.NotNull(res.SizeAfterBytes);
        Assert.True(res.SizeBeforeBytes > res.SizeAfterBytes,
            $"Expected Vacuum to shrink file (before={res.SizeBeforeBytes}, after={res.SizeAfterBytes}).");
    }

    [Fact]
    public async Task Sqlite_AnalyzeAndReindex_SucceedAtDatabaseAndTableScope()
    {
        DemoDatabaseCreator.CreateSampleDatabase(_dbPath);
        var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = _dbPath };
        var service = new DatabaseMaintenanceService();

        var dbAnalyze = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteAnalyze);
        var dbReindex = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteReindex);
        var tblAnalyze = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteAnalyze);
        var tblReindex = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Table)
            .Single(o => o.Kind == MaintenanceOperationKind.SqliteReindex);

        var r1 = await service.ExecuteAsync(new DatabaseMaintenanceRequest { Profile = profile, EffectiveEngine = DatabaseEngine.Sqlite, Operation = dbAnalyze });
        var r2 = await service.ExecuteAsync(new DatabaseMaintenanceRequest { Profile = profile, EffectiveEngine = DatabaseEngine.Sqlite, Operation = dbReindex });
        var r3 = await service.ExecuteAsync(new DatabaseMaintenanceRequest { Profile = profile, EffectiveEngine = DatabaseEngine.Sqlite, SchemaName = "main", TableName = "orders", Operation = tblAnalyze });
        var r4 = await service.ExecuteAsync(new DatabaseMaintenanceRequest { Profile = profile, EffectiveEngine = DatabaseEngine.Sqlite, SchemaName = "main", TableName = "orders", Operation = tblReindex });

        Assert.All([r1, r2, r3, r4], r =>
        {
            Assert.Equal(MaintenanceOutcome.Healthy, r.Outcome);
            Assert.True(r.ShouldRefreshSchema);
        });
    }
}
