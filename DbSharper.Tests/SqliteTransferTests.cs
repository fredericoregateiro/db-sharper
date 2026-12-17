using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Transfer;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqliteTransferTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_sq_{Guid.NewGuid():N}");
    private readonly DatabaseTransferService _service = new();

    public SqliteTransferTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task BackupAndRestore_SqliteBinary_RoundTripsFullDatabase()
    {
        var sourceDb = Path.Combine(_tempDir, "source.sqlite");
        var backupFile = Path.Combine(_tempDir, "snapshot.sqlite");
        var restoredDb = Path.Combine(_tempDir, "restored.sqlite");

        DemoDatabaseCreator.CreateSampleDatabase(sourceDb);

        var sourceProfile = new ConnectionProfile { Name = "Src", Engine = DatabaseEngine.Sqlite, FilePath = sourceDb };
        var backupResult = await _service.BackupAsync(new DatabaseBackupRequest
        {
            SourceProfile = sourceProfile,
            DatabaseName = Path.GetFileName(sourceDb),
            OutputFilePath = backupFile,
            Format = BackupFormat.SqliteBinary
        });

        Assert.True(backupResult.Succeeded, backupResult.ErrorMessage);
        Assert.True(File.Exists(backupFile));

        var targetProfile = new ConnectionProfile { Name = "Dst", Engine = DatabaseEngine.Sqlite, FilePath = restoredDb, AccessMode = AccessMode.ReadWriteSafe };
        var restoreResult = await _service.RestoreAsync(new DatabaseRestoreRequest
        {
            TargetProfile = targetProfile,
            TargetDatabaseName = Path.GetFileName(restoredDb),
            InputFilePath = backupFile,
            TargetMode = TargetDatabaseMode.CreateNew
        });

        Assert.True(restoreResult.Succeeded, restoreResult.ErrorMessage);
        await AssertDemoDbIntactAsync(targetProfile);
    }

    [Theory]
    [InlineData(BackupFormat.SqlPlain, "backup.sql")]
    [InlineData(BackupFormat.SqlGzip, "backup.sql.gz")]
    public async Task BackupAndRestore_SqlAndGzip_PreservesSchemaBlobsQuotesAndSequence(BackupFormat format, string fileName)
    {
        var sourceDb = Path.Combine(_tempDir, $"src_{format}.sqlite");
        var backupFile = Path.Combine(_tempDir, fileName);
        var restoredDb = Path.Combine(_tempDir, $"dst_{format}.sqlite");

        await CreateRichSqliteDbAsync(sourceDb);

        var sourceProfile = new ConnectionProfile { Name = "Src", Engine = DatabaseEngine.Sqlite, FilePath = sourceDb };
        var backupResult = await _service.BackupAsync(new DatabaseBackupRequest
        {
            SourceProfile = sourceProfile,
            DatabaseName = Path.GetFileName(sourceDb),
            OutputFilePath = backupFile,
            Format = format
        });

        Assert.True(backupResult.Succeeded, backupResult.ErrorMessage);
        Assert.Equal(format, BackupFileHelper.DetectFormat(backupFile));

        var targetProfile = new ConnectionProfile { Name = "Dst", Engine = DatabaseEngine.Sqlite, FilePath = restoredDb, AccessMode = AccessMode.ReadWriteSafe };
        var restoreResult = await _service.RestoreAsync(new DatabaseRestoreRequest
        {
            TargetProfile = targetProfile,
            TargetDatabaseName = Path.GetFileName(restoredDb),
            InputFilePath = backupFile,
            TargetMode = TargetDatabaseMode.CreateNew
        });

        Assert.True(restoreResult.Succeeded, restoreResult.ErrorMessage);

        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(targetProfile, null);
        var res = await session.ExecuteQueryAsync("SELECT id, title, payload, amount FROM notes ORDER BY id;");
        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(2, res.Rows.Count);
        Assert.Equal("Line1\n'Quoted' & \"Double\" — Café", res.Rows[0][1]?.ToString());
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, Assert.IsType<byte[]>(res.Rows[0][2]));
        Assert.Null(res.Rows[1][2]);

        var seqRes = await session.ExecuteQueryAsync("SELECT seq FROM sqlite_sequence WHERE name = 'notes';");
        Assert.Equal(2L, Convert.ToInt64(seqRes.Rows[0][0]));
    }

    [Fact]
    public async Task BackupAndCopy_SelectedTablesAndPartialScopes_RespectSelection()
    {
        var sourceDb = Path.Combine(_tempDir, "demo_src.sqlite");
        var copiedDb = Path.Combine(_tempDir, "demo_partial_copy.sqlite");
        var schemaOnlySql = Path.Combine(_tempDir, "schema_only.sql");

        DemoDatabaseCreator.CreateSampleDatabase(sourceDb);
        var sourceProfile = new ConnectionProfile { Name = "Src", Engine = DatabaseEngine.Sqlite, FilePath = sourceDb };
        var targetProfile = new ConnectionProfile { Name = "Dst", Engine = DatabaseEngine.Sqlite, FilePath = copiedDb, AccessMode = AccessMode.ReadWriteSafe };

        var schemaResult = await _service.BackupAsync(new DatabaseBackupRequest
        {
            SourceProfile = sourceProfile,
            DatabaseName = Path.GetFileName(sourceDb),
            OutputFilePath = schemaOnlySql,
            Format = BackupFormat.SqlPlain,
            Scope = TransferScope.SchemaOnly
        });
        Assert.True(schemaResult.Succeeded, schemaResult.ErrorMessage);
        var sqlContent = await File.ReadAllTextAsync(schemaOnlySql);
        Assert.Contains("CREATE TABLE", sqlContent);
        Assert.DoesNotContain("INSERT INTO", sqlContent);

        var copyResult = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = Path.GetFileName(sourceDb),
            TargetProfile = targetProfile,
            TargetDatabaseName = Path.GetFileName(copiedDb),
            Scope = TransferScope.SchemaAndData,
            TargetMode = TargetDatabaseMode.CreateNew,
            SelectedTables = [new TableRef("main", "customers")]
        });
        Assert.True(copyResult.Succeeded, copyResult.ErrorMessage);

        await using var dstSession = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(targetProfile, null);
        var schema = await dstSession.LoadSchemaAsync();
        var tableNames = schema.AllTables().Select(t => t.Name).ToList();
        Assert.Contains("customers", tableNames);
        Assert.DoesNotContain("orders", tableNames);
    }

    [Fact]
    public async Task Copy_FullDatabase_And_SafetyChecks_WorkAsExpected()
    {
        var sourceDb = Path.Combine(_tempDir, "full_src.sqlite");
        var targetDb = Path.Combine(_tempDir, "full_dst.sqlite");
        DemoDatabaseCreator.CreateSampleDatabase(sourceDb);

        var sourceProfile = new ConnectionProfile { Name = "Src", Engine = DatabaseEngine.Sqlite, FilePath = sourceDb };
        var readOnlyTarget = new ConnectionProfile { Name = "RO", Engine = DatabaseEngine.Sqlite, FilePath = targetDb, AccessMode = AccessMode.ReadOnly };
        var rwTarget = new ConnectionProfile { Name = "RW", Engine = DatabaseEngine.Sqlite, FilePath = targetDb, AccessMode = AccessMode.ReadWriteSafe };

        // 1. ReadOnly blocked
        var roRes = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = "src",
            TargetProfile = readOnlyTarget,
            TargetDatabaseName = "dst"
        });
        Assert.False(roRes.Succeeded);
        Assert.Contains("Read-Only", roRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 2. Self-copy blocked
        var selfRes = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = "src",
            TargetProfile = new ConnectionProfile { Name = "Same", Engine = DatabaseEngine.Sqlite, FilePath = sourceDb, AccessMode = AccessMode.ReadWriteSafe },
            TargetDatabaseName = "src"
        });
        Assert.False(selfRes.Succeeded);

        // 3. Full copy succeeds
        var copyRes = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = "src",
            TargetProfile = rwTarget,
            TargetDatabaseName = "dst",
            TargetMode = TargetDatabaseMode.CreateNew
        });
        Assert.True(copyRes.Succeeded, copyRes.ErrorMessage);
        await AssertDemoDbIntactAsync(rwTarget);

        // 4. CreateNew fails when target already exists; DropAndRecreate succeeds
        var existsRes = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = "src",
            TargetProfile = rwTarget,
            TargetDatabaseName = "dst",
            TargetMode = TargetDatabaseMode.CreateNew
        });
        Assert.False(existsRes.Succeeded);

        var overwriteRes = await _service.CopyDatabaseAsync(new DatabaseCopyRequest
        {
            SourceProfile = sourceProfile,
            SourceDatabaseName = "src",
            TargetProfile = rwTarget,
            TargetDatabaseName = "dst",
            TargetMode = TargetDatabaseMode.DropAndRecreate
        });
        Assert.True(overwriteRes.Succeeded, overwriteRes.ErrorMessage);
        await AssertDemoDbIntactAsync(rwTarget);
    }

    private static async Task AssertDemoDbIntactAsync(ConnectionProfile profile)
    {
        await using var session = await DatabaseProviderFactory.Create(DatabaseEngine.Sqlite).OpenSessionAsync(profile, null);
        var schema = await session.LoadSchemaAsync();
        var names = schema.AllTables().Select(t => t.Name).ToList();
        Assert.Contains("customers", names);
        Assert.Contains("orders", names);
        Assert.Contains("v_order_summary", names);

        var countRes = await session.ExecuteQueryAsync("SELECT COUNT(*) FROM orders;");
        Assert.True(Convert.ToInt64(countRes.Rows[0][0]) > 0);
    }

    private static async Task CreateRichSqliteDbAsync(string path)
    {
        await using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE notes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                payload BLOB,
                amount REAL
            );
            CREATE INDEX idx_notes_title ON notes(title);
            CREATE VIEW v_notes AS SELECT id, title FROM notes;
            INSERT INTO notes (title, payload, amount) VALUES
                ('Line1' || char(10) || '''Quoted'' & "Double" — Café', X'DEADBEEF', 19.95),
                ('Second', NULL, 0.0);
            """;
        await cmd.ExecuteNonQueryAsync();
    }
}
