using System.Globalization;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;

namespace DbSharper.Core.Maintenance;

public static class DatabaseMaintenanceCatalog
{
    public static IReadOnlyList<MaintenanceOperationDescriptor> GetOperations(
        DatabaseEngine engine,
        MaintenanceTargetScope scope)
    {
        return (engine, scope) switch
        {
            (DatabaseEngine.Sqlite, MaintenanceTargetScope.Database) =>
            [
                new(MaintenanceOperationKind.SqliteIntegrityCheck, engine, scope,
                    "Integrity Check",
                    "Checks database pages, indexes, and constraints for corruption (PRAGMA integrity_check).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.SqliteQuickCheck, engine, scope,
                    "Quick Check",
                    "Fast integrity check skipping index cross-checks (PRAGMA quick_check).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.SqliteForeignKeyCheck, engine, scope,
                    "Foreign Key Check",
                    "Verifies foreign key constraints across all tables (PRAGMA foreign_key_check).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.SqliteVacuum, engine, scope,
                    "Vacuum",
                    "Rebuilds the database file to reclaim free space and defragment pages (VACUUM).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.SqliteAnalyze, engine, scope,
                    "Analyze",
                    "Updates query planner statistics (ANALYZE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.SqliteReindex, engine, scope,
                    "Reindex",
                    "Rebuilds all indexes in the database (REINDEX).",
                    MaintenanceSafety.Write)
            ],

            (DatabaseEngine.Sqlite, MaintenanceTargetScope.Table) =>
            [
                new(MaintenanceOperationKind.SqliteForeignKeyCheck, engine, scope,
                    "Foreign Key Check",
                    "Verifies foreign key constraints for this table (PRAGMA foreign_key_check).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.SqliteAnalyze, engine, scope,
                    "Analyze Table",
                    "Updates query planner statistics for this table (ANALYZE).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.SqliteReindex, engine, scope,
                    "Reindex Table",
                    "Rebuilds all indexes on this table (REINDEX).",
                    MaintenanceSafety.Write)
            ],

            (DatabaseEngine.PostgreSql, MaintenanceTargetScope.Database) =>
            [
                new(MaintenanceOperationKind.PostgresHealthCheck, engine, scope,
                    "Health & Bloat Check",
                    "Checks invalid indexes (pg_index) and dead-tuple bloat / vacuum history (pg_stat_user_tables).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.PostgresVacuum, engine, scope,
                    "Vacuum",
                    "Reclaims dead tuple storage without blocking reads/writes (VACUUM).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.PostgresVacuumAnalyze, engine, scope,
                    "Vacuum Analyze",
                    "Reclaims dead tuples and refreshes planner statistics (VACUUM ANALYZE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.PostgresAnalyze, engine, scope,
                    "Analyze",
                    "Refreshes query planner statistics for all tables (ANALYZE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.PostgresVacuumFull, engine, scope,
                    "Vacuum Full",
                    "Rewrites all tables to shrink disk size. Acquires exclusive locks (VACUUM FULL).",
                    MaintenanceSafety.HeavyConfirmation,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.PostgresReindex, engine, scope,
                    "Reindex Database",
                    "Rebuilds all indexes in the database (REINDEX DATABASE).",
                    MaintenanceSafety.HeavyConfirmation)
            ],

            (DatabaseEngine.PostgreSql, MaintenanceTargetScope.Table) =>
            [
                new(MaintenanceOperationKind.PostgresHealthCheck, engine, scope,
                    "Table Health & Bloat",
                    "Checks invalid indexes and live/dead tuple bloat for this table.",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.PostgresVacuum, engine, scope,
                    "Vacuum",
                    "Reclaims dead tuple storage on this table without blocking reads/writes (VACUUM).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.PostgresVacuumAnalyze, engine, scope,
                    "Vacuum Analyze",
                    "Reclaims dead tuples and refreshes planner statistics for this table (VACUUM ANALYZE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.PostgresAnalyze, engine, scope,
                    "Analyze",
                    "Refreshes query planner statistics for this table (ANALYZE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.PostgresVacuumFull, engine, scope,
                    "Vacuum Full",
                    "Rewrites this table to shrink disk size. Acquires an exclusive lock (VACUUM FULL).",
                    MaintenanceSafety.HeavyConfirmation,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.PostgresReindex, engine, scope,
                    "Reindex Table",
                    "Rebuilds all indexes on this table (REINDEX TABLE).",
                    MaintenanceSafety.HeavyConfirmation)
            ],

            (DatabaseEngine.MySql or DatabaseEngine.MariaDb, MaintenanceTargetScope.Database) =>
            [
                new(MaintenanceOperationKind.MySqlCheckTables, engine, scope,
                    "Check All Tables",
                    "Verifies integrity of all base tables in the database (CHECK TABLE).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.MySqlAnalyzeTables, engine, scope,
                    "Analyze All Tables",
                    "Updates index cardinality and optimizer statistics for all tables (ANALYZE TABLE).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.MySqlOptimizeTables, engine, scope,
                    "Optimize All Tables",
                    "Defragments and reclaims unused space across all base tables (OPTIMIZE TABLE).",
                    MaintenanceSafety.HeavyConfirmation)
            ],

            (DatabaseEngine.MySql or DatabaseEngine.MariaDb, MaintenanceTargetScope.Table) =>
            [
                new(MaintenanceOperationKind.MySqlCheckTables, engine, scope,
                    "Check Table",
                    "Verifies integrity of this table and its indexes (CHECK TABLE).",
                    MaintenanceSafety.ReadOnly),
                new(MaintenanceOperationKind.MySqlAnalyzeTables, engine, scope,
                    "Analyze Table",
                    "Updates index cardinality and optimizer statistics for this table (ANALYZE TABLE).",
                    MaintenanceSafety.Write,
                    StartsNewGroup: true),
                new(MaintenanceOperationKind.MySqlOptimizeTables, engine, scope,
                    "Optimize Table",
                    "Defragments and reclaims unused space for this table (OPTIMIZE TABLE).",
                    MaintenanceSafety.Write),
                new(MaintenanceOperationKind.MySqlRepairTable, engine, scope,
                    "Repair Table",
                    "Repairs corrupted MyISAM/Aria/Archive tables (InnoDB reports repair unsupported).",
                    MaintenanceSafety.HeavyConfirmation,
                    StartsNewGroup: true)
            ],

            _ => []
        };
    }

