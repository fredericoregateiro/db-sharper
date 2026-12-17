using System.Diagnostics;
using System.Globalization;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using Npgsql;

namespace DbSharper.Core.Transfer;

public static class PostgresBackupEngine
{
    internal static string BuildTransferConnectionString(ConnectionProfile profile, string? password, string? databaseOverride = null)
    {
        var baseCs = PostgresProvider.BuildConnectionString(profile, password, databaseOverride);
        var builder = new NpgsqlConnectionStringBuilder(baseCs)
        {
            CommandTimeout = 0
        };
        return builder.ConnectionString;
    }

    public static async Task PrepareTargetDatabaseAsync(
        ConnectionProfile profile,
        string? password,
        string targetDatabaseName,
        TargetDatabaseMode mode,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetDatabaseName))
            throw new ArgumentException("Target database name is required.", nameof(targetDatabaseName));

        var dbName = targetDatabaseName.Trim();
        var quotedDb = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, dbName);

        NpgsqlConnection? maintenanceConn = null;
        try
        {
            foreach (var candidateDb in new[] { "postgres", "template1" })
            {
                try
                {
                    var conn = new NpgsqlConnection(BuildTransferConnectionString(profile, password, candidateDb));
                    await conn.OpenAsync(ct).ConfigureAwait(false);
                    maintenanceConn = conn;
                    break;
                }
                catch when (candidateDb == "postgres")
                {
                    // Fallback to template1
                }
            }

            if (maintenanceConn is null)
                throw new InvalidOperationException("Unable to connect to PostgreSQL maintenance database ('postgres' or 'template1').");

            bool exists;
            await using (var checkCmd = maintenanceConn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT 1 FROM pg_database WHERE datname = @db LIMIT 1;";
                checkCmd.Parameters.AddWithValue("db", dbName);
                exists = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
            }

            if (mode == TargetDatabaseMode.CreateNew && exists)
                throw new InvalidOperationException($"Target database '{dbName}' already exists. Choose 'Use Existing' or 'Drop & Recreate'.");

            if (mode == TargetDatabaseMode.DropAndRecreate)
            {
                if (exists)
                {
                    await using var termCmd = maintenanceConn.CreateCommand();
                    termCmd.CommandText = "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();";
                    termCmd.Parameters.AddWithValue("db", dbName);
                    await termCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(maintenanceConn, $"DROP DATABASE IF EXISTS {quotedDb};", ct).ConfigureAwait(false);
                }

                await ExecuteNonQueryAsync(maintenanceConn, $"CREATE DATABASE {quotedDb};", ct).ConfigureAwait(false);
            }
            else if (!exists)
            {
                await ExecuteNonQueryAsync(maintenanceConn, $"CREATE DATABASE {quotedDb};", ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (maintenanceConn is not null)
                await maintenanceConn.DisposeAsync().ConfigureAwait(false);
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

        await using var conn = new NpgsqlConnection(BuildTransferConnectionString(req.SourceProfile, req.SourcePassword, req.DatabaseName));
        await conn.OpenAsync(ct).ConfigureAwait(false);

        if (req.WrapInTransaction)
            await ExecuteNonQueryAsync(conn, "BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", ct).ConfigureAwait(false);

        await using (var writer = new StreamWriter(atomicWriter.OutputStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 65536, leaveOpen: true))
        {
            await writer.WriteLineAsync($"-- db-sharper PostgreSQL Backup ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC)").ConfigureAwait(false);
            await writer.WriteLineAsync($"-- Database: {req.DatabaseName}").ConfigureAwait(false);
            await writer.WriteLineAsync("SET client_encoding = 'UTF8';").ConfigureAwait(false);
            await writer.WriteLineAsync("SET standard_conforming_strings = on;").ConfigureAwait(false);
            await writer.WriteLineAsync().ConfigureAwait(false);

            if (req.IncludeCreateDatabase)
            {
                var quotedDb = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, req.DatabaseName);
                await writer.WriteLineAsync($"-- Ensure database exists when executing against maintenance DB:").ConfigureAwait(false);
                await writer.WriteLineAsync($"-- CREATE DATABASE {quotedDb};").ConfigureAwait(false);
                await writer.WriteLineAsync().ConfigureAwait(false);
            }

            var metadata = await LoadPgSchemaMetadataAsync(conn, req.SelectedTables, ct).ConfigureAwait(false);
            if (metadata.HasProceduralObjects)
            {
                warnings.Add("Database contains triggers, functions, or extensions; built-in C# backup exports tables, sequences, indexes, constraints, and views. Use pg_dump for full procedural fidelity.");
            }

            if (req.Scope != TransferScope.DataOnly)
            {
                foreach (var ddl in metadata.SchemaDdls)
                    await writer.WriteLineAsync(ddl).ConfigureAwait(false);
                if (metadata.SchemaDdls.Count > 0)
                    await writer.WriteLineAsync().ConfigureAwait(false);

                foreach (var ddl in metadata.EnumDdls)
                    await writer.WriteLineAsync(ddl).ConfigureAwait(false);
                if (metadata.EnumDdls.Count > 0)
                    await writer.WriteLineAsync().ConfigureAwait(false);

                foreach (var seq in metadata.Sequences)
                    await writer.WriteLineAsync(seq.CreateDdl).ConfigureAwait(false);
                if (metadata.Sequences.Count > 0)
                    await writer.WriteLineAsync().ConfigureAwait(false);
            }

            int batchSize = Math.Clamp(req.InsertBatchSize, 1, 2000);
            for (int i = 0; i < metadata.Tables.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tbl = metadata.Tables[i];
                var qualifiedTable = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, tbl.Schema, tbl.Name);
                double pct = metadata.Tables.Count > 0 ? (double)i / metadata.Tables.Count * 85.0 : 50.0;
                progress?.Report(new TransferProgress("Exporting tables", $"Exporting {tbl.Schema}.{tbl.Name} ({i + 1}/{metadata.Tables.Count})...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));

                if (req.Scope != TransferScope.DataOnly)
                {
                    if (req.IncludeDropStatements)
                        await writer.WriteLineAsync($"DROP TABLE IF EXISTS {qualifiedTable} CASCADE;").ConfigureAwait(false);

                    await writer.WriteLineAsync(tbl.CreateTableDdl).ConfigureAwait(false);
                    await writer.WriteLineAsync().ConfigureAwait(false);
                }

                if (req.Scope != TransferScope.SchemaOnly && tbl.WritableColumns.Count > 0)
                {
                    var colListSql = string.Join(", ", tbl.WritableColumns.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, c.Name)));
                    var overriding = tbl.HasAlwaysIdentity ? " OVERRIDING SYSTEM VALUE" : string.Empty;
                    var insertPrefix = $"INSERT INTO {qualifiedTable} ({colListSql}){overriding} VALUES ";

                    await using var selectCmd = conn.CreateCommand();
                    selectCmd.CommandText = $"SELECT {colListSql} FROM {qualifiedTable};";
                    await using var r = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

                    var batchSb = new StringBuilder(8192);
                    int inBatch = 0;
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (inBatch == 0)
                            batchSb.Append(insertPrefix);
                        else
                            batchSb.Append(",\n");

                        batchSb.Append('(');
                        for (int c = 0; c < tbl.WritableColumns.Count; c++)
                        {
                            if (c > 0)
                                batchSb.Append(", ");
                            var val = r.IsDBNull(c) ? null : r.GetValue(c);
                            batchSb.Append(FormatPostgresLiteral(val));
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
                                progress?.Report(new TransferProgress("Exporting data", $"Exporting {tbl.Schema}.{tbl.Name}: {rowsProcessed:N0} rows...", pct, rowsProcessed, atomicWriter.UncompressedBytesWritten));
                        }
                    }

                    if (inBatch > 0)
                    {
                        batchSb.Append(';');
                        await writer.WriteLineAsync(batchSb.ToString()).ConfigureAwait(false);
                    }

                    await writer.WriteLineAsync().ConfigureAwait(false);
                }

                tablesProcessed++;
            }

            if (req.Scope != TransferScope.SchemaOnly && metadata.Sequences.Count > 0)
            {
                foreach (var seq in metadata.Sequences)
                {
                    if (seq.SetValDdl is not null)
                        await writer.WriteLineAsync(seq.SetValDdl).ConfigureAwait(false);
                }
                await writer.WriteLineAsync().ConfigureAwait(false);
            }

            if (req.Scope != TransferScope.DataOnly)
            {
                foreach (var idx in metadata.IndexDdls)
                    await writer.WriteLineAsync(idx).ConfigureAwait(false);
                if (metadata.IndexDdls.Count > 0)
                    await writer.WriteLineAsync().ConfigureAwait(false);

                foreach (var fk in metadata.ForeignKeyDdls)
                    await writer.WriteLineAsync(fk).ConfigureAwait(false);
                if (metadata.ForeignKeyDdls.Count > 0)
                    await writer.WriteLineAsync().ConfigureAwait(false);

                foreach (var view in metadata.ViewDdls)
                    await writer.WriteLineAsync(view).ConfigureAwait(false);
            }

            if (req.WrapInTransaction)
                await ExecuteNonQueryAsync(conn, "COMMIT;", ct).ConfigureAwait(false);

            await writer.FlushAsync(ct).ConfigureAwait(false);
        }
        long finalBytes = await atomicWriter.CommitAsync(ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Exported {tablesProcessed} tables, {rowsProcessed:N0} rows.", 100, rowsProcessed, finalBytes, LogLine: $"PostgreSQL built-in backup completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in PostgreSQL C# Engine",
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
        await PrepareTargetDatabaseAsync(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, req.TargetMode, ct).ConfigureAwait(false);

        await using var conn = new NpgsqlConnection(BuildTransferConnectionString(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName));
        await conn.OpenAsync(ct).ConfigureAwait(false);

        using var input = BackupFileHelper.OpenSqlInput(req.InputFilePath, format);
        await SqlScriptStreamReader.ExecuteScriptAsync(
            input.Reader,
            DatabaseEngine.PostgreSql,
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
            async (copyStmt, writeCopyLinesAsync, copyCt) =>
            {
                try
                {
                    await using var copyWriter = await conn.BeginTextImportAsync(copyStmt, copyCt).ConfigureAwait(false);
                    await writeCopyLinesAsync(copyWriter, copyCt).ConfigureAwait(false);
                    statementsExecuted++;
                }
                catch (Exception ex) when (!req.StopOnError && ex is not OperationCanceledException)
                {
                    warnings.Add($"COPY block failed: {ex.Message}");
                }
            },
            ct).ConfigureAwait(false);

        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Executed {statementsExecuted:N0} SQL statements.", 100, LogLine: $"PostgreSQL built-in restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in PostgreSQL C# Engine",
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
        long bytesStreamed = 0;

        progress?.Report(new TransferProgress("Preparing target", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}'..."));
        await PrepareTargetDatabaseAsync(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, req.TargetMode, ct).ConfigureAwait(false);

        await using var srcConn = new NpgsqlConnection(BuildTransferConnectionString(req.SourceProfile, req.SourcePassword, req.SourceDatabaseName));
        await using var dstConn = new NpgsqlConnection(BuildTransferConnectionString(req.TargetProfile, req.TargetPassword, req.TargetDatabaseName));
        await srcConn.OpenAsync(ct).ConfigureAwait(false);
        await dstConn.OpenAsync(ct).ConfigureAwait(false);

        await ExecuteNonQueryAsync(srcConn, "BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", ct).ConfigureAwait(false);

        var metadata = await LoadPgSchemaMetadataAsync(srcConn, req.SelectedTables, ct).ConfigureAwait(false);
        if (metadata.HasProceduralObjects)
        {
            warnings.Add("Source database contains triggers, functions, or extensions; built-in C# copy transfers schemas, types, sequences, tables, data (via COPY), indexes, FKs, and views. Use pg_dump/psql for procedural objects.");
        }

        if (req.Scope != TransferScope.DataOnly)
        {
            foreach (var ddl in metadata.SchemaDdls)
                await ExecuteNonQueryAsync(dstConn, ddl, ct).ConfigureAwait(false);
            foreach (var ddl in metadata.EnumDdls)
                await ExecuteNonQueryAsync(dstConn, ddl, ct).ConfigureAwait(false);
            foreach (var seq in metadata.Sequences)
                await ExecuteNonQueryAsync(dstConn, seq.CreateDdl, ct).ConfigureAwait(false);
        }

        var copyBuffer = new char[65536];
        for (int i = 0; i < metadata.Tables.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var tbl = metadata.Tables[i];
            var qualifiedTable = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, tbl.Schema, tbl.Name);
            double pct = metadata.Tables.Count > 0 ? 10.0 + (double)i / metadata.Tables.Count * 75.0 : 50.0;
            progress?.Report(new TransferProgress("Copying tables", $"Copying {tbl.Schema}.{tbl.Name} ({i + 1}/{metadata.Tables.Count})...", pct, BytesProcessed: bytesStreamed));

            if (req.Scope != TransferScope.DataOnly)
            {
                if (req.IncludeDropTableStatements)
                    await ExecuteNonQueryAsync(dstConn, $"DROP TABLE IF EXISTS {qualifiedTable} CASCADE;", ct).ConfigureAwait(false);
                await ExecuteNonQueryAsync(dstConn, tbl.CreateTableDdl, ct).ConfigureAwait(false);
            }

            if (req.Scope != TransferScope.SchemaOnly && tbl.WritableColumns.Count > 0)
            {
                var colListSql = string.Join(", ", tbl.WritableColumns.Select(c => SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, c.Name)));
                await using var exportReader = await srcConn.BeginTextExportAsync($"COPY {qualifiedTable} ({colListSql}) TO STDOUT", ct).ConfigureAwait(false);
                await using var importWriter = await dstConn.BeginTextImportAsync($"COPY {qualifiedTable} ({colListSql}) FROM STDIN", ct).ConfigureAwait(false);

                while (true)
                {
                    int read = await exportReader.ReadAsync(copyBuffer, 0, copyBuffer.Length).ConfigureAwait(false);
                    if (read <= 0)
                        break;

                    ct.ThrowIfCancellationRequested();
                    await importWriter.WriteAsync(copyBuffer, 0, read).ConfigureAwait(false);
                    bytesStreamed += read * 2L;
                }
            }

            tablesCopied++;
        }

        if (req.Scope != TransferScope.SchemaOnly)
        {
            foreach (var seq in metadata.Sequences)
            {
                if (seq.SetValDdl is not null)
                    await ExecuteNonQueryAsync(dstConn, seq.SetValDdl, ct).ConfigureAwait(false);
            }
        }

        if (req.Scope != TransferScope.DataOnly)
        {
            foreach (var idx in metadata.IndexDdls)
                await ExecuteNonQueryAsync(dstConn, idx, ct).ConfigureAwait(false);
            foreach (var fk in metadata.ForeignKeyDdls)
                await ExecuteNonQueryAsync(dstConn, fk, ct).ConfigureAwait(false);
            foreach (var view in metadata.ViewDdls)
                await ExecuteNonQueryAsync(dstConn, view, ct).ConfigureAwait(false);
        }

        await ExecuteNonQueryAsync(srcConn, "COMMIT;", ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Copied {tablesCopied} tables via COPY stream.", 100, BytesProcessed: bytesStreamed, LogLine: $"PostgreSQL built-in copy completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = "Built-in PostgreSQL C# Engine (COPY Stream)",
            Elapsed = sw.Elapsed,
            TablesProcessed = tablesCopied,
            OutputBytes = bytesStreamed,
            Warnings = warnings
        };
    }

    private sealed record PgColumnDef(string Name, string TypeSql, bool NotNull, string? DefaultExpr, char IdentityKind, char GeneratedKind);
    private sealed record PgTablePlan(string Schema, string Name, string CreateTableDdl, List<PgColumnDef> WritableColumns, bool HasAlwaysIdentity);
    private sealed record PgSequencePlan(string CreateDdl, string? SetValDdl);

    private sealed class PgSchemaMetadata
    {
        public List<string> SchemaDdls { get; } = [];
        public List<string> EnumDdls { get; } = [];
        public List<PgSequencePlan> Sequences { get; } = [];
        public List<PgTablePlan> Tables { get; } = [];
        public List<string> IndexDdls { get; } = [];
        public List<string> ForeignKeyDdls { get; } = [];
        public List<string> ViewDdls { get; } = [];
        public bool HasProceduralObjects { get; set; }
    }

    private static async Task<PgSchemaMetadata> LoadPgSchemaMetadataAsync(
        NpgsqlConnection conn,
        IReadOnlyList<TableRef>? selectedTables,
        CancellationToken ct)
    {
        var result = new PgSchemaMetadata();
        HashSet<(string Schema, string Name)>? selectedSet = selectedTables is { Count: > 0 }
            ? selectedTables.Select(t => (string.IsNullOrWhiteSpace(t.Schema) ? "public" : t.Schema, t.Name)).ToHashSet()
            : null;

        // 1. Schemas
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT nspname
                FROM pg_namespace
                WHERE nspname NOT IN ('pg_catalog', 'information_schema', 'public')
                  AND nspname NOT LIKE 'pg_toast%'
                  AND nspname NOT LIKE 'pg_temp%'
                ORDER BY nspname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var nsp = r.GetString(0);
                result.SchemaDdls.Add($"CREATE SCHEMA IF NOT EXISTS {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, nsp)};");
            }
        }

        // 2. Enums
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT n.nspname, t.typname, e.enumlabel
                FROM pg_type t
                JOIN pg_namespace n ON n.oid = t.typnamespace
                JOIN pg_enum e ON e.enumtypid = t.oid
                WHERE t.typtype = 'e'
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                ORDER BY n.nspname, t.typname, e.enumsortorder;
                """;
            var enumMap = new Dictionary<(string Schema, string Name), List<string>>();
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (r.GetString(0), r.GetString(1));
                if (!enumMap.TryGetValue(key, out var labels))
                {
                    labels = [];
                    enumMap[key] = labels;
                }
                labels.Add(SqlDialectHelper.QuoteStringLiteral(DatabaseEngine.PostgreSql, r.GetString(2)));
            }

            foreach (var (key, labels) in enumMap)
            {
                var qualified = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, key.Schema, key.Name);
                result.EnumDdls.Add($"DO $$ BEGIN CREATE TYPE {qualified} AS ENUM ({string.Join(", ", labels)}); EXCEPTION WHEN duplicate_object THEN NULL; END $$;");
            }
        }

        // 3. Sequences (if full DB)
        if (selectedSet is null)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT schemaname, sequencename, data_type, start_value, min_value, max_value, increment_by, cycle, cache_size, last_value
                FROM pg_sequences
                WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
                ORDER BY schemaname, sequencename;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var seqName = r.GetString(1);
                var dataType = r.GetString(2);
                long startVal = r.GetInt64(3);
                long minVal = r.GetInt64(4);
                long maxVal = r.GetInt64(5);
                long incBy = r.GetInt64(6);
                bool cycle = r.GetBoolean(7);
                long cache = r.GetInt64(8);
                long? lastVal = r.IsDBNull(9) ? null : r.GetInt64(9);

                var qualified = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, sName, seqName);
                var createDdl = $"CREATE SEQUENCE IF NOT EXISTS {qualified} AS {dataType} INCREMENT BY {incBy} MINVALUE {minVal} MAXVALUE {maxVal} START WITH {startVal} CACHE {cache} {(cycle ? "CYCLE" : "NO CYCLE")};";

                string? setValDdl = null;
                if (lastVal.HasValue)
                {
                    var seqLit = SqlDialectHelper.QuoteStringLiteral(DatabaseEngine.PostgreSql, qualified);
                    setValDdl = $"SELECT pg_catalog.setval({seqLit}, {lastVal.Value}, true);";
                }
                else
                {
                    var seqLit = SqlDialectHelper.QuoteStringLiteral(DatabaseEngine.PostgreSql, qualified);
                    setValDdl = $"SELECT pg_catalog.setval({seqLit}, {startVal}, false);";
                }

                result.Sequences.Add(new PgSequencePlan(createDdl, setValDdl));
            }
        }

        // 4. Tables & columns
        var tableOids = new List<(uint Oid, string Schema, string Name)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT c.oid, n.nspname, c.relname
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg_toast%'
                ORDER BY n.nspname, c.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(1);
                var tName = r.GetString(2);
                if (selectedSet is null || selectedSet.Contains((sName, tName)))
                    tableOids.Add((Convert.ToUInt32(r.GetValue(0)), sName, tName));
            }
        }

        foreach (var (oid, sName, tName) in tableOids)
        {
            var cols = new List<PgColumnDef>();
            await using (var colCmd = conn.CreateCommand())
            {
                colCmd.CommandText = """
                    SELECT
                        a.attname,
                        pg_catalog.format_type(a.atttypid, a.atttypmod) AS type_sql,
                        a.attnotnull,
                        pg_catalog.pg_get_expr(ad.adbin, ad.adrelid) AS default_expr,
                        a.attidentity::text,
                        a.attgenerated::text
                    FROM pg_catalog.pg_attribute a
                    LEFT JOIN pg_catalog.pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum
                    WHERE a.attrelid = @oid
                      AND a.attnum > 0
                      AND NOT a.attisdropped
                    ORDER BY a.attnum;
                    """;
                colCmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid });
                await using var r = await colCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    var identityStr = r.IsDBNull(4) ? "" : r.GetString(4);
                    var generatedStr = r.IsDBNull(5) ? "" : r.GetString(5);
                    cols.Add(new PgColumnDef(
                        r.GetString(0),
                        r.GetString(1),
                        r.GetBoolean(2),
                        r.IsDBNull(3) ? null : r.GetString(3),
                        identityStr.Length > 0 ? identityStr[0] : '\0',
                        generatedStr.Length > 0 ? generatedStr[0] : '\0'));
                }
            }

            var inlineConstraints = new List<string>();
            await using (var conCmd = conn.CreateCommand())
            {
                conCmd.CommandText = """
                    SELECT conname, contype::text, pg_catalog.pg_get_constraintdef(oid, true)
                    FROM pg_catalog.pg_constraint
                    WHERE conrelid = @oid
                      AND contype IN ('p', 'u', 'c')
                    ORDER BY CASE contype WHEN 'p' THEN 1 WHEN 'u' THEN 2 ELSE 3 END, conname;
                    """;
                conCmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid });
                await using var r = await conCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    var conName = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, r.GetString(0));
                    var conDef = r.GetString(2);
                    inlineConstraints.Add($"CONSTRAINT {conName} {conDef}");
                }
            }

            var ddlSb = new StringBuilder();
            var qualifiedTable = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, sName, tName);
            ddlSb.AppendLine($"CREATE TABLE IF NOT EXISTS {qualifiedTable} (");

            var bodyLines = new List<string>();
            foreach (var col in cols)
            {
                var colSb = new StringBuilder();
                colSb.Append("    ");
                colSb.Append(SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, col.Name));
                colSb.Append(' ');
                colSb.Append(col.TypeSql);

                if (col.GeneratedKind == 's' && !string.IsNullOrWhiteSpace(col.DefaultExpr))
                {
                    colSb.Append($" GENERATED ALWAYS AS ({col.DefaultExpr}) STORED");
                }
                else if (col.IdentityKind == 'a')
                {
                    colSb.Append(" GENERATED ALWAYS AS IDENTITY");
                }
                else if (col.IdentityKind == 'd')
                {
                    colSb.Append(" GENERATED BY DEFAULT AS IDENTITY");
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(col.DefaultExpr))
                        colSb.Append($" DEFAULT {col.DefaultExpr}");
                    if (col.NotNull)
                        colSb.Append(" NOT NULL");
                }

                bodyLines.Add(colSb.ToString());
            }

            foreach (var con in inlineConstraints)
                bodyLines.Add($"    {con}");

            ddlSb.AppendLine(string.Join(",\n", bodyLines));
            ddlSb.Append(");");

            var writableCols = cols.Where(c => c.GeneratedKind == '\0').ToList();
            bool hasAlwaysIdentity = writableCols.Any(c => c.IdentityKind == 'a');
            result.Tables.Add(new PgTablePlan(sName, tName, ddlSb.ToString(), writableCols, hasAlwaysIdentity));
        }

        // 5. Secondary Indexes (excluding constraint-backed indexes)
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ns.nspname, t.relname, pg_catalog.pg_get_indexdef(ix.indexrelid)
                FROM pg_catalog.pg_index ix
                JOIN pg_catalog.pg_class t ON t.oid = ix.indrelid
                JOIN pg_catalog.pg_namespace ns ON ns.oid = t.relnamespace
                LEFT JOIN pg_catalog.pg_constraint c ON c.conindid = ix.indexrelid
                WHERE c.oid IS NULL
                  AND ns.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND ns.nspname NOT LIKE 'pg_toast%'
                ORDER BY ns.nspname, t.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (selectedSet is null || selectedSet.Contains((r.GetString(0), r.GetString(1))))
                    result.IndexDdls.Add($"{r.GetString(2).TrimEnd(';')};");
            }
        }

        // 6. Foreign Keys
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ns.nspname, t.relname, c.conname, pg_catalog.pg_get_constraintdef(c.oid, true)
                FROM pg_catalog.pg_constraint c
                JOIN pg_catalog.pg_class t ON t.oid = c.conrelid
                JOIN pg_catalog.pg_namespace ns ON ns.oid = t.relnamespace
                WHERE c.contype = 'f'
                  AND ns.nspname NOT IN ('pg_catalog', 'information_schema')
                ORDER BY ns.nspname, t.relname, c.conname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var tName = r.GetString(1);
                if (selectedSet is null || selectedSet.Contains((sName, tName)))
                {
                    var qualified = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, sName, tName);
                    var conName = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, r.GetString(2));
                    result.ForeignKeyDdls.Add($"ALTER TABLE {qualified} ADD CONSTRAINT {conName} {r.GetString(3)};");
                }
            }
        }

        // 7. Views (full DB only)
        if (selectedSet is null)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT n.nspname, c.relname, pg_catalog.pg_get_viewdef(c.oid, true)
                FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'v'
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                ORDER BY n.nspname, c.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var qualified = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, r.GetString(0), r.GetString(1));
                var viewDef = r.GetString(2).TrimEnd(';', ' ', '\r', '\n');
                result.ViewDdls.Add($"CREATE OR REPLACE VIEW {qualified} AS\n{viewDef};");
            }
        }

        // 8. Advisory check for procedural objects / extensions
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT
                    EXISTS (
                        SELECT 1 FROM pg_trigger tg
                        JOIN pg_class c ON c.oid = tg.tgrelid
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE NOT tg.tgisinternal AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                    )
                    OR EXISTS (
                        SELECT 1 FROM pg_proc p
                        JOIN pg_namespace n ON n.oid = p.pronamespace
                        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                    )
                    OR EXISTS (
                        SELECT 1 FROM pg_extension WHERE extname <> 'plpgsql'
                    );
                """;
            result.HasProceduralObjects = Convert.ToBoolean(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        catch
        {
            // Ignore metadata inspection failure.
        }

        return result;
    }

    private static string FormatPostgresLiteral(object? value)
    {
        if (value is null || value is DBNull)
            return "NULL";

        if (value is Array arr && value is not byte[])
        {
            var elements = new List<string>(arr.Length);
            foreach (var item in arr)
                elements.Add(FormatPostgresLiteral(item));
            return elements.Count == 0 ? "'{}'" : $"ARRAY[{string.Join(", ", elements)}]";
        }

        return SqlDialectHelper.FormatLiteral(DatabaseEngine.PostgreSql, value);
    }

    private static async Task ExecuteNonQueryAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
