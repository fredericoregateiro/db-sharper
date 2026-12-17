using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class MariaDbSupportTests
{
    [Fact]
    public void DatabaseProviderFactory_SupportsMariaDb()
    {
        var provider = DatabaseProviderFactory.Create(DatabaseEngine.MariaDb);
        Assert.Equal(DatabaseEngine.MariaDb, provider.Engine);
        Assert.IsType<MySqlProvider>(provider);
    }

    [Fact]
    public void SqlDialectHelper_MariaDbUsesBackticksAndEscapesBackslashes()
    {
        Assert.Equal("`solria_web`.`users`", SqlDialectHelper.QualifyTable(DatabaseEngine.MariaDb, "solria_web", "users"));
        Assert.Equal("`weird``col`", SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MariaDb, "weird`col"));
        Assert.Equal("'a\\\\b''c'", SqlDialectHelper.QuoteStringLiteral(DatabaseEngine.MariaDb, "a\\b'c"));
    }

    [Fact]
    public void ConnectionProfile_GetDisplayEndpoint_OmitsTrailingSlashWhenDatabaseIsEmpty()
    {
        var serverOnly = new ConnectionProfile
        {
            Engine = DatabaseEngine.MariaDb,
            Host = "localhost",
            Port = 3306,
            Database = ""
        };
        Assert.Equal("localhost:3306", serverOnly.GetDisplayEndpoint());

        var withDb = new ConnectionProfile
        {
            Engine = DatabaseEngine.MariaDb,
            Host = "localhost",
            Port = 3306,
            Database = "solria_web"
        };
        Assert.Equal("localhost:3306/solria_web", withDb.GetDisplayEndpoint());
    }

    [Fact]
    public void OrderAndFilterDatabases_OrdersUserDbsFirstFiltersInternalSchemasAndPreservesActiveDb()
    {
        var ordered = MySqlProvider.OrderAndFilterDatabases(
            ["sys", "solria_web", "information_schema", "analytics", "mysql", "performance_schema", "SOLRIA_WEB"],
            currentDatabase: null);

        Assert.Equal(["analytics", "solria_web", "mysql", "sys"], ordered);

        var withActiveSystem = MySqlProvider.OrderAndFilterDatabases(
            ["information_schema", "solria_web", "mysql"],
            currentDatabase: "information_schema");

        Assert.Equal(["information_schema", "solria_web", "mysql"], withActiveSystem);

        var withMissingCurrent = MySqlProvider.OrderAndFilterDatabases(
            ["app_db"],
            currentDatabase: "solria_web");

        Assert.Equal(["app_db", "solria_web"], withMissingCurrent);
    }

    [Fact]
    public void BuildConnectionString_DisablesPoolingByDefaultAndAllowsAdditionalParametersOverride()
    {
        var pgProfile = new ConnectionProfile
        {
            Engine = DatabaseEngine.PostgreSql,
            Host = "localhost",
            Port = 5432,
            Database = "app",
            Username = "user"
        };
        var pgDefault = PostgresProvider.BuildConnectionString(pgProfile, "pw");
        Assert.Contains("Pooling=False", pgDefault, StringComparison.OrdinalIgnoreCase);

        pgProfile.AdditionalParameters = "Pooling=true";
        var pgOverride = PostgresProvider.BuildConnectionString(pgProfile, "pw");
        Assert.EndsWith("Pooling=true", pgOverride, StringComparison.OrdinalIgnoreCase);

        var myProfile = new ConnectionProfile
        {
            Engine = DatabaseEngine.MySql,
            Host = "localhost",
            Port = 3306,
            Database = "app",
            Username = "user"
        };
        var myDefault = MySqlProvider.BuildConnectionString(myProfile, "pw");
        Assert.Contains("Pooling=False", myDefault, StringComparison.OrdinalIgnoreCase);

        myProfile.AdditionalParameters = "Pooling=true";
        var myOverride = MySqlProvider.BuildConnectionString(myProfile, "pw");
        Assert.EndsWith("Pooling=true", myOverride, StringComparison.OrdinalIgnoreCase);
    }
}