    public static string BuildPreviewSql(DatabaseMaintenanceRequest request)
    {
        var op = request.Operation;
        var engine = request.EffectiveEngine != default ? request.EffectiveEngine : op.Engine;
        bool isTableScope = op.Scope == MaintenanceTargetScope.Table && !string.IsNullOrWhiteSpace(request.TableName);

        switch (op.Kind)
        {
            case MaintenanceOperationKind.SqliteIntegrityCheck:
                return "PRAGMA integrity_check;";

            case MaintenanceOperationKind.SqliteQuickCheck:
                return "PRAGMA quick_check;";

            case MaintenanceOperationKind.SqliteForeignKeyCheck:
                return isTableScope
                    ? $"PRAGMA foreign_key_check({SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, request.TableName!)});"
                    : "PRAGMA foreign_key_check;";

            case MaintenanceOperationKind.SqliteVacuum:
                return "VACUUM;";

            case MaintenanceOperationKind.SqliteAnalyze:
                return isTableScope
                    ? $"ANALYZE {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, request.TableName!)};"
                    : "ANALYZE;";

            case MaintenanceOperationKind.SqliteReindex:
                return isTableScope
                    ? $"REINDEX {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, request.TableName!)};"
                    : "REINDEX;";

            case MaintenanceOperationKind.PostgresHealthCheck:
                return isTableScope
                    ? $"-- Invalid indexes (pg_index) & bloat stats (pg_stat_user_tables) for {QualifyPostgresTarget(request)}"
                    : "-- Invalid indexes (pg_index) & dead-tuple bloat (pg_stat_user_tables)";

            case MaintenanceOperationKind.PostgresVacuum:
                return isTableScope
                    ? $"VACUUM {QualifyPostgresTarget(request)};"
                    : "VACUUM;";

            case MaintenanceOperationKind.PostgresVacuumAnalyze:
                return isTableScope
                    ? $"VACUUM ANALYZE {QualifyPostgresTarget(request)};"
                    : "VACUUM ANALYZE;";

            case MaintenanceOperationKind.PostgresVacuumFull:
                return isTableScope
                    ? $"VACUUM FULL {QualifyPostgresTarget(request)};"
                    : "VACUUM FULL;";

            case MaintenanceOperationKind.PostgresAnalyze:
                return isTableScope
                    ? $"ANALYZE {QualifyPostgresTarget(request)};"
                    : "ANALYZE;";

            case MaintenanceOperationKind.PostgresReindex:
                if (isTableScope)
                    return $"REINDEX TABLE {QualifyPostgresTarget(request)};";

                var pgDb = ResolveDatabaseName(request, "postgres");
                return $"REINDEX DATABASE {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, pgDb)};";

            case MaintenanceOperationKind.MySqlCheckTables:
                return BuildMySqlPreview(engine, "CHECK TABLE", request, isTableScope);

            case MaintenanceOperationKind.MySqlAnalyzeTables:
                return BuildMySqlPreview(engine, "ANALYZE TABLE", request, isTableScope);

            case MaintenanceOperationKind.MySqlOptimizeTables:
                return BuildMySqlPreview(engine, "OPTIMIZE TABLE", request, isTableScope);

            case MaintenanceOperationKind.MySqlRepairTable:
                return BuildMySqlPreview(engine, "REPAIR TABLE", request, isTableScope);

            default:
                return string.Empty;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
            return "0 B";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes:N0} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {units[unitIndex]}");
    }

