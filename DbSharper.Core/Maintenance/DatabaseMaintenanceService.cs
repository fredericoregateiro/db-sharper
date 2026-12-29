using System.Diagnostics;
using System.Globalization;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using DbSharper.Core.Ssh;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace DbSharper.Core.Maintenance;

public sealed class DatabaseMaintenanceService
{
    public async Task<DatabaseMaintenanceResult> ExecuteAsync(
        DatabaseMaintenanceRequest request,
        IProgress<MaintenanceProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var previewSql = DatabaseMaintenanceCatalog.BuildPreviewSql(request);
        var engine = request.ResolvedEngine;

        try
        {
            return engine switch
            {
                DatabaseEngine.Sqlite => await ExecuteSqliteAsync(request, previewSql, progress, sw, ct).ConfigureAwait(false),
                DatabaseEngine.PostgreSql => await ExecutePostgresAsync(request, previewSql, progress, sw, ct).ConfigureAwait(false),
                DatabaseEngine.MySql or DatabaseEngine.MariaDb => await ExecuteMySqlAsync(request, engine, previewSql, progress, sw, ct).ConfigureAwait(false),
                _ => throw new NotSupportedException($"Database engine '{engine}' is not supported for maintenance.")
            };
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new DatabaseMaintenanceResult
            {
                Outcome = MaintenanceOutcome.Cancelled,
                Summary = $"{request.Operation.DisplayName} was cancelled.",
                ExecutedSql = previewSql,
                Elapsed = sw.Elapsed
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DatabaseMaintenanceResult
            {
                Outcome = MaintenanceOutcome.Failed,
                Summary = $"{request.Operation.DisplayName} failed: {ex.Message}",
                ExecutedSql = previewSql,
                Elapsed = sw.Elapsed,
                ErrorMessage = ex.Message
            };
        }
    }

    private static async Task<DatabaseMaintenanceResult> ExecuteSqliteAsync(
        DatabaseMaintenanceRequest request,
        string sql,
        IProgress<MaintenanceProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var filePath = request.Profile.FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("SQLite database file path is required.");
        if (!File.Exists(filePath))
            throw new FileNotFoundException("SQLite database file not found.", filePath);

        var op = request.Operation;
        long? sizeBefore = op.Kind == MaintenanceOperationKind.SqliteVacuum
            ? new FileInfo(filePath).Length
            : null;

        progress?.Report(new MaintenanceProgress(
            op.DisplayName,
            $"Running {op.DisplayName} on {Path.GetFileName(filePath)}...",
            IsIndeterminate: true,
            LogLine: sql));

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false,
            DefaultTimeout = 0,
            Mode = op.Safety == MaintenanceSafety.ReadOnly
                ? SqliteOpenMode.ReadOnly
                : SqliteOpenMode.ReadWrite
        }.ConnectionString;

        var columns = new List<string>();
        var rows = new List<IReadOnlyList<string>>();

        await using (var conn = new SqliteConnection(connStr))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);

            await using (var busyCmd = conn.CreateCommand())
            {
                busyCmd.CommandTimeout = 0;
                busyCmd.CommandText = "PRAGMA busy_timeout = 5000;";
                await busyCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 0;
            cmd.CommandText = sql;

            switch (op.Kind)
            {
                case MaintenanceOperationKind.SqliteIntegrityCheck:
                case MaintenanceOperationKind.SqliteQuickCheck:
                {
                    columns.Add("result");
                    await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var val = reader.IsDBNull(0) ? string.Empty : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                        rows.Add([val]);
                    }
                    break;
                }

                case MaintenanceOperationKind.SqliteForeignKeyCheck:
                {
                    columns.AddRange(["table", "rowid", "parent", "fkid"]);
                    await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var row = new string[4];
                        for (int i = 0; i < 4; i++)
                        {
                            row[i] = i < reader.FieldCount && !reader.IsDBNull(i)
                                ? Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty
                                : string.Empty;
                        }
                        rows.Add(row);
                    }
                    break;
                }

