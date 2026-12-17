using System.IO.Compression;
using System.Text;
using DbSharper.Core.Transfer;
using Xunit;

namespace DbSharper.Tests;

public sealed class BackupFileHelperTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_bf_{Guid.NewGuid():N}");

    public BackupFileHelperTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void DetectFormat_MagicBytesTakePrecedenceOverExtension()
    {
        var gzipWithWrongExt = Path.Combine(_tempDir, "backup.sql");
        using (var fs = File.Create(gzipWithWrongExt))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            gz.Write("SELECT 1;"u8);
        Assert.Equal(BackupFormat.SqlGzip, BackupFileHelper.DetectFormat(gzipWithWrongExt));

        var sqliteWithWrongExt = Path.Combine(_tempDir, "snap.bin");
        File.WriteAllBytes(sqliteWithWrongExt, "SQLite format 3\0extra"u8.ToArray());
        Assert.Equal(BackupFormat.SqliteBinary, BackupFileHelper.DetectFormat(sqliteWithWrongExt));

        var pgDumpWithWrongExt = Path.Combine(_tempDir, "pg.bin");
        File.WriteAllBytes(pgDumpWithWrongExt, "PGDMP\x01\x0e\x00"u8.ToArray());
        Assert.Equal(BackupFormat.PostgresCustom, BackupFileHelper.DetectFormat(pgDumpWithWrongExt));
    }

    [Fact]
    public void DetectFormat_FallsBackToExtensionWhenMissing()
    {
        Assert.Equal(BackupFormat.SqlGzip, BackupFileHelper.DetectFormat(Path.Combine(_tempDir, "a.sql.gz")));
        Assert.Equal(BackupFormat.SqliteBinary, BackupFileHelper.DetectFormat(Path.Combine(_tempDir, "a.sqlite")));
        Assert.Equal(BackupFormat.PostgresCustom, BackupFileHelper.DetectFormat(Path.Combine(_tempDir, "a.dump")));
        Assert.Equal(BackupFormat.SqlPlain, BackupFileHelper.DetectFormat(Path.Combine(_tempDir, "a.sql")));
    }

    [Fact]
    public async Task AtomicFileWriter_CommitsOnSuccessAndCleansUpOnAbort()
    {
        var committedPath = Path.Combine(_tempDir, "committed.sql.gz");
        await using (var writer = BackupFileHelper.CreateAtomicWriter(committedPath, gzip: true))
        {
            await writer.OutputStream.WriteAsync("CREATE TABLE t (id INT);"u8.ToArray());
            var finalBytes = await writer.CommitAsync();
            Assert.True(finalBytes > 0);
        }

        Assert.True(File.Exists(committedPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        using var input = BackupFileHelper.OpenSqlInput(committedPath, BackupFormat.SqlGzip);
        Assert.Equal("CREATE TABLE t (id INT);", await input.Reader.ReadToEndAsync());

        var abortedPath = Path.Combine(_tempDir, "aborted.sql");
        await using (var writer = BackupFileHelper.CreateAtomicWriter(abortedPath, gzip: false))
        {
            await writer.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("PARTIAL DATA"));
            // Dispose without CommitAsync
        }

        Assert.False(File.Exists(abortedPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void BuildDefaultBackupFileName_SanitizesInvalidCharsAndStripsSqliteExt()
    {
        var name = BackupFileHelper.BuildDefaultBackupFileName("demo:db/prod.sqlite", BackupFormat.SqlGzip);
        Assert.EndsWith(".sql.gz", name, StringComparison.Ordinal);
        Assert.DoesNotContain(":", name);
        Assert.DoesNotContain("/", name);
        Assert.DoesNotContain(".sqlite_", name);
    }
}
