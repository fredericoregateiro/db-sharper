using DbSharper.Core.Models;
using DbSharper.Core.Transfer;
using Xunit;

namespace DbSharper.Tests;

public sealed class CliToolLocatorAndSecurityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_cli_{Guid.NewGuid():N}");

    public CliToolLocatorAndSecurityTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void DetectTool_PrefersValidCustomPath()
    {
        var fakeExe = Path.Combine(_tempDir, OperatingSystem.IsWindows() ? "pg_dump.exe" : "pg_dump");
        File.WriteAllText(fakeExe, string.Empty);

        var cfg = new CliToolsConfig { PgDumpPath = fakeExe };
        var status = CliToolLocator.DetectTool(CliToolLocator.PgDumpKey, cfg);

        Assert.True(status.IsAvailable);
        Assert.True(status.IsCustomPath);
        Assert.Equal(fakeExe, status.ResolvedPath);
    }

    [Fact]
    public void BuildCliStartInfo_NeverPlacesPasswordsInArguments_UsesEnvVarsOnly()
    {
        const string secret = "Super$ecretPass!99";
        var pgProfile = new ConnectionProfile
        {
            Name = "PG",
            Engine = DatabaseEngine.PostgreSql,
            Host = "db.example.com",
            Port = 5432,
            Database = "appdb",
            Username = "pguser",
            UseSsl = true
        };

        var pgDumpPsi = CliBackupEngine.BuildPgDumpStartInfo(
            "pg_dump", pgProfile, secret, "appdb", BackupFormat.SqlPlain,
            TransferScope.SchemaAndData, null, includeDrop: true, includeCreateDb: false);
        Assert.DoesNotContain(pgDumpPsi.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
        Assert.Equal(secret, pgDumpPsi.Environment["PGPASSWORD"]);
        Assert.Equal("require", pgDumpPsi.Environment["PGSSLMODE"]);

        var psqlPsi = CliBackupEngine.BuildPsqlRestoreStartInfo("psql", pgProfile, secret, "appdb", stopOnError: true);
        Assert.DoesNotContain(psqlPsi.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
        Assert.Equal(secret, psqlPsi.Environment["PGPASSWORD"]);

        var myProfile = new ConnectionProfile
        {
            Name = "MySQL",
            Engine = DatabaseEngine.MySql,
            Host = "mysql.example.com",
            Port = 3306,
            Database = "shop",
            Username = "root",
            UseSsl = true
        };

        var myDumpPsi = CliBackupEngine.BuildMySqlDumpStartInfo(
            "mysqldump", myProfile, secret, "shop", TransferScope.SchemaAndData,
            null, includeDrop: true, includeCreateDb: false, singleTransaction: true);
        Assert.DoesNotContain(myDumpPsi.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
        Assert.Equal(secret, myDumpPsi.Environment["MYSQL_PWD"]);

        var myClientPsi = CliBackupEngine.BuildMySqlClientStartInfo("mysql", myProfile, secret, "shop", stopOnError: true);
        Assert.DoesNotContain(myClientPsi.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
        Assert.Equal(secret, myClientPsi.Environment["MYSQL_PWD"]);
    }

    [Fact]
    public void ValidateCopyCompatibility_EnforcesSafetyAndEngineRules()
    {
        var pg1 = new ConnectionProfile { Name = "PG1", Engine = DatabaseEngine.PostgreSql, Host = "h1", Port = 5432, AccessMode = AccessMode.ReadWriteSafe };
        var pg2 = new ConnectionProfile { Name = "PG2", Engine = DatabaseEngine.PostgreSql, Host = "h2", Port = 5432, AccessMode = AccessMode.ReadWriteSafe };
        var pgReadOnly = new ConnectionProfile { Name = "PG-RO", Engine = DatabaseEngine.PostgreSql, Host = "h2", Port = 5432, AccessMode = AccessMode.ReadOnly };
        var mysql = new ConnectionProfile { Name = "My1", Engine = DatabaseEngine.MySql, Host = "h1", Port = 3306, AccessMode = AccessMode.ReadWriteSafe };
        var maria = new ConnectionProfile { Name = "Maria1", Engine = DatabaseEngine.MariaDb, Host = "h2", Port = 3306, AccessMode = AccessMode.ReadWriteSafe };

        Assert.True(DatabaseTransferService.ValidateCopyCompatibility(pg1, "db", pg2, "db").IsValid);
        Assert.False(DatabaseTransferService.ValidateCopyCompatibility(pg1, "db", pgReadOnly, "db").IsValid);
        Assert.False(DatabaseTransferService.ValidateCopyCompatibility(pg1, "db", pg1, "db").IsValid);
        Assert.True(DatabaseTransferService.ValidateCopyCompatibility(pg1, "db", pg1, "db_copy").IsValid);
        Assert.False(DatabaseTransferService.ValidateCopyCompatibility(pg1, "db", mysql, "db").IsValid);

        var myToMaria = DatabaseTransferService.ValidateCopyCompatibility(mysql, "shop", maria, "shop");
        Assert.True(myToMaria.IsValid);
        Assert.NotNull(myToMaria.WarningMessage);
    }
}
