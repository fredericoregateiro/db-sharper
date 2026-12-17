using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlEditGeneratorTests
{
    [Fact]
    public void GenerateStatements_FormatsDialectsForUpdateInsertDelete()
    {
        var result = new QueryResult
        {
            SourceSchema = "shop",
            SourceTable = "users",
            PrimaryKeyColumnIndices = [0],
            Columns =
            [
                new QueryColumn { Name = "id", Ordinal = 0, IsPrimaryKey = true },
                new QueryColumn { Name = "name", Ordinal = 1 },
                new QueryColumn { Name = "bio", Ordinal = 2 }
            ],
            Rows =
            [
                [1L, "Alice", "old"],
                [2L, "Bob", "to delete"]
            ]
        };

        var edits = new List<PendingCellEdit>
        {
            new() { RowIndex = 0, ColumnIndex = 1, OriginalValue = "Alice", NewValue = "O'Connor", IsNull = false },
            new() { RowIndex = 0, ColumnIndex = 2, OriginalValue = "old", NewValue = null, IsNull = true }
        };
        var inserts = new List<PendingRowInsert>
        {
            new() { TempRowIndex = -1, Values = [null, "Charlie", "hi"] }
        };
        var deletes = new List<int> { 1 };

        var pg = SqlEditGenerator.GenerateStatements(DatabaseEngine.PostgreSql, result, edits, inserts, deletes);
        Assert.Equal(3, pg.Statements.Count);
        Assert.Equal("""UPDATE "shop"."users" SET "name" = 'O''Connor', "bio" = NULL WHERE "id" = 1;""", pg.Statements[0]);
        Assert.Equal("""INSERT INTO "shop"."users" ("name", "bio") VALUES ('Charlie', 'hi');""", pg.Statements[1]);
        Assert.Equal("""DELETE FROM "shop"."users" WHERE "id" = 2;""", pg.Statements[2]);

        var mysql = SqlEditGenerator.GenerateStatements(DatabaseEngine.MySql, result, edits, inserts, deletes);
        Assert.Equal("UPDATE `shop`.`users` SET `name` = 'O''Connor', `bio` = NULL WHERE `id` = 1;", mysql.Statements[0]);

        var maria = SqlEditGenerator.GenerateStatements(DatabaseEngine.MariaDb, result, edits, inserts, deletes);
        Assert.Equal("UPDATE `shop`.`users` SET `name` = 'O''Connor', `bio` = NULL WHERE `id` = 1;", maria.Statements[0]);
        Assert.Equal("INSERT INTO `shop`.`users` (`name`, `bio`) VALUES ('Charlie', 'hi');", maria.Statements[1]);
        Assert.Equal("DELETE FROM `shop`.`users` WHERE `id` = 2;", maria.Statements[2]);
    }

    [Fact]
    public async Task ApplyGeneratedEdits_EndToEndAgainstSqlite()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbsharper_edit_{Guid.NewGuid():N}.sqlite");
        try
        {
            DemoDatabaseCreator.CreateSampleDatabase(dbPath);
            var profile = new ConnectionProfile { Engine = DatabaseEngine.Sqlite, FilePath = dbPath };
            await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);

            var browse = await session.BrowseTableAsync("main", "categories", 20, 0);
            var summary = SqlEditGenerator.GenerateStatements(
                DatabaseEngine.Sqlite,
                browse,
                [new PendingCellEdit { RowIndex = 0, ColumnIndex = 2, NewValue = "Updated desc", IsNull = false }],
                [new PendingRowInsert { TempRowIndex = -1, Values = [null, "NewCategory", "Fresh"] }],
                []);

            var affected = await session.ExecuteNonQueryBatchAsync(summary.Statements);
            Assert.Equal(2, affected);

            var verify = await session.ExecuteQueryAsync("SELECT description FROM categories WHERE id = 1");
            Assert.Equal("Updated desc", verify.Rows[0][0]);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void GenerateStatements_UsesBaseColumnNameSkipsReadOnlyAndFormatsTypedValues()
    {
        var result = new QueryResult
        {
            SourceSchema = "public",
            SourceTable = "products",
            PrimaryKeyColumnIndices = [0],
            Columns =
            [
                new QueryColumn { Name = "prod_id", BaseColumnName = "id", Ordinal = 0, IsPrimaryKey = true, DataTypeName = "integer" },
                new QueryColumn { Name = "qty", BaseColumnName = "stock_qty", Ordinal = 1, DataTypeName = "integer" },
                new QueryColumn { Name = "active", BaseColumnName = "is_active", Ordinal = 2, DataTypeName = "boolean" },
                new QueryColumn { Name = "doubled", BaseColumnName = null, Ordinal = 3, IsReadOnly = true, DataTypeName = "numeric" }
            ],
            Rows =
            [
                [10L, 5L, true, 20m]
            ]
        };

        var edits = new List<PendingCellEdit>
        {
            new()
            {
                RowIndex = 0,
                ColumnIndex = 1,
                OriginalValue = 5L,
                NewValue = CellValueConverter.ConvertForColumn("12", result.Columns[1], 5L),
                IsNull = false
            },
            new()
            {
                RowIndex = 0,
                ColumnIndex = 2,
                OriginalValue = true,
                NewValue = CellValueConverter.ConvertForColumn("false", result.Columns[2], true),
                IsNull = false
            },
            new()
            {
                RowIndex = 0,
                ColumnIndex = 3,
                OriginalValue = 20m,
                NewValue = 99m,
                IsNull = false
            }
        };

        var inserts = new List<PendingRowInsert>
        {
            new() { TempRowIndex = -1, Values = [null, 8L, true, 16m] }
        };

        var summary = SqlEditGenerator.GenerateStatements(DatabaseEngine.PostgreSql, result, edits, inserts, []);
        Assert.Equal(2, summary.UpdatedCellCount);
        Assert.Equal(1, summary.InsertedRowCount);
        Assert.Equal(2, summary.Statements.Count);
        Assert.Equal("""UPDATE "public"."products" SET "stock_qty" = 12, "is_active" = FALSE WHERE "id" = 10;""", summary.Statements[0]);
        Assert.Equal("""INSERT INTO "public"."products" ("stock_qty", "is_active") VALUES (8, TRUE);""", summary.Statements[1]);
    }
}