                default:
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    break;
            }
        }

        sw.Stop();

        switch (op.Kind)
        {
            case MaintenanceOperationKind.SqliteIntegrityCheck:
            case MaintenanceOperationKind.SqliteQuickCheck:
            {
                bool isOk = rows.Count == 1 && string.Equals(rows[0][0].Trim(), "ok", StringComparison.OrdinalIgnoreCase);
                return new DatabaseMaintenanceResult
                {
                    Outcome = isOk ? MaintenanceOutcome.Healthy : MaintenanceOutcome.IssuesFound,
                    Summary = isOk
                        ? $"{op.DisplayName} passed (ok)."
                        : $"{op.DisplayName} reported {rows.Count} issue(s).",
                    ExecutedSql = sql,
                    Elapsed = sw.Elapsed,
                    Columns = columns,
                    Rows = rows
                };
            }

            case MaintenanceOperationKind.SqliteForeignKeyCheck:
            {
                bool isOk = rows.Count == 0;
                return new DatabaseMaintenanceResult
                {
                    Outcome = isOk ? MaintenanceOutcome.Healthy : MaintenanceOutcome.IssuesFound,
                    Summary = isOk
                        ? "Foreign Key Check passed (0 violations)."
                        : $"Foreign Key Check found {rows.Count} violation(s).",
                    ExecutedSql = sql,
                    Elapsed = sw.Elapsed,
                    Columns = columns,
                    Rows = rows,
                    LogLines = isOk ? ["No foreign key constraint violations found."] : []
                };
            }

            case MaintenanceOperationKind.SqliteVacuum:
            {
                long sizeAfter = new FileInfo(filePath).Length;
                var deltaText = sizeBefore.HasValue
                    ? DatabaseMaintenanceCatalog.FormatSizeDelta(sizeBefore.Value, sizeAfter)
                    : DatabaseMaintenanceCatalog.FormatBytes(sizeAfter);
                return new DatabaseMaintenanceResult
                {
                    Outcome = MaintenanceOutcome.Healthy,
                    Summary = $"Vacuum completed: {deltaText}.",
                    ExecutedSql = sql,
                    Elapsed = sw.Elapsed,
                    SizeBeforeBytes = sizeBefore,
                    SizeAfterBytes = sizeAfter,
                    LogLines = [$"File size: {deltaText}", $"Completed in {sw.Elapsed.TotalMilliseconds:0.#} ms."]
                };
            }

            case MaintenanceOperationKind.SqliteAnalyze:
            case MaintenanceOperationKind.SqliteReindex:
                return new DatabaseMaintenanceResult
                {
                    Outcome = MaintenanceOutcome.Healthy,
                    Summary = $"{op.DisplayName} completed in {sw.Elapsed.TotalMilliseconds:0.#} ms.",
                    ExecutedSql = sql,
                    Elapsed = sw.Elapsed,
                    ShouldRefreshSchema = true,
                    LogLines = [$"{op.DisplayName} finished successfully."]
                };

            default:
                throw new NotSupportedException($"Unsupported SQLite maintenance operation: {op.Kind}");
        }
    }

    private static async Task<DatabaseMaintenanceResult> ExecutePostgresAsync(
        DatabaseMaintenanceRequest request,
        string sql,
        IProgress<MaintenanceProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var op = request.Operation;
        var dbName = !string.IsNullOrWhiteSpace(request.DatabaseName)
            ? request.DatabaseName.Trim()
            : (!string.IsNullOrWhiteSpace(request.Profile.Database) ? request.Profile.Database.Trim() : "postgres");

        progress?.Report(new MaintenanceProgress(
            op.DisplayName,
            $"Running {op.DisplayName} on '{dbName}'...",
            IsIndeterminate: true,
            LogLine: sql));

        var secrets = request.ResolveSecrets();
        await using var tunnel = await SshTunnelManager.OpenIfEnabledAsync(request.Profile, secrets, ct).ConfigureAwait(false);
        var effectiveProfile = tunnel?.CreateTunneledProfile(request.Profile) ?? request.Profile;
        var connStr = PostgresProvider.BuildConnectionString(effectiveProfile, secrets.DatabasePassword, dbName);
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        if (op.Kind == MaintenanceOperationKind.PostgresHealthCheck)
            return await ExecutePostgresHealthCheckAsync(conn, request, sql, sw, ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 0;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        sw.Stop();

        return new DatabaseMaintenanceResult
        {
            Outcome = MaintenanceOutcome.Healthy,
            Summary = $"{op.DisplayName} completed in {sw.Elapsed.TotalMilliseconds:0.#} ms.",
            ExecutedSql = sql,
            Elapsed = sw.Elapsed,
            ShouldRefreshSchema = op.Kind is MaintenanceOperationKind.PostgresVacuumAnalyze
                or MaintenanceOperationKind.PostgresAnalyze
                or MaintenanceOperationKind.PostgresReindex,
            LogLines = [$"{op.DisplayName} finished on '{dbName}'."]
        };
    }

    private static async Task<DatabaseMaintenanceResult> ExecutePostgresHealthCheckAsync(
        NpgsqlConnection conn,
        DatabaseMaintenanceRequest request,
        string previewSql,
        Stopwatch sw,
        CancellationToken ct)
    {
        bool isTableScope = request.Operation.Scope == MaintenanceTargetScope.Table
            && !string.IsNullOrWhiteSpace(request.TableName);
        var schemaFilter = string.IsNullOrWhiteSpace(request.SchemaName) ? "public" : request.SchemaName.Trim();

        var invalidIndexes = new List<string>();
        await using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandTimeout = 0;
            idxCmd.CommandText = isTableScope
                ? """
                  SELECT n.nspname, c.relname, i.relname
                  FROM pg_catalog.pg_index ix
                  JOIN pg_catalog.pg_class c ON c.oid = ix.indrelid
                  JOIN pg_catalog.pg_class i ON i.oid = ix.indexrelid
                  JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                  WHERE NOT ix.indisvalid
                    AND n.nspname = @schema
                    AND c.relname = @table
                  ORDER BY n.nspname, c.relname, i.relname;
                  """
                : """
                  SELECT n.nspname, c.relname, i.relname
                  FROM pg_catalog.pg_index ix
                  JOIN pg_catalog.pg_class c ON c.oid = ix.indrelid
                  JOIN pg_catalog.pg_class i ON i.oid = ix.indexrelid
                  JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                  WHERE NOT ix.indisvalid
                    AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  ORDER BY n.nspname, c.relname, i.relname;
                  """;

            if (isTableScope)
            {
                idxCmd.Parameters.AddWithValue("schema", schemaFilter);
                idxCmd.Parameters.AddWithValue("table", request.TableName!.Trim());
            }

            await using var r = await idxCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                invalidIndexes.Add($"{r.GetString(0)}.{r.GetString(1)} -> invalid index {r.GetString(2)}");
            }
        }

        var columns = new[]
        {
            "schema", "table", "live_rows", "dead_rows", "dead_%", "total_size", "last_vacuum", "last_analyze"
        };
        var rows = new List<IReadOnlyList<string>>();
        bool hasHighBloat = false;

        await using (var statCmd = conn.CreateCommand())
        {
            statCmd.CommandTimeout = 0;
            statCmd.CommandText = isTableScope
                ? """
                  SELECT
                      schemaname,
                      relname,
                      n_live_tup,
                      n_dead_tup,
                      ROUND(CASE WHEN (n_live_tup + n_dead_tup) > 0
                                 THEN (n_dead_tup::numeric * 100.0) / (n_live_tup + n_dead_tup)
                                 ELSE 0 END, 1) AS dead_pct,
                      pg_size_pretty(pg_total_relation_size(relid)) AS total_size,
                      COALESCE(to_char(GREATEST(last_vacuum, last_autovacuum) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), 'never') AS last_vac,
                      COALESCE(to_char(GREATEST(last_analyze, last_autoanalyze) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), 'never') AS last_ana
                  FROM pg_catalog.pg_stat_user_tables
                  WHERE schemaname = @schema AND relname = @table
                  ORDER BY n_dead_tup DESC, schemaname, relname;
                  """
                : """
                  SELECT
                      schemaname,
                      relname,
                      n_live_tup,
                      n_dead_tup,
                      ROUND(CASE WHEN (n_live_tup + n_dead_tup) > 0
                                 THEN (n_dead_tup::numeric * 100.0) / (n_live_tup + n_dead_tup)
                                 ELSE 0 END, 1) AS dead_pct,
                      pg_size_pretty(pg_total_relation_size(relid)) AS total_size,
                      COALESCE(to_char(GREATEST(last_vacuum, last_autovacuum) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), 'never') AS last_vac,
                      COALESCE(to_char(GREATEST(last_analyze, last_autoanalyze) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), 'never') AS last_ana
                  FROM pg_catalog.pg_stat_user_tables
                  ORDER BY n_dead_tup DESC, schemaname, relname
                  LIMIT 200;
                  """;

            if (isTableScope)
            {
                statCmd.Parameters.AddWithValue("schema", schemaFilter);
                statCmd.Parameters.AddWithValue("table", request.TableName!.Trim());
            }

            await using var r = await statCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                long liveRows = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                long deadRows = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                decimal deadPct = r.IsDBNull(4) ? 0m : r.GetDecimal(4);
                if (deadRows >= 1000 && deadPct >= 20.0m)
                    hasHighBloat = true;

                rows.Add(
                [
                    r.IsDBNull(0) ? string.Empty : r.GetString(0),
                    r.IsDBNull(1) ? string.Empty : r.GetString(1),
                    liveRows.ToString(CultureInfo.InvariantCulture),
                    deadRows.ToString(CultureInfo.InvariantCulture),
                    deadPct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    r.IsDBNull(5) ? string.Empty : r.GetString(5),
                    r.IsDBNull(6) ? "never" : r.GetString(6),
                    r.IsDBNull(7) ? "never" : r.GetString(7)
                ]);
            }
        }

        sw.Stop();

        var logs = new List<string>();
        if (invalidIndexes.Count > 0)
        {
            logs.Add($"Invalid indexes found ({invalidIndexes.Count}):");
            logs.AddRange(invalidIndexes.Select(x => $"  - {x}"));
        }
        else
        {
            logs.Add("Invalid indexes: 0");
        }

        if (hasHighBloat)
            logs.Add("High dead-tuple ratio detected (>= 20% with >= 1,000 dead rows). Consider running Vacuum Analyze.");

        MaintenanceOutcome outcome;
        string summary;
        if (invalidIndexes.Count > 0)
        {
            outcome = MaintenanceOutcome.IssuesFound;
            summary = $"Found {invalidIndexes.Count} invalid index(es). Consider running Reindex.";
        }
        else if (hasHighBloat)
        {
            outcome = MaintenanceOutcome.Warning;
            summary = $"No invalid indexes, but high dead-tuple bloat detected across {rows.Count} table(s).";
        }
        else
        {
            outcome = MaintenanceOutcome.Healthy;
            summary = $"Health check passed ({rows.Count} table(s) inspected, 0 invalid indexes).";
        }

        return new DatabaseMaintenanceResult
        {
            Outcome = outcome,
            Summary = summary,
            ExecutedSql = previewSql,
            Elapsed = sw.Elapsed,
            Columns = columns,
            Rows = rows,
            LogLines = logs
        };
    }

    private static async Task<DatabaseMaintenanceResult> ExecuteMySqlAsync(
        DatabaseMaintenanceRequest request,
        DatabaseEngine engine,
        string previewSql,
        IProgress<MaintenanceProgress>? progress,
        Stopwatch sw,
        CancellationToken ct)
    {
        var op = request.Operation;
        var dbName = !string.IsNullOrWhiteSpace(request.DatabaseName)
            ? request.DatabaseName.Trim()
            : request.Profile.Database.Trim();

        if (string.IsNullOrWhiteSpace(dbName))
            throw new InvalidOperationException("A target database must be selected before running MySQL/MariaDB maintenance.");

        var secrets = request.ResolveSecrets();
        await using var tunnel = await SshTunnelManager.OpenIfEnabledAsync(request.Profile, secrets, ct).ConfigureAwait(false);
        var effectiveProfile = tunnel?.CreateTunneledProfile(request.Profile) ?? request.Profile;
        var connStr = MySqlProvider.BuildConnectionString(effectiveProfile, secrets.DatabasePassword, dbName);
        await using var conn = new MySqlConnection(connStr);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var verb = op.Kind switch
        {
            MaintenanceOperationKind.MySqlCheckTables => "CHECK TABLE",
            MaintenanceOperationKind.MySqlAnalyzeTables => "ANALYZE TABLE",
            MaintenanceOperationKind.MySqlOptimizeTables => "OPTIMIZE TABLE",
            MaintenanceOperationKind.MySqlRepairTable => "REPAIR TABLE",
            _ => throw new NotSupportedException($"Unsupported MySQL/MariaDB maintenance operation: {op.Kind}")
        };

        var targetTables = new List<string>();
        if (op.Scope == MaintenanceTargetScope.Table && !string.IsNullOrWhiteSpace(request.TableName))
        {
            targetTables.Add(request.TableName.Trim());
        }
        else
        {
            progress?.Report(new MaintenanceProgress(op.DisplayName, $"Listing tables in '{dbName}'...", IsIndeterminate: true));
            await using var listCmd = conn.CreateCommand();
            listCmd.CommandTimeout = 0;
            listCmd.CommandText = """
                SELECT TABLE_NAME
                FROM information_schema.TABLES
                WHERE TABLE_SCHEMA = @db
                  AND TABLE_TYPE = 'BASE TABLE'
                ORDER BY TABLE_NAME;
                """;
            listCmd.Parameters.AddWithValue("@db", dbName);

            await using var r = await listCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!r.IsDBNull(0))
                    targetTables.Add(r.GetString(0));
            }
        }

        if (targetTables.Count == 0)
        {
            sw.Stop();
            return new DatabaseMaintenanceResult
            {
                Outcome = MaintenanceOutcome.Healthy,
                Summary = $"No base tables found in database '{dbName}'.",
                ExecutedSql = previewSql,
                Elapsed = sw.Elapsed,
                LogLines = [$"Database '{dbName}' contains no base tables."]
            };
        }

        var schemaForQualify = !string.IsNullOrWhiteSpace(request.SchemaName) ? request.SchemaName.Trim() : dbName;
        var columns = new[] { "Table", "Op", "Msg_type", "Msg_text" };
        var rows = new List<IReadOnlyList<string>>();
        bool hasErrors = false;
        bool hasWarnings = false;

        for (int i = 0; i < targetTables.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var tbl = targetTables[i];
            var qualified = SqlDialectHelper.QualifyTable(engine, schemaForQualify, tbl);
            var stmt = $"{verb} {qualified};";

            double pct = (i + 1) * 100.0 / targetTables.Count;
            progress?.Report(new MaintenanceProgress(
                op.DisplayName,
                $"({i + 1}/{targetTables.Count}) {tbl}",
                Percent: pct,
                IsIndeterminate: targetTables.Count == 1,
                LogLine: stmt));

            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 0;
            cmd.CommandText = stmt;

            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var colTable = reader.FieldCount > 0 && !reader.IsDBNull(0) ? Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
                var colOp = reader.FieldCount > 1 && !reader.IsDBNull(1) ? Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
                var colType = reader.FieldCount > 2 && !reader.IsDBNull(2) ? Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
                var colText = reader.FieldCount > 3 && !reader.IsDBNull(3) ? Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;

                rows.Add([colTable, colOp, colType, colText]);

                if (colType.Equals("error", StringComparison.OrdinalIgnoreCase)
                    || colText.Contains("corrupt", StringComparison.OrdinalIgnoreCase))
                {
                    hasErrors = true;
                }
                else if (colType.Equals("warning", StringComparison.OrdinalIgnoreCase)
                    || (op.Kind == MaintenanceOperationKind.MySqlRepairTable
                        && colType.Equals("note", StringComparison.OrdinalIgnoreCase)
                        && colText.Contains("doesn't support repair", StringComparison.OrdinalIgnoreCase)))
                {
                    hasWarnings = true;
                }
            }
        }

        sw.Stop();

        var outcome = hasErrors
            ? MaintenanceOutcome.IssuesFound
            : hasWarnings
                ? MaintenanceOutcome.Warning
                : MaintenanceOutcome.Healthy;

        var summary = outcome switch
        {
            MaintenanceOutcome.IssuesFound => $"{op.DisplayName} reported errors/corruption across {targetTables.Count} table(s).",
            MaintenanceOutcome.Warning => $"{op.DisplayName} completed with warnings across {targetTables.Count} table(s).",
            _ => $"{op.DisplayName} completed cleanly across {targetTables.Count} table(s)."
        };

        return new DatabaseMaintenanceResult
        {
            Outcome = outcome,
            Summary = summary,
            ExecutedSql = targetTables.Count == 1
                ? $"{verb} {SqlDialectHelper.QualifyTable(engine, schemaForQualify, targetTables[0])};"
                : previewSql,
            Elapsed = sw.Elapsed,
            Columns = columns,
            Rows = rows,
            ShouldRefreshSchema = op.Kind is MaintenanceOperationKind.MySqlAnalyzeTables or MaintenanceOperationKind.MySqlOptimizeTables
        };
    }
}
