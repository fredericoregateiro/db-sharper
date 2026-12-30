using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlSafetyAnalyzerTests
{
    [Theory]
    [InlineData("SELECT * FROM orders", SqlDangerLevel.SafeRead)]
    [InlineData("USE solria_web;", SqlDangerLevel.SafeRead)]
    [InlineData("CHECK TABLE orders;", SqlDangerLevel.SafeRead)]
    [InlineData("PRAGMA integrity_check;", SqlDangerLevel.SafeRead)]
    [InlineData("PRAGMA optimize;", SqlDangerLevel.Write)]
    [InlineData("VACUUM;", SqlDangerLevel.Write)]
    [InlineData("VACUUM FULL;", SqlDangerLevel.Destructive)]
    [InlineData("REINDEX DATABASE mydb;", SqlDangerLevel.Destructive)]
    [InlineData("  -- header\nWITH cte AS (SELECT 1) SELECT * FROM cte", SqlDangerLevel.SafeRead)]
    [InlineData("INSERT INTO users (name) VALUES ('a')", SqlDangerLevel.Write)]
    [InlineData("UPDATE users SET name = 'b' WHERE id = 1", SqlDangerLevel.Write)]
    [InlineData("DELETE FROM users WHERE id = 1", SqlDangerLevel.Write)]
    [InlineData("UPDATE users SET name = 'b'", SqlDangerLevel.Destructive)]
    [InlineData("DELETE FROM users", SqlDangerLevel.Destructive)]
    [InlineData("DROP TABLE users", SqlDangerLevel.Destructive)]
    [InlineData("TRUNCATE TABLE users", SqlDangerLevel.Destructive)]
    [InlineData("ALTER TABLE users ADD COLUMN age INT", SqlDangerLevel.Destructive)]
    public void Classify_DetectsExpectedDangerLevel(string sql, SqlDangerLevel expected)
    {
        Assert.Equal(expected, SqlSafetyAnalyzer.Classify(sql));
    }

    [Fact]
    public void Evaluate_RespectsAccessModes()
    {
        var readOnlyUse = SqlSafetyAnalyzer.Evaluate(["USE solria_web;"], AccessMode.ReadOnly);
        Assert.False(readOnlyUse.IsBlocked);

        var readOnlyWrite = SqlSafetyAnalyzer.Evaluate(["INSERT INTO t VALUES (1)"], AccessMode.ReadOnly);
        Assert.True(readOnlyWrite.IsBlocked);

        var safeDestructive = SqlSafetyAnalyzer.Evaluate(["DELETE FROM t"], AccessMode.ReadWriteSafe);
        Assert.False(safeDestructive.IsBlocked);
        Assert.True(safeDestructive.RequiresConfirmation);

        var safeBoundedDelete = SqlSafetyAnalyzer.Evaluate(["DELETE FROM t WHERE id = 42"], AccessMode.ReadWriteSafe);
        Assert.False(safeBoundedDelete.IsBlocked);
        Assert.False(safeBoundedDelete.RequiresConfirmation);

        var fullDestructive = SqlSafetyAnalyzer.Evaluate(["DROP TABLE t"], AccessMode.Full);
        Assert.False(fullDestructive.IsBlocked);
        Assert.False(fullDestructive.RequiresConfirmation);
    }

    [Theory]
    [InlineData("BEGIN NOT ATOMIC CREATE TABLE t (id INT); END;", true)]
    [InlineData("SELECT 1; DROP TEMPORARY TABLE tmp_x;", true)]
    [InlineData("DO $$ BEGIN ALTER TABLE t ADD COLUMN x INT; END $$;", true)]
    [InlineData("SELECT 'CREATE TABLE t (id INT)' FROM t;", false)]
    [InlineData("-- DROP TABLE users\nSELECT * FROM users;", false)]
    [InlineData("SET @modo = 'PREVER'; SELECT 1;", false)]
    public void MayModifySchema_DetectsDdlOutsideLiteralsAndComments(string sql, bool expected)
    {
        Assert.Equal(expected, SqlSafetyAnalyzer.MayModifySchema(sql));
    }
}
