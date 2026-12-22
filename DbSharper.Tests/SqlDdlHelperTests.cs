using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlDdlHelperTests
{
    [Fact]
    public void EnsureCreateTableIfNotExists_HandlesDialectsModifiersCommentsAndIdempotency()
    {
        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS orders (id INTEGER PRIMARY KEY);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE TABLE orders (id INTEGER PRIMARY KEY)"));

        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS \"weird name\" (id INTEGER);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE TABLE \"weird name\" (id INTEGER);"));

        Assert.Equal(
            "CREATE TEMP TABLE IF NOT EXISTS tmp_items (id INT);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE TEMP TABLE tmp_items (id INT)"));

        Assert.Equal(
            "CREATE UNLOGGED TABLE IF NOT EXISTS cache_entries (k TEXT PRIMARY KEY);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE UNLOGGED TABLE cache_entries (k TEXT PRIMARY KEY);"));

        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS `users` (\n  `id` int(11) NOT NULL\n) ENGINE=InnoDB;",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE TABLE `users` (\n  `id` int(11) NOT NULL\n) ENGINE=InnoDB"));

        // Already has IF NOT EXISTS -> must not duplicate
        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS already_safe (id INT);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("CREATE TABLE IF NOT EXISTS already_safe (id INT);;"));

        // Leading comment preserved
        Assert.Equal(
            "-- generated comment\nCREATE TABLE IF NOT EXISTS orders (id INT);",
            SqlDdlHelper.EnsureCreateTableIfNotExists("-- generated comment\nCREATE TABLE orders (id INT)"));
    }

    [Fact]
    public void EnsureCreateIndexIfNotExists_HandlesNormalUniqueAndExisting()
    {
        Assert.Equal(
            "CREATE INDEX IF NOT EXISTS idx_orders_customer ON orders (customer_id);",
            SqlDdlHelper.EnsureCreateIndexIfNotExists("CREATE INDEX idx_orders_customer ON orders (customer_id)"));

        Assert.Equal(
            "CREATE UNIQUE INDEX IF NOT EXISTS idx_users_email ON users (email);",
            SqlDdlHelper.EnsureCreateIndexIfNotExists("CREATE UNIQUE INDEX idx_users_email ON users (email);"));

        Assert.Equal(
            "CREATE INDEX IF NOT EXISTS idx_safe ON users (name);",
            SqlDdlHelper.EnsureCreateIndexIfNotExists("CREATE INDEX IF NOT EXISTS idx_safe ON users (name)"));
    }

    [Fact]
    public void BuildPostgresCreateTableSql_EmitsIfNotExistsConstraintsPartitionAndIndexes()
    {
        var cols = new List<PostgresColumnDdlSpec>
        {
            new("id", "bigint", true, null, 'a', '\0'),
            new("tenant_id", "integer", true, null, '\0', '\0'),
            new("email", "text", true, null, '\0', '\0'),
            new("total", "numeric(12,2)", true, "0", '\0', '\0'),
            new("email_lower", "text", false, "lower(email)", '\0', 's')
        };

        var constraints = new List<string>
        {
            "CONSTRAINT \"pk_orders\" PRIMARY KEY (id)",
            "CONSTRAINT \"uq_orders_email\" UNIQUE (email)",
            "CONSTRAINT \"ck_orders_total\" CHECK ((total >= 0))",
            "CONSTRAINT \"fk_orders_tenant\" FOREIGN KEY (tenant_id) REFERENCES public.tenants(id)"
        };

        var indexes = new List<string>
        {
            "CREATE INDEX idx_orders_tenant ON public.orders USING btree (tenant_id)",
            "CREATE UNIQUE INDEX idx_orders_email_lower ON public.orders USING btree (email_lower)"
        };

        var sql = SqlDdlHelper.BuildPostgresCreateTableSql(
            "public",
            "orders",
            cols,
            constraints,
            partitionByClause: "RANGE (tenant_id)",
            secondaryIndexDdls: indexes);

        Assert.StartsWith("CREATE TABLE IF NOT EXISTS \"public\".\"orders\" (", sql);
        Assert.Contains("\"id\" bigint GENERATED ALWAYS AS IDENTITY", sql);
        Assert.Contains("\"email_lower\" text GENERATED ALWAYS AS (lower(email)) STORED", sql);
        Assert.Contains("\"total\" numeric(12,2) DEFAULT 0 NOT NULL", sql);
        Assert.Contains("CONSTRAINT \"pk_orders\" PRIMARY KEY (id)", sql);
        Assert.Contains("CONSTRAINT \"uq_orders_email\" UNIQUE (email)", sql);
        Assert.Contains("CONSTRAINT \"ck_orders_total\" CHECK ((total >= 0))", sql);
        Assert.Contains("CONSTRAINT \"fk_orders_tenant\" FOREIGN KEY (tenant_id) REFERENCES public.tenants(id)", sql);
        Assert.Contains(") PARTITION BY RANGE (tenant_id);", sql);
        Assert.Contains("CREATE INDEX IF NOT EXISTS idx_orders_tenant ON public.orders USING btree (tenant_id);", sql);
        Assert.Contains("CREATE UNIQUE INDEX IF NOT EXISTS idx_orders_email_lower ON public.orders USING btree (email_lower);", sql);
    }

    [Fact]
    public void ParseSqliteTriggerSummary_ExtractsTimingAndEvent()
    {
        Assert.Equal(
            ("AFTER", "INSERT"),
            SqlDdlHelper.ParseSqliteTriggerSummary("CREATE TRIGGER trg_audit AFTER INSERT ON orders BEGIN SELECT 1; END"));

        Assert.Equal(
            ("BEFORE", "DELETE"),
            SqlDdlHelper.ParseSqliteTriggerSummary("CREATE TRIGGER trg_del before delete on orders BEGIN SELECT 1; END"));

        Assert.Equal(
            ("INSTEAD OF", "UPDATE"),
            SqlDdlHelper.ParseSqliteTriggerSummary("CREATE TRIGGER trg_view INSTEAD   OF UPDATE OF status ON v_orders BEGIN SELECT 1; END"));

        Assert.Equal(("", ""), SqlDdlHelper.ParseSqliteTriggerSummary(null));
    }
}
