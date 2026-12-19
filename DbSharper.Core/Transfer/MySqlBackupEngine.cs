using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using MySqlConnector;

namespace DbSharper.Core.Transfer;

public static partial class MySqlBackupEngine
{
    [GeneratedRegex(@"\s+DEFINER\s*=\s*`[^`]*`@`[^`]*`", RegexOptions.IgnoreCase)]
    private static partial Regex DefinerClauseRegex();

    internal static string BuildTransferConnectionString(ConnectionProfile profile, string? password, string? databaseOverride = null)
    {
        var baseCs = MySqlProvider.BuildConnectionString(profile, password, databaseOverride);
        var builder = new MySqlConnectionStringBuilder(baseCs)
        {
            DefaultCommandTimeout = 0,
            AllowUserVariables = true,
            GuidFormat = MySqlGuidFormat.None,
            AllowZeroDateTime = true,
            TreatTinyAsBoolean = false
        };
        return builder.ConnectionString;
    }

    internal static string FormatMySqlLiteral(object? value, bool isDateOnly = false)
    {
        if (value is MySqlDateTime mdt)
            return $"'{SqlDialectHelper.FormatMySqlDateTimeValue(mdt, isDateOnly)}'";

        return SqlDialectHelper.FormatLiteral(DatabaseEngine.MySql, value);
    }

