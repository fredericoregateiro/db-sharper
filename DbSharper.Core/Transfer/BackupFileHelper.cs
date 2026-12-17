using System.IO.Compression;
using System.Text;

namespace DbSharper.Core.Transfer;

public static class BackupFileHelper
{
    private static readonly byte[] SqliteMagic = "SQLite format 3\0"u8.ToArray();
    private static readonly byte[] PgDumpMagic = "PGDMP"u8.ToArray();

    public static BackupFormat DetectFormat(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return BackupFormat.SqlPlain;

        if (File.Exists(filePath))
        {
            try
            {
                Span<byte> header = stackalloc byte[16];
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int read = fs.Read(header);

                if (read >= 2 && header[0] == 0x1F && header[1] == 0x8B)
                    return BackupFormat.SqlGzip;

                if (read >= SqliteMagic.Length && header[..SqliteMagic.Length].SequenceEqual(SqliteMagic))
                    return BackupFormat.SqliteBinary;

                if (read >= PgDumpMagic.Length && header[..PgDumpMagic.Length].SequenceEqual(PgDumpMagic))
                    return BackupFormat.PostgresCustom;
            }
            catch
            {
                // Fall back to extension-based detection if file cannot be read right now.
            }
        }

        if (filePath.EndsWith(".sql.gz", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            return BackupFormat.SqlGzip;
        }

        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".sqlite", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sqlite3", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".db", StringComparison.OrdinalIgnoreCase))
        {
            return BackupFormat.SqliteBinary;
        }

        if (ext.Equals(".dump", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".backup", StringComparison.OrdinalIgnoreCase))
        {
            return BackupFormat.PostgresCustom;
        }

        return BackupFormat.SqlPlain;
    }

    public static string GetDefaultExtension(BackupFormat format) => format switch
    {
        BackupFormat.SqlPlain => ".sql",
        BackupFormat.SqlGzip => ".sql.gz",
        BackupFormat.PostgresCustom => ".dump",
        BackupFormat.SqliteBinary => ".sqlite",
        _ => ".sql"
    };

    public static string BuildDefaultBackupFileName(string databaseName, BackupFormat format)
    {
        var baseName = string.IsNullOrWhiteSpace(databaseName) ? "database" : databaseName.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(baseName.Length);
        foreach (var ch in baseName)
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);

        var safeName = sb.ToString().Trim('_', '.');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "database";

        // Strip common sqlite extension if the db name is a filename like demo.sqlite
        foreach (var stripExt in new[] { ".sqlite3", ".sqlite", ".db" })
        {
            if (safeName.EndsWith(stripExt, StringComparison.OrdinalIgnoreCase) && safeName.Length > stripExt.Length)
            {
                safeName = safeName[..^stripExt.Length];
                break;
            }
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        return $"{safeName}_{stamp}{GetDefaultExtension(format)}";
    }

    public static AtomicFileWriter CreateAtomicWriter(string finalPath, bool gzip) =>
        new(finalPath, gzip);

    public static SqlInputSession OpenSqlInput(string inputPath, BackupFormat format)
    {
        var rawStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        Stream effectiveStream = format == BackupFormat.SqlGzip
            ? new GZipStream(rawStream, CompressionMode.Decompress, leaveOpen: false)
            : rawStream;
        var reader = new StreamReader(effectiveStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);
        return new SqlInputSession(rawStream, reader);
    }
}

public sealed class SqlInputSession : IDisposable
{
    public FileStream RawFileStream { get; }
    public StreamReader Reader { get; }

    public SqlInputSession(FileStream rawFileStream, StreamReader reader)
    {
        RawFileStream = rawFileStream;
        Reader = reader;
    }

    public double GetProgressPercent()
    {
        if (!RawFileStream.CanSeek || RawFileStream.Length <= 0)
            return 0;

        return Math.Clamp((double)RawFileStream.Position / RawFileStream.Length * 100.0, 0.0, 100.0);
    }

    public void Dispose()
    {
        Reader.Dispose();
    }
}

public sealed class AtomicFileWriter : IAsyncDisposable, IDisposable
{
    private readonly FileStream _fileStream;
    private readonly CountingStream _countingStream;
    private readonly GZipStream? _gzipStream;
    private bool _committed;
    private bool _disposed;

    public string FinalPath { get; }
    public string TempPath { get; }
    public Stream OutputStream { get; }
    public long UncompressedBytesWritten => _countingStream.BytesWritten;
    public long FileBytesWritten => _fileStream.Length;

    public AtomicFileWriter(string finalPath, bool gzip)
    {
        FinalPath = Path.GetFullPath(finalPath);
        var dir = Path.GetDirectoryName(FinalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        TempPath = $"{FinalPath}.{Guid.NewGuid():N}.tmp";
        _fileStream = new FileStream(TempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 65536, useAsync: true);
        if (gzip)
        {
            _gzipStream = new GZipStream(_fileStream, CompressionLevel.Optimal, leaveOpen: true);
            _countingStream = new CountingStream(_gzipStream, leaveOpen: true);
        }
        else
        {
            _countingStream = new CountingStream(_fileStream, leaveOpen: true);
        }

        OutputStream = _countingStream;
    }

    public async Task<long> CommitAsync(CancellationToken ct = default)
    {
        if (_committed)
            return new FileInfo(FinalPath).Length;

        await _countingStream.FlushAsync(ct).ConfigureAwait(false);
        if (_gzipStream is not null)
        {
            await _gzipStream.FlushAsync(ct).ConfigureAwait(false);
            await _gzipStream.DisposeAsync().ConfigureAwait(false);
        }

        await _fileStream.FlushAsync(ct).ConfigureAwait(false);
        long finalSize = _fileStream.Length;
        await _fileStream.DisposeAsync().ConfigureAwait(false);

        File.Move(TempPath, FinalPath, overwrite: true);
        _committed = true;
        _disposed = true;
        return finalSize;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { _countingStream.Dispose(); } catch { }
        try { _gzipStream?.Dispose(); } catch { }
        try { _fileStream.Dispose(); } catch { }

        if (!_committed)
            TryDeleteTemp();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { await _countingStream.DisposeAsync().ConfigureAwait(false); } catch { }
        if (_gzipStream is not null)
        {
            try { await _gzipStream.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        try { await _fileStream.DisposeAsync().ConfigureAwait(false); } catch { }

        if (!_committed)
            TryDeleteTemp();
    }

    private void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(TempPath))
                File.Delete(TempPath);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private sealed class CountingStream(Stream inner, bool leaveOpen) : Stream
    {
        public long BytesWritten { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => BytesWritten;
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            BytesWritten += buffer.Length;
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            BytesWritten += count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            BytesWritten += buffer.Length;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !leaveOpen)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