    public static string FormatSizeDelta(long beforeBytes, long afterBytes)
    {
        var diff = beforeBytes - afterBytes;
        if (diff > 0)
            return $"{FormatBytes(beforeBytes)} → {FormatBytes(afterBytes)} (reclaimed {FormatBytes(diff)})";
        if (diff < 0)
            return $"{FormatBytes(beforeBytes)} → {FormatBytes(afterBytes)} (+{FormatBytes(-diff)})";
        return $"{FormatBytes(afterBytes)} (unchanged)";
    }

    public static string FormatResultTable(
        IReadOnlyList<string> columns,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (columns.Count == 0)
            return string.Empty;

        var widths = new int[columns.Count];
        for (int c = 0; c < columns.Count; c++)
            widths[c] = columns[c].Length;

        foreach (var row in rows)
        {
            for (int c = 0; c < columns.Count && c < row.Count; c++)
            {
                if (row[c].Length > widths[c])
                    widths[c] = row[c].Length;
            }
        }

        var sb = new StringBuilder();
        AppendRow(sb, columns, widths);
        AppendSeparator(sb, widths);
        foreach (var row in rows)
            AppendRow(sb, row, widths);

        return sb.ToString().TrimEnd();
    }

    private static string BuildMySqlPreview(
        DatabaseEngine engine,
        string verb,
        DatabaseMaintenanceRequest request,
        bool isTableScope)
    {
        var db = ResolveDatabaseName(request, string.Empty);
        if (isTableScope)
        {
            var schema = !string.IsNullOrWhiteSpace(request.SchemaName) ? request.SchemaName : db;
            return $"{verb} {SqlDialectHelper.QualifyTable(engine, schema, request.TableName!)};";
        }

        var quotedDb = string.IsNullOrWhiteSpace(db)
            ? "current database"
            : SqlDialectHelper.QuoteIdentifier(engine, db);
        return $"{verb} /* all base tables in {quotedDb} */;";
    }

    private static string QualifyPostgresTarget(DatabaseMaintenanceRequest request)
    {
        var schema = string.IsNullOrWhiteSpace(request.SchemaName) ? "public" : request.SchemaName;
        return SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, schema, request.TableName!);
    }

    private static string ResolveDatabaseName(DatabaseMaintenanceRequest request, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(request.DatabaseName))
            return request.DatabaseName.Trim();
        if (!string.IsNullOrWhiteSpace(request.Profile.Database))
            return request.Profile.Database.Trim();
        return fallback;
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string> values, int[] widths)
    {
        for (int c = 0; c < widths.Length; c++)
        {
            if (c > 0)
                sb.Append(" | ");

            var text = c < values.Count ? values[c] : string.Empty;
            sb.Append(text.PadRight(widths[c]));
        }
        sb.AppendLine();
    }

    private static void AppendSeparator(StringBuilder sb, int[] widths)
    {
        for (int c = 0; c < widths.Length; c++)
        {
            if (c > 0)
                sb.Append("-+-");

            sb.Append('-', widths[c]);
        }
        sb.AppendLine();
    }
}