    public static async Task<(string? Charset, string? Collation)> GetDatabaseCharsetAsync(
        ConnectionProfile profile,
        string? password,
        string databaseName,
        CancellationToken ct = default)
    {
        try
        {
            await using var conn = new MySqlConnection(BuildTransferConnectionString(profile, password, string.Empty));
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME
                FROM information_schema.SCHEMATA
                WHERE SCHEMA_NAME = @db
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("@db", databaseName);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var charset = r.IsDBNull(0) ? null : r.GetString(0);
                var collation = r.IsDBNull(1) ? null : r.GetString(1);
                return (charset, collation);
            }
        }
        catch
        {
            // Fall back to server defaults.
        }
        return (null, null);
    }

    public static async Task PrepareTargetDatabaseAsync(
        ConnectionProfile profile,
        string? password,
        string targetDatabaseName,
        TargetDatabaseMode mode,
        string? charset = null,
        string? collation = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetDatabaseName))
            throw new ArgumentException("Target database name is required.", nameof(targetDatabaseName));

        var dbName = targetDatabaseName.Trim();
        var quotedDb = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, dbName);

        await using var conn = new MySqlConnection(BuildTransferConnectionString(profile, password, string.Empty));
        await conn.OpenAsync(ct).ConfigureAwait(false);

        bool exists;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @db;";
            checkCmd.Parameters.AddWithValue("@db", dbName);
            exists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;
        }

        if (mode == TargetDatabaseMode.CreateNew && exists)
            throw new InvalidOperationException($"Target database '{dbName}' already exists. Choose 'Use Existing' or 'Drop & Recreate'.");

        var charsetSql = !string.IsNullOrWhiteSpace(charset) && !string.IsNullOrWhiteSpace(collation)
            ? $" CHARACTER SET {charset} COLLATE {collation}"
            : " CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci";

        if (mode == TargetDatabaseMode.DropAndRecreate)
        {
            await ExecuteNonQueryAsync(conn, $"DROP DATABASE IF EXISTS {quotedDb};", ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(conn, $"CREATE DATABASE {quotedDb}{charsetSql};", ct).ConfigureAwait(false);
        }
        else if (!exists)
        {
            await ExecuteNonQueryAsync(conn, $"CREATE DATABASE {quotedDb}{charsetSql};", ct).ConfigureAwait(false);
        }
    }

    public static async Task<TransferResult> BackupSqlAsync(
        DatabaseBackupRequest req,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        long tablesProcessed = 0;
        long rowsProcessed = 0;

        bool gzip = req.Format == BackupFormat.SqlGzip;
        await using var atomicWriter = BackupFileHelper.CreateAtomicWriter(req.OutputFilePath, gzip);

        await using var conn = new MySqlConnection(BuildTransferConnectionString(req.SourceProfile, req.SourcePassword, req.DatabaseName));
        await conn.OpenAsync(ct).ConfigureAwait(false);

        if (req.WrapInTransaction)
        {
            await ExecuteNonQueryAsync(conn, "SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ;", ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(conn, "START TRANSACTION WITH CONSISTENT SNAPSHOT;", ct).ConfigureAwait(false);
        }

        await using (var writer = new StreamWriter(atomicWriter.OutputStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 65536, leaveOpen: true))
        {
            await writer.WriteLineAsync($"-- db-sharper MySQL/MariaDB Backup ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC)").ConfigureAwait(false);
            await writer.WriteLineAsync($"-- Database: {req.DatabaseName}").ConfigureAwait(false);
            await writer.WriteLineAsync("SET NAMES utf8mb4;").ConfigureAwait(false);
            await writer.WriteLineAsync("SET FOREIGN_KEY_CHECKS = 0;").ConfigureAwait(false);
            await writer.WriteLineAsync("SET UNIQUE_CHECKS = 0;").ConfigureAwait(false);
            await writer.WriteLineAsync("SET SQL_MODE = 'NO_AUTO_VALUE_ON_ZERO';").ConfigureAwait(false);
            await writer.WriteLineAsync().ConfigureAwait(false);

            var quotedDb = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, req.DatabaseName);
            if (req.IncludeCreateDatabase)
            {
                var (charset, collation) = await GetDatabaseCharsetAsync(req.SourceProfile, req.SourcePassword, req.DatabaseName, ct).ConfigureAwait(false);
                var csClause = !string.IsNullOrWhiteSpace(charset) && !string.IsNullOrWhiteSpace(collation)
                    ? $" CHARACTER SET {charset} COLLATE {collation}"
                    : string.Empty;
                await writer.WriteLineAsync($"CREATE DATABASE IF NOT EXISTS {quotedDb}{csClause};").ConfigureAwait(false);
                await writer.WriteLineAsync($"USE {quotedDb};").ConfigureAwait(false);
                await writer.WriteLineAsync().ConfigureAwait(false);
            }

            var selectedSet = BuildSelectedTableSet(req.SelectedTables);
            var tables = await LoadTableNamesAsync(conn, req.DatabaseName, "BASE TABLE", selectedSet, ct).ConfigureAwait(false);

            int batchSize = Math.Clamp(req.InsertBatchSize, 1, 2000);
            for (int i = 0; i < tables.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tblName = tables[i];
                var quotedTbl = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, tblName);
                double pct = tables.Count > 0 ? (double)i / tables.Count * 90.0 : 50.0;
                progress?.Report(new TransferProgress("Exporting tables", $"Exporting {tblName} ({i + 1}/{tables.Count})...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));

                if (req.Scope != TransferScope.DataOnly)
                {
                    if (req.IncludeDropStatements)
                        await writer.WriteLineAsync($"DROP TABLE IF EXISTS {quotedTbl};").ConfigureAwait(false);

                    var createSql = await GetShowCreateAsync(conn, $"SHOW CREATE TABLE {quotedTbl};", columnIndex: 1, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(createSql))
                    {
                        await writer.WriteLineAsync($"{createSql.TrimEnd(';')};").ConfigureAwait(false);
                        await writer.WriteLineAsync().ConfigureAwait(false);
                    }
                }

                if (req.Scope != TransferScope.SchemaOnly)
                {
                    try
                    {
                        var cols = await LoadWritableColumnsAsync(conn, req.DatabaseName, tblName, ct).ConfigureAwait(false);
                        if (cols.Count > 0)
                        {
                            var colListSql = string.Join(", ", cols.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, c)));
                            await using var selectCmd = conn.CreateCommand();
                            selectCmd.CommandText = $"SELECT {colListSql} FROM {quotedTbl};";
                            await using var r = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

                            var isDateCol = new bool[cols.Count];
                            for (int c = 0; c < cols.Count; c++)
                            {
                                try
                                {
                                    isDateCol[c] = string.Equals(r.GetDataTypeName(c), "DATE", StringComparison.OrdinalIgnoreCase);
                                }
                                catch
                                {
                                    isDateCol[c] = false;
                                }
                            }

                            var insertPrefix = $"INSERT INTO {quotedTbl} ({colListSql}) VALUES ";
                            var batchSb = new StringBuilder(8192);
                            int inBatch = 0;

                            while (await r.ReadAsync(ct).ConfigureAwait(false))
                            {
                                if (inBatch == 0)
                                    batchSb.Append(insertPrefix);
                                else
                                    batchSb.Append(",\n");

                                batchSb.Append('(');
                                for (int c = 0; c < cols.Count; c++)
                                {
                                    if (c > 0)
                                        batchSb.Append(", ");
                                    var val = r.IsDBNull(c) ? null : r.GetValue(c);
                                    batchSb.Append(FormatMySqlLiteral(val, isDateCol[c]));
                                }
                                batchSb.Append(')');
                                inBatch++;
                                rowsProcessed++;

                                if (inBatch >= batchSize)
                                {
                                    batchSb.Append(';');
                                    await writer.WriteLineAsync(batchSb.ToString()).ConfigureAwait(false);
                                    batchSb.Clear();
                                    inBatch = 0;

                                    if (rowsProcessed % 1000 == 0)
                                        progress?.Report(new TransferProgress("Exporting data", $"Exporting {tblName}: {rowsProcessed:N0} rows...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));
                                }
                            }

                            if (inBatch > 0)
                            {
                                batchSb.Append(';');
                                await writer.WriteLineAsync(batchSb.ToString()).ConfigureAwait(false);
                            }

                            await writer.WriteLineAsync().ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new InvalidOperationException($"Failed while exporting table '{tblName}': {ex.Message}", ex);
                    }
                }

                tablesProcessed++;
            }

            if (req.Scope != TransferScope.DataOnly && selectedSet is null)
            {
                // Views
                var views = await LoadTableNamesAsync(conn, req.DatabaseName, "VIEW", selectedSet: null, ct).ConfigureAwait(false);
                foreach (var viewName in views)
                {
                    ct.ThrowIfCancellationRequested();
                    var quotedView = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, viewName);
                    var createView = await GetShowCreateAsync(conn, $"SHOW CREATE VIEW {quotedView};", columnIndex: 1, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(createView))
                    {
                        if (req.IncludeDropStatements)
                            await writer.WriteLineAsync($"DROP VIEW IF EXISTS {quotedView};").ConfigureAwait(false);
                        await writer.WriteLineAsync($"{StripDefiner(createView).TrimEnd(';')};").ConfigureAwait(false);
                        await writer.WriteLineAsync().ConfigureAwait(false);
                    }
                }

                // Triggers
                await ExportTriggersAsync(conn, req.DatabaseName, writer, req.IncludeDropStatements, warnings, ct).ConfigureAwait(false);

                // Routines (Procedures & Functions)
                await ExportRoutinesAsync(conn, req.DatabaseName, writer, req.IncludeDropStatements, warnings, ct).ConfigureAwait(false);
            }

            if (req.WrapInTransaction)
                await ExecuteNonQueryAsync(conn, "COMMIT;", ct).ConfigureAwait(false);

            await writer.WriteLineAsync("SET UNIQUE_CHECKS = 1;").ConfigureAwait(false);
            await writer.WriteLineAsync("SET FOREIGN_KEY_CHECKS = 1;").ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }

        long finalBytes = await atomicWriter.CommitAsync(ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Exported {tablesProcessed} tables, {rowsProcessed:N0} rows.", 100, rowsProcessed, finalBytes, LogLine: $"MySQL built-in backup completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in MySQL/MariaDB C# Engine",
            Elapsed = sw.Elapsed,
            TablesProcessed = tablesProcessed,
            RowsProcessed = rowsProcessed,
            OutputBytes = finalBytes,
            OutputPath = req.OutputFilePath,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> RestoreSqlAsync(
        DatabaseRestoreRequest req,
        BackupFormat format,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        long statementsExecuted = 0;

        progress?.Report(new TransferProgress("Preparing database", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}' ({req.TargetMode})..."));
        await PrepareTargetDatabaseAsync(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, req.TargetMode, null, null, ct).ConfigureAwait(false);

        await using var conn = new MySqlConnection(BuildTransferConnectionString(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(conn, "SET FOREIGN_KEY_CHECKS = 0;", ct).ConfigureAwait(false);

        using var input = BackupFileHelper.OpenSqlInput(req.InputFilePath, format);
        await SqlScriptStreamReader.ExecuteScriptAsync(
            input.Reader,
            DatabaseEngine.MySql,
            async (stmt, stmtCt) =>
            {
                try
                {
                    await ExecuteNonQueryAsync(conn, stmt, stmtCt).ConfigureAwait(false);
                    statementsExecuted++;
                    if (statementsExecuted % 100 == 0)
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

        await ExecuteNonQueryAsync(conn, "SET FOREIGN_KEY_CHECKS = 1;", ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Executed {statementsExecuted:N0} SQL statements.", 100, LogLine: $"MySQL built-in restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in MySQL/MariaDB C# Engine",
            Elapsed = sw.Elapsed,
            RowsProcessed = statementsExecuted,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> CopyAsync(
        DatabaseCopyRequest req,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        long tablesCopied = 0;
        long rowsCopied = 0;

        progress?.Report(new TransferProgress("Preparing target", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}'..."));
        var (charset, collation) = await GetDatabaseCharsetAsync(req.SourceProfile, req.SourcePassword, req.SourceDatabaseName, ct).ConfigureAwait(false);
        await PrepareTargetDatabaseAsync(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, req.TargetMode, charset, collation, ct).ConfigureAwait(false);

        await using var srcConn = new MySqlConnection(BuildTransferConnectionString(req.SourceProfile, req.SourcePassword, req.SourceDatabaseName));
        await using var dstConn = new MySqlConnection(BuildTransferConnectionString(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName));
        await srcConn.OpenAsync(ct).ConfigureAwait(false);
        await dstConn.OpenAsync(ct).ConfigureAwait(false);

        await ExecuteNonQueryAsync(srcConn, "SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(srcConn, "START TRANSACTION WITH CONSISTENT SNAPSHOT;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(dstConn, "SET FOREIGN_KEY_CHECKS = 0;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(dstConn, "SET UNIQUE_CHECKS = 0;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(dstConn, "SET SQL_MODE = 'NO_AUTO_VALUE_ON_ZERO';", ct).ConfigureAwait(false);

        var selectedSet = BuildSelectedTableSet(req.SelectedTables);
        var tables = await LoadTableNamesAsync(srcConn, req.SourceDatabaseName, "BASE TABLE", selectedSet, ct).ConfigureAwait(false);

        for (int i = 0; i < tables.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var tblName = tables[i];
            var quotedTbl = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, tblName);
            double pct = tables.Count > 0 ? 10.0 + (double)i / tables.Count * 80.0 : 50.0;
            progress?.Report(new TransferProgress("Copying tables", $"Table {tblName} ({i + 1}/{tables.Count})...", pct, rowsCopied));

            if (req.Scope != TransferScope.DataOnly)
            {
                if (req.IncludeDropTableStatements)
                    await ExecuteNonQueryAsync(dstConn, $"DROP TABLE IF EXISTS {quotedTbl};", ct).ConfigureAwait(false);

                var createSql = await GetShowCreateAsync(srcConn, $"SHOW CREATE TABLE {quotedTbl};", columnIndex: 1, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(createSql))
                    await ExecuteNonQueryAsync(dstConn, createSql, ct).ConfigureAwait(false);
            }

            if (req.Scope != TransferScope.SchemaOnly)
            {
                try
                {
                    var cols = await LoadWritableColumnsAsync(srcConn, req.SourceDatabaseName, tblName, ct).ConfigureAwait(false);
                    if (cols.Count > 0)
                    {
                        var colListSql = string.Join(", ", cols.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, c)));
                        int maxBatch = Math.Max(1, Math.Min(req.BatchSize, Math.Max(1, 20000 / cols.Count)));

                        await using var selectCmd = srcConn.CreateCommand();
                        selectCmd.CommandText = $"SELECT {colListSql} FROM {quotedTbl};";
                        await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

                        var batchRows = new List<object?[]>(maxBatch);
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            var row = new object?[cols.Count];
                            for (int c = 0; c < cols.Count; c++)
                                row[c] = reader.IsDBNull(c) ? DBNull.Value : reader.GetValue(c);

                            batchRows.Add(row);
                            if (batchRows.Count >= maxBatch)
                            {
                                await InsertBatchAsync(dstConn, quotedTbl, colListSql, cols.Count, batchRows, ct).ConfigureAwait(false);
                                rowsCopied += batchRows.Count;
                                batchRows.Clear();
                                progress?.Report(new TransferProgress("Copying data", $"Table {tblName}: {rowsCopied:N0} rows...", pct, rowsCopied));
                            }
                        }

                        if (batchRows.Count > 0)
                        {
                            await InsertBatchAsync(dstConn, quotedTbl, colListSql, cols.Count, batchRows, ct).ConfigureAwait(false);
                            rowsCopied += batchRows.Count;
                            batchRows.Clear();
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new InvalidOperationException($"Failed while copying table '{tblName}': {ex.Message}", ex);
                }
            }

            tablesCopied++;
        }

        if (req.Scope != TransferScope.DataOnly && selectedSet is null)
        {
            var views = await LoadTableNamesAsync(srcConn, req.SourceDatabaseName, "VIEW", selectedSet: null, ct).ConfigureAwait(false);
            foreach (var viewName in views)
            {
                ct.ThrowIfCancellationRequested();
                var quotedView = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, viewName);
                var createView = await GetShowCreateAsync(srcConn, $"SHOW CREATE VIEW {quotedView};", columnIndex: 1, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(createView))
                {
                    await ExecuteNonQueryAsync(dstConn, $"DROP VIEW IF EXISTS {quotedView};", ct).ConfigureAwait(false);
                    await ExecuteNonQueryAsync(dstConn, StripDefiner(createView), ct).ConfigureAwait(false);
                }
            }
        }

        await ExecuteNonQueryAsync(srcConn, "COMMIT;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(dstConn, "SET UNIQUE_CHECKS = 1;", ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(dstConn, "SET FOREIGN_KEY_CHECKS = 1;", ct).ConfigureAwait(false);

        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Copied {tablesCopied} tables, {rowsCopied:N0} rows.", 100, rowsCopied, LogLine: $"MySQL built-in copy completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in MySQL/MariaDB C# Engine",
            Elapsed = sw.Elapsed,
            TablesProcessed = tablesCopied,
            RowsProcessed = rowsCopied,
            Warnings = warnings
        };
    }

    private static async Task InsertBatchAsync(
        MySqlConnection dstConn,
        string quotedTable,
        string colListSql,
        int colCount,
        List<object?[]> rows,
        CancellationToken ct)
    {
        await using var cmd = dstConn.CreateCommand();
        var sb = new StringBuilder();
        sb.Append("INSERT INTO ");
        sb.Append(quotedTable);
        sb.Append(" (");
        sb.Append(colListSql);
        sb.Append(") VALUES ");

        int paramIdx = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            if (r > 0)
                sb.Append(',');
            sb.Append('(');
            for (int c = 0; c < colCount; c++)
            {
                if (c > 0)
                    sb.Append(',');
                var pName = $"@p{paramIdx++}";
                sb.Append(pName);
                cmd.Parameters.AddWithValue(pName, rows[r][c] ?? DBNull.Value);
            }
            sb.Append(')');
        }

        cmd.CommandText = sb.ToString();
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<string>> LoadTableNamesAsync(
        MySqlConnection conn,
        string databaseName,
        string tableType,
        HashSet<string>? selectedSet,
        CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT TABLE_NAME
            FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = @db
              AND TABLE_TYPE = @type
            ORDER BY TABLE_NAME;
            """;
        cmd.Parameters.AddWithValue("@db", databaseName);
        cmd.Parameters.AddWithValue("@type", tableType);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = r.GetString(0);
            if (selectedSet is null || selectedSet.Contains(name))
                list.Add(name);
        }
        return list;
    }

    private static async Task<List<string>> LoadWritableColumnsAsync(
        MySqlConnection conn,
        string databaseName,
        string tableName,
        CancellationToken ct)
    {
        var cols = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COLUMN_NAME, EXTRA
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = @db
              AND TABLE_NAME = @tbl
            ORDER BY ORDINAL_POSITION;
            """;
        cmd.Parameters.AddWithValue("@db", databaseName);
        cmd.Parameters.AddWithValue("@tbl", tableName);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var extra = r.IsDBNull(1) ? string.Empty : r.GetString(1);
            if (extra.Contains("GENERATED", StringComparison.OrdinalIgnoreCase))
                continue;
            cols.Add(r.GetString(0));
        }
        return cols;
    }

    private static async Task<string?> GetShowCreateAsync(MySqlConnection conn, string sql, int columnIndex, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await r.ReadAsync(ct).ConfigureAwait(false) && !r.IsDBNull(columnIndex))
            return r.GetString(columnIndex);
        return null;
    }

    private static async Task ExportTriggersAsync(
        MySqlConnection conn,
        string databaseName,
        StreamWriter writer,
        bool includeDrop,
        List<string> warnings,
        CancellationToken ct)
    {
        var triggerNames = new List<string>();
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db ORDER BY TRIGGER_NAME;";
            cmd.Parameters.AddWithValue("@db", databaseName);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                triggerNames.Add(r.GetString(0));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"Could not enumerate triggers: {ex.Message}");
            return;
        }

        foreach (var trig in triggerNames)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var quotedTrig = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, trig);
                var ddl = await GetShowCreateAsync(conn, $"SHOW CREATE TRIGGER {quotedTrig};", columnIndex: 2, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(ddl))
                {
                    if (includeDrop)
                        await writer.WriteLineAsync($"DROP TRIGGER IF EXISTS {quotedTrig};").ConfigureAwait(false);
                    await writer.WriteLineAsync("DELIMITER ;;").ConfigureAwait(false);
                    await writer.WriteLineAsync($"{StripDefiner(ddl)};;").ConfigureAwait(false);
                    await writer.WriteLineAsync("DELIMITER ;").ConfigureAwait(false);
                    await writer.WriteLineAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Skipped trigger '{trig}': {ex.Message}");
            }
        }
    }

    private static async Task ExportRoutinesAsync(
        MySqlConnection conn,
        string databaseName,
        StreamWriter writer,
        bool includeDrop,
        List<string> warnings,
        CancellationToken ct)
    {
        var routines = new List<(string Name, string Type)>();
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ROUTINE_NAME, ROUTINE_TYPE FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db ORDER BY ROUTINE_TYPE, ROUTINE_NAME;";
            cmd.Parameters.AddWithValue("@db", databaseName);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                routines.Add((r.GetString(0), r.GetString(1)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"Could not enumerate stored routines: {ex.Message}");
            return;
        }

        foreach (var (name, type) in routines)
        {
            ct.ThrowIfCancellationRequested();
            var kind = type.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase) ? "FUNCTION" : "PROCEDURE";
            try
            {
                var quotedName = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.MySql, name);
                var ddl = await GetShowCreateAsync(conn, $"SHOW CREATE {kind} {quotedName};", columnIndex: 2, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(ddl))
                {
                    warnings.Add($"Insufficient privileges to read definition of {kind.ToLowerInvariant()} '{name}'.");
                    continue;
                }

                if (includeDrop)
                    await writer.WriteLineAsync($"DROP {kind} IF EXISTS {quotedName};").ConfigureAwait(false);
                await writer.WriteLineAsync("DELIMITER ;;").ConfigureAwait(false);
                await writer.WriteLineAsync($"{StripDefiner(ddl)};;").ConfigureAwait(false);
                await writer.WriteLineAsync("DELIMITER ;").ConfigureAwait(false);
                await writer.WriteLineAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Skipped {kind.ToLowerInvariant()} '{name}': {ex.Message}");
            }
        }
    }

    private static string StripDefiner(string sql) => DefinerClauseRegex().Replace(sql, string.Empty);

    private static async Task ExecuteNonQueryAsync(MySqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static HashSet<string>? BuildSelectedTableSet(IReadOnlyList<TableRef>? selected) =>
        selected is { Count: > 0 }
            ? selected.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
}
