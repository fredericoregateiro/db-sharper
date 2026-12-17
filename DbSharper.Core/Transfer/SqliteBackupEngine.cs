using System.Diagnostics;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Microsoft.Data.Sqlite;

namespace DbSharper.Core.Transfer;

public static class SqliteBackupEngine
{
    public static async Task<TransferResult> BackupAsync(
        DatabaseBackupRequest req,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.SourceProfile.FilePath))
            throw new InvalidOperationException("SQLite source database file path is required.");
        if (!File.Exists(req.SourceProfile.FilePath))
            throw new FileNotFoundException("SQLite source database file not found.", req.SourceProfile.FilePath);

        if (req.Format == BackupFormat.SqliteBinary)
            return await BackupBinaryAsync(req, progress, ct).ConfigureAwait(false);

        return await BackupSqlAsync(req, progress, ct).ConfigureAwait(false);
    }

    public static async Task<TransferResult> RestoreAsync(
        DatabaseRestoreRequest req,
        BackupFormat format,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.TargetProfile.FilePath))
            throw new InvalidOperationException("SQLite target database file path is required.");
        if (!File.Exists(req.InputFilePath))
            throw new FileNotFoundException("Backup file not found.", req.InputFilePath);

        if (format == BackupFormat.SqliteBinary)
            return await RestoreBinaryAsync(req, progress, ct).ConfigureAwait(false);

        return await RestoreSqlAsync(req, format, progress, ct).ConfigureAwait(false);
    }

    public static async Task<TransferResult> CopyAsync(
        DatabaseCopyRequest req,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.SourceProfile.FilePath))
            throw new InvalidOperationException("SQLite source file path is required.");
        if (string.IsNullOrWhiteSpace(req.TargetProfile.FilePath))
            throw new InvalidOperationException("SQLite target file path is required.");
        if (!File.Exists(req.SourceProfile.FilePath))
            throw new FileNotFoundException("SQLite source file not found.", req.SourceProfile.FilePath);

        var srcFull = Path.GetFullPath(req.SourceProfile.FilePath);
        var dstFull = Path.GetFullPath(req.TargetProfile.FilePath);
        if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Source and target SQLite database files cannot be the same file.");

        var sw = Stopwatch.StartNew();
        PrepareTargetSqliteFile(dstFull, req.TargetMode);

        bool isFullCopy = req.Scope == TransferScope.SchemaAndData
            && (req.SelectedTables is null || req.SelectedTables.Count == 0);

        if (isFullCopy)
        {
            progress?.Report(new TransferProgress("Copying SQLite DB", "Running SQLite online backup API...", 25, LogLine: $"Copying '{Path.GetFileName(srcFull)}' → '{Path.GetFileName(dstFull)}' via SQLite BackupDatabase API..."));

            await using (var srcConn = OpenSqliteConnection(srcFull, SqliteOpenMode.ReadOnly))
            await using (var dstConn = OpenSqliteConnection(dstFull, SqliteOpenMode.ReadWriteCreate))
            {
                await srcConn.OpenAsync(ct).ConfigureAwait(false);
                await dstConn.OpenAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                srcConn.BackupDatabase(dstConn);
            }

            SqliteConnection.ClearAllPools();
            long size = new FileInfo(dstFull).Length;
            sw.Stop();
            progress?.Report(new TransferProgress("Completed", "SQLite database copied.", 100, BytesProcessed: size, LogLine: $"Copy completed in {sw.Elapsed.TotalSeconds:F1}s ({size:N0} bytes)."));
            return new TransferResult
            {
                Succeeded = true,
                EngineUsed = "SQLite Online Backup API",
                Elapsed = sw.Elapsed,
                OutputBytes = size,
                OutputPath = dstFull
            };
        }

        // Filtered or partial-scope copy
        long tablesCopied = 0;
        long rowsCopied = 0;
        var warnings = new List<string>();

        await using (var srcConn = OpenSqliteConnection(srcFull, SqliteOpenMode.ReadOnly))
        await using (var dstConn = OpenSqliteConnection(dstFull, SqliteOpenMode.ReadWriteCreate))
        {
            await srcConn.OpenAsync(ct).ConfigureAwait(false);
            await dstConn.OpenAsync(ct).ConfigureAwait(false);

            var objects = await LoadMasterObjectsAsync(srcConn, ct).ConfigureAwait(false);
            var selectedSet = BuildSelectedTableSet(req.SelectedTables);
            var tables = objects.Where(o => o.Type == "table" && IsIncludedTable(o.Name, selectedSet)).ToList();

            await ExecuteNonQueryAsync(dstConn, "PRAGMA foreign_keys = OFF;", tx: null, ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await dstConn.BeginTransactionAsync(ct).ConfigureAwait(false);

            for (int i = 0; i < tables.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tbl = tables[i];
                double pct = tables.Count > 0 ? (double)i / tables.Count * 90.0 : 50.0;
                progress?.Report(new TransferProgress("Copying tables", $"Table {tbl.Name} ({i + 1}/{tables.Count})...", pct, rowsCopied));

                if (req.Scope != TransferScope.DataOnly && !string.IsNullOrWhiteSpace(tbl.Sql))
                {
                    if (req.IncludeDropTableStatements)
                    {
                        await ExecuteNonQueryAsync(
                            dstConn,
                            $"DROP TABLE IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, tbl.Name)};",
                            tx,
                            ct).ConfigureAwait(false);
                    }
                    await ExecuteNonQueryAsync(dstConn, tbl.Sql, tx, ct).ConfigureAwait(false);
                }

                if (req.Scope != TransferScope.SchemaOnly)
                {
                    var cols = await GetWritableColumnsAsync(srcConn, tbl.Name, ct).ConfigureAwait(false);
                    if (cols.Count > 0)
                    {
                        var quotedTable = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, tbl.Name);
                        var colListSql = string.Join(", ", cols.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, c)));
                        var paramNames = cols.Select((_, idx) => $"$p{idx}").ToArray();
                        var insertSql = $"INSERT INTO {quotedTable} ({colListSql}) VALUES ({string.Join(", ", paramNames)});";

                        await using var insertCmd = dstConn.CreateCommand();
                        insertCmd.Transaction = tx;
                        insertCmd.CommandText = insertSql;
                        var parameters = new SqliteParameter[cols.Count];
                        for (int c = 0; c < cols.Count; c++)
                        {
                            parameters[c] = insertCmd.CreateParameter();
                            parameters[c].ParameterName = paramNames[c];
                            insertCmd.Parameters.Add(parameters[c]);
                        }

                        await using var selectCmd = srcConn.CreateCommand();
                        selectCmd.CommandText = $"SELECT {colListSql} FROM {quotedTable};";
                        await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            for (int c = 0; c < cols.Count; c++)
                                parameters[c].Value = reader.IsDBNull(c) ? DBNull.Value : reader.GetValue(c);

                            await insertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                            rowsCopied++;
                        }
                    }
                }

                tablesCopied++;
            }

            if (req.Scope != TransferScope.DataOnly)
            {
                var includedTableNames = tables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var obj in objects.Where(o => o.Type is "index" or "trigger" or "view"))
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(obj.Sql))
                        continue;

                    if (obj.Type is "index" or "trigger" && !includedTableNames.Contains(obj.TableName))
                        continue;
                    if (obj.Type == "view" && selectedSet is not null)
                        continue;

                    if (obj.Type == "index")
                        await ExecuteNonQueryAsync(dstConn, $"DROP INDEX IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, obj.Name)};", tx, ct).ConfigureAwait(false);
                    else if (obj.Type == "trigger")
                        await ExecuteNonQueryAsync(dstConn, $"DROP TRIGGER IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, obj.Name)};", tx, ct).ConfigureAwait(false);
                    else if (obj.Type == "view")
                        await ExecuteNonQueryAsync(dstConn, $"DROP VIEW IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, obj.Name)};", tx, ct).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(dstConn, obj.Sql, tx, ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(dstConn, "PRAGMA foreign_keys = ON;", tx: null, ct).ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
        long finalSize = new FileInfo(dstFull).Length;
        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Copied {tablesCopied} tables, {rowsCopied:N0} rows.", 100, rowsCopied, finalSize, LogLine: $"SQLite copy completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in SQLite Engine",
            Elapsed = sw.Elapsed,
            TablesProcessed = tablesCopied,
            RowsProcessed = rowsCopied,
            OutputBytes = finalSize,
            OutputPath = dstFull,
            Warnings = warnings
        };
    }

    private static async Task<TransferResult> BackupBinaryAsync(
        DatabaseBackupRequest req,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var finalPath = Path.GetFullPath(req.OutputFilePath);
        var dir = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
        progress?.Report(new TransferProgress("Backing up SQLite", "Creating binary snapshot via SQLite BackupDatabase API...", 25, LogLine: $"Backing up '{req.SourceProfile.FilePath}' to '{finalPath}'..."));

        try
        {
            await using (var srcConn = OpenSqliteConnection(req.SourceProfile.FilePath, SqliteOpenMode.ReadOnly))
            await using (var dstConn = OpenSqliteConnection(tempPath, SqliteOpenMode.ReadWriteCreate))
            {
                await srcConn.OpenAsync(ct).ConfigureAwait(false);
                await dstConn.OpenAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                srcConn.BackupDatabase(dstConn);
            }

            SqliteConnection.ClearAllPools();
            File.Move(tempPath, finalPath, overwrite: true);
            long size = new FileInfo(finalPath).Length;
            sw.Stop();

            progress?.Report(new TransferProgress("Completed", $"Binary backup saved ({size:N0} bytes).", 100, BytesProcessed: size, LogLine: $"Binary SQLite backup completed in {sw.Elapsed.TotalSeconds:F1}s."));
            return new TransferResult
            {
                Succeeded = true,
                EngineUsed = "SQLite Online Backup API",
                Elapsed = sw.Elapsed,
                OutputBytes = size,
                OutputPath = finalPath
            };
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static async Task<TransferResult> RestoreBinaryAsync(
        DatabaseRestoreRequest req,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var targetPath = Path.GetFullPath(req.TargetProfile.FilePath);
        PrepareTargetSqliteFile(targetPath, req.TargetMode);

        progress?.Report(new TransferProgress("Restoring SQLite", "Restoring binary backup...", 25, LogLine: $"Restoring '{req.InputFilePath}' → '{targetPath}'..."));

        await using (var srcConn = OpenSqliteConnection(req.InputFilePath, SqliteOpenMode.ReadOnly))
        await using (var dstConn = OpenSqliteConnection(targetPath, SqliteOpenMode.ReadWriteCreate))
        {
            await srcConn.OpenAsync(ct).ConfigureAwait(false);
            await dstConn.OpenAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            srcConn.BackupDatabase(dstConn);
        }

        SqliteConnection.ClearAllPools();
        sw.Stop();
        progress?.Report(new TransferProgress("Completed", "SQLite binary restore completed.", 100, LogLine: $"Restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "SQLite Online Backup API",
            Elapsed = sw.Elapsed,
            OutputPath = targetPath
        };
    }

    private static async Task<TransferResult> BackupSqlAsync(
        DatabaseBackupRequest req,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long tablesProcessed = 0;
        long rowsProcessed = 0;

        bool gzip = req.Format == BackupFormat.SqlGzip;
        await using var atomicWriter = BackupFileHelper.CreateAtomicWriter(req.OutputFilePath, gzip);

        await using var conn = OpenSqliteConnection(req.SourceProfile.FilePath, SqliteOpenMode.ReadOnly);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var objects = await LoadMasterObjectsAsync(conn, ct).ConfigureAwait(false);
        var selectedSet = BuildSelectedTableSet(req.SelectedTables);
        var tables = objects.Where(o => o.Type == "table" && IsIncludedTable(o.Name, selectedSet)).ToList();

        await using (var writer = new StreamWriter(atomicWriter.OutputStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 65536, leaveOpen: true))
        {
            await writer.WriteLineAsync($"-- db-sharper SQLite Backup ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC)").ConfigureAwait(false);
            await writer.WriteLineAsync($"-- Source: {Path.GetFileName(req.SourceProfile.FilePath)}").ConfigureAwait(false);
            await writer.WriteLineAsync("PRAGMA foreign_keys = OFF;").ConfigureAwait(false);
            if (req.WrapInTransaction)
                await writer.WriteLineAsync("BEGIN TRANSACTION;").ConfigureAwait(false);
            await writer.WriteLineAsync().ConfigureAwait(false);

            for (int i = 0; i < tables.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tbl = tables[i];
                double pct = tables.Count > 0 ? (double)i / tables.Count * 90.0 : 50.0;
                progress?.Report(new TransferProgress("Exporting tables", $"Exporting {tbl.Name} ({i + 1}/{tables.Count})...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));

                if (req.Scope != TransferScope.DataOnly && !string.IsNullOrWhiteSpace(tbl.Sql))
                {
                    if (req.IncludeDropStatements)
                        await writer.WriteLineAsync($"DROP TABLE IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, tbl.Name)};").ConfigureAwait(false);

                    await writer.WriteLineAsync($"{tbl.Sql.TrimEnd(';')};").ConfigureAwait(false);
                    await writer.WriteLineAsync().ConfigureAwait(false);
                }

                if (req.Scope != TransferScope.SchemaOnly)
                {
                    var cols = await GetWritableColumnsAsync(conn, tbl.Name, ct).ConfigureAwait(false);
                    if (cols.Count > 0)
                    {
                        var quotedTable = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, tbl.Name);
                        var colListSql = string.Join(", ", cols.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, c)));

                        await using var selectCmd = conn.CreateCommand();
                        selectCmd.CommandText = $"SELECT {colListSql} FROM {quotedTable};";
                        await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

                        var sb = new StringBuilder(512);
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            sb.Clear();
                            sb.Append("INSERT INTO ");
                            sb.Append(quotedTable);
                            sb.Append(" (");
                            sb.Append(colListSql);
                            sb.Append(") VALUES (");
                            for (int c = 0; c < cols.Count; c++)
                            {
                                if (c > 0)
                                    sb.Append(", ");
                                var val = reader.IsDBNull(c) ? null : reader.GetValue(c);
                                sb.Append(SqlDialectHelper.FormatLiteral(DatabaseEngine.Sqlite, val));
                            }
                            sb.Append(");");
                            await writer.WriteLineAsync(sb.ToString()).ConfigureAwait(false);
                            rowsProcessed++;

                            if (rowsProcessed % 500 == 0)
                                progress?.Report(new TransferProgress("Exporting data", $"Exporting {tbl.Name}: {rowsProcessed:N0} rows...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));
                        }

                        await writer.WriteLineAsync().ConfigureAwait(false);
                    }
                }

                tablesProcessed++;
            }

            if (req.Scope != TransferScope.DataOnly)
            {
                var includedTableNames = tables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var obj in objects.Where(o => o.Type is "index" or "trigger" or "view"))
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(obj.Sql))
                        continue;
                    if (obj.Type is "index" or "trigger" && !includedTableNames.Contains(obj.TableName))
                        continue;
                    if (obj.Type == "view" && selectedSet is not null)
                        continue;

                    if (req.IncludeDropStatements)
                    {
                        var dropKind = obj.Type.ToUpperInvariant();
                        await writer.WriteLineAsync($"DROP {dropKind} IF EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, obj.Name)};").ConfigureAwait(false);
                    }
                    await writer.WriteLineAsync($"{obj.Sql.TrimEnd(';')};").ConfigureAwait(false);
                }

                if (req.Scope != TransferScope.SchemaOnly)
                    await WriteSqliteSequenceAsync(conn, writer, includedTableNames, ct).ConfigureAwait(false);
            }

            if (req.WrapInTransaction)
                await writer.WriteLineAsync("COMMIT;").ConfigureAwait(false);
            await writer.WriteLineAsync("PRAGMA foreign_keys = ON;").ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }

        long finalBytes = await atomicWriter.CommitAsync(ct).ConfigureAwait(false);
        SqliteConnection.ClearAllPools();
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Exported {tablesProcessed} tables, {rowsProcessed:N0} rows.", 100, rowsProcessed, finalBytes, LogLine: $"SQLite SQL backup completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in SQLite SQL Engine",
            Elapsed = sw.Elapsed,
            TablesProcessed = tablesProcessed,
            RowsProcessed = rowsProcessed,
            OutputBytes = finalBytes,
            OutputPath = req.OutputFilePath
        };
    }

    private static async Task<TransferResult> RestoreSqlAsync(
        DatabaseRestoreRequest req,
        BackupFormat format,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var targetPath = Path.GetFullPath(req.TargetProfile.FilePath);
        PrepareTargetSqliteFile(targetPath, req.TargetMode);
        var warnings = new List<string>();
        long statementsExecuted = 0;

        await using (var conn = OpenSqliteConnection(targetPath, SqliteOpenMode.ReadWriteCreate))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(conn, "PRAGMA foreign_keys = OFF;", tx: null, ct).ConfigureAwait(false);

            using var input = BackupFileHelper.OpenSqlInput(req.InputFilePath, format);
            await SqlScriptStreamReader.ExecuteScriptAsync(
                input.Reader,
                DatabaseEngine.Sqlite,
                async (stmt, stmtCt) =>
                {
                    try
                    {
                        await ExecuteNonQueryAsync(conn, stmt, tx: null, stmtCt).ConfigureAwait(false);
                        statementsExecuted++;
                        if (statementsExecuted % 200 == 0)
                        {
                            progress?.Report(new TransferProgress(
                                "Restoring SQL",
                                $"Executed {statementsExecuted:N0} statements...",
                                input.GetProgressPercent()));
                        }
                    }
                    catch (Exception ex) when (!req.StopOnError && ex is not OperationCanceledException)
                    {
                        warnings.Add($"Statement #{statementsExecuted + 1}: {ex.Message}");
                    }
                },
                onPostgresCopy: null,
                ct).ConfigureAwait(false);

            await ExecuteNonQueryAsync(conn, "PRAGMA foreign_keys = ON;", tx: null, ct).ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Executed {statementsExecuted:N0} SQL statements.", 100, LogLine: $"SQLite SQL restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in SQLite SQL Engine",
            Elapsed = sw.Elapsed,
            RowsProcessed = statementsExecuted,
            OutputPath = targetPath,
            Warnings = warnings
        };
    }

    private static void PrepareTargetSqliteFile(string targetPath, TargetDatabaseMode mode)
    {
        SqliteConnection.ClearAllPools();
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (mode == TargetDatabaseMode.CreateNew && File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            throw new InvalidOperationException($"Target SQLite file '{targetPath}' already exists. Choose 'Use Existing' or 'Drop & Recreate'.");

        if (mode == TargetDatabaseMode.DropAndRecreate)
        {
            TryDeleteFile(targetPath);
            TryDeleteFile(targetPath + "-wal");
            TryDeleteFile(targetPath + "-shm");
        }
    }

    private static SqliteConnection OpenSqliteConnection(string filePath, SqliteOpenMode mode)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = mode,
            Pooling = false
        }.ConnectionString;
        return new SqliteConnection(cs);
    }

    private static async Task<List<(string Type, string Name, string TableName, string Sql)>> LoadMasterObjectsAsync(
        SqliteConnection conn,
        CancellationToken ct)
    {
        var list = new List<(string, string, string, string)>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT type, name, tbl_name, sql
            FROM sqlite_master
            WHERE type IN ('table', 'index', 'trigger', 'view')
              AND name NOT LIKE 'sqlite_%'
              AND sql IS NOT NULL
            ORDER BY CASE type
                WHEN 'table' THEN 1
                WHEN 'index' THEN 2
                WHEN 'view' THEN 3
                WHEN 'trigger' THEN 4
                ELSE 5
            END, name;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((
                r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? string.Empty : r.GetString(2),
                r.GetString(3)));
        }
        return list;
    }

    private static async Task<List<string>> GetWritableColumnsAsync(SqliteConnection conn, string tableName, CancellationToken ct)
    {
        var cols = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_xinfo({SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, tableName)});";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            int hidden = r.GetInt32(6);
            if (hidden is 2 or 3) // virtual or stored generated columns
                continue;
            cols.Add(r.GetString(1));
        }
        return cols;
    }

    private static async Task WriteSqliteSequenceAsync(
        SqliteConnection conn,
        StreamWriter writer,
        HashSet<string> includedTables,
        CancellationToken ct)
    {
        bool hasSeqTable = false;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='sqlite_sequence' LIMIT 1;";
            hasSeqTable = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
        }

        if (!hasSeqTable)
            return;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, seq FROM sqlite_sequence;";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var tName = r.GetString(0);
            if (!includedTables.Contains(tName))
                continue;

            var seq = r.GetInt64(1);
            var litName = SqlDialectHelper.QuoteStringLiteral(DatabaseEngine.Sqlite, tName);
            await writer.WriteLineAsync($"DELETE FROM sqlite_sequence WHERE name = {litName};").ConfigureAwait(false);
            await writer.WriteLineAsync($"INSERT INTO sqlite_sequence (name, seq) VALUES ({litName}, {seq});").ConfigureAwait(false);
        }
    }

    private static async Task ExecuteNonQueryAsync(SqliteConnection conn, string sql, SqliteTransaction? tx, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static HashSet<string>? BuildSelectedTableSet(IReadOnlyList<TableRef>? selected) =>
        selected is { Count: > 0 }
            ? selected.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

    private static bool IsIncludedTable(string tableName, HashSet<string>? selectedSet) =>
        selectedSet is null || selectedSet.Contains(tableName);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup error; subsequent operation will report lock if still held.
        }
    }
}
