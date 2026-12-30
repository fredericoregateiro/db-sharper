using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using DbSharper.Core.Transfer;
using MySqlConnector;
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

    [Fact]
    public void BuildConnectionString_DisablesChar36GuidParsingAndAllowsZeroDatesByDefault()
    {
        var profile = new ConnectionProfile
        {
            Engine = DatabaseEngine.MariaDb,
            Host = "localhost",
            Port = 3306,
            Database = "solria_web",
            Username = "root"
        };

        var defaultCs = new MySqlConnectionStringBuilder(MySqlProvider.BuildConnectionString(profile, "pw"));
        Assert.Equal(MySqlGuidFormat.None, defaultCs.GuidFormat);
        Assert.True(defaultCs.AllowZeroDateTime);
        Assert.True(defaultCs.AllowUserVariables);

        profile.AdditionalParameters = "GuidFormat=Char36;AllowZeroDateTime=false;AllowUserVariables=false";
        var overriddenCs = new MySqlConnectionStringBuilder(MySqlProvider.BuildConnectionString(profile, "pw"));
        Assert.Equal(MySqlGuidFormat.Char36, overriddenCs.GuidFormat);
        Assert.False(overriddenCs.AllowZeroDateTime);
        Assert.False(overriddenCs.AllowUserVariables);
    }

    [Fact]
    public void BuildTransferConnectionString_EnforcesLosslessBackupSettingsEvenWithAdditionalParameters()
    {
        var profile = new ConnectionProfile
        {
            Engine = DatabaseEngine.MariaDb,
            Host = "localhost",
            Port = 3306,
            Database = "solria_web",
            Username = "root",
            AdditionalParameters = "GuidFormat=Char36;AllowZeroDateTime=false;TreatTinyAsBoolean=true"
        };

        var transferCs = new MySqlConnectionStringBuilder(MySqlBackupEngine.BuildTransferConnectionString(profile, "pw"));
        Assert.Equal(MySqlGuidFormat.None, transferCs.GuidFormat);
        Assert.True(transferCs.AllowZeroDateTime);
        Assert.False(transferCs.TreatTinyAsBoolean);
        Assert.Equal(0u, transferCs.DefaultCommandTimeout);
        Assert.True(transferCs.AllowUserVariables);
    }

    [Fact]
    public void FormatMySqlLiteral_FormatsChar36HexZeroDatesAndExtendedTimeSpans()
    {
        Assert.Equal(
            "'4a757520c95a49b1932091fde22b9552'",
            MySqlBackupEngine.FormatMySqlLiteral("4a757520c95a49b1932091fde22b9552"));

        var zeroDate = new MySqlDateTime(0, 0, 0, 0, 0, 0, 0);
        Assert.Equal("'0000-00-00'", MySqlBackupEngine.FormatMySqlLiteral(zeroDate, isDateOnly: true));
        Assert.Equal("'0000-00-00 00:00:00'", MySqlBackupEngine.FormatMySqlLiteral(zeroDate, isDateOnly: false));

        var validDate = new MySqlDateTime(2026, 12, 18, 14, 30, 5, 0);
        Assert.Equal("'2026-12-18'", MySqlBackupEngine.FormatMySqlLiteral(validDate, isDateOnly: true));
        Assert.Equal("'2026-12-18 14:30:05'", MySqlBackupEngine.FormatMySqlLiteral(validDate, isDateOnly: false));

        var microDate = new MySqlDateTime(2026, 12, 18, 14, 30, 5, 123400);
        Assert.Equal("'2026-12-18 14:30:05.1234'", MySqlBackupEngine.FormatMySqlLiteral(microDate, isDateOnly: false));

        Assert.Equal("'12:30:45'", SqlDialectHelper.FormatLiteral(DatabaseEngine.MariaDb, new TimeSpan(12, 30, 45)));
        Assert.Equal("'51:04:05'", SqlDialectHelper.FormatLiteral(DatabaseEngine.MariaDb, new TimeSpan(2, 3, 4, 5)));
        Assert.Equal("'-51:04:05'", SqlDialectHelper.FormatLiteral(DatabaseEngine.MySql, new TimeSpan(-2, -3, -4, -5)));
        Assert.Equal("'-00:00:00.5'", SqlDialectHelper.FormatLiteral(DatabaseEngine.MariaDb, TimeSpan.FromMilliseconds(-500)));
        Assert.Equal("'00:00:00'", SqlDialectHelper.FormatLiteral(DatabaseEngine.MySql, TimeSpan.Zero));
    }

    [Fact]
    public void MySqlDateTime_DisplaySortingAndTypeInference_HandleZeroDatesSafely()
    {
        var zero = new MySqlDateTime(0, 0, 0, 0, 0, 0, 0);
        var earlier = new MySqlDateTime(2025, 1, 15, 8, 0, 0, 0);
        var later = new MySqlDateTime(2026, 12, 18, 14, 30, 5, 123400);

        Assert.Equal("0000-00-00 00:00:00", DataExporter.FormatCellDisplay(zero));
        Assert.Equal("2026-12-18 14:30:05.1234", DataExporter.FormatCellDisplay(later));
        Assert.Equal("DATETIME", ColumnTypeHelper.InferTypeNameFromValue(zero));
        Assert.Equal("DATETIME", ColumnTypeHelper.InferTypeNameFromClrType(typeof(MySqlDateTime)));

        var result = new QueryResult
        {
            Columns = [new QueryColumn { Name = "created_at", DataTypeName = "DATETIME", Ordinal = 0 }],
            Rows = [[later], [null], [zero], [earlier]]
        };

        var asc = ResultRowSorter.GetSortedRowIndices(result, 0, descending: false);
        Assert.Equal([2, 3, 0, 1], asc);
    }
}
