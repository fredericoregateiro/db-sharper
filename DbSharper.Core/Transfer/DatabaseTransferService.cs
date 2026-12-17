using System.Diagnostics;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;

namespace DbSharper.Core.Transfer;

public sealed record EffectiveMethodResolution(
    bool UseCli,
    string Description,
    string? MissingToolError = null,
    string? PrimaryToolPath = null,
    string? SecondaryToolPath = null,
    bool UseCustomPipe = false);

public sealed record CopyCompatibilityResult(
    bool IsValid,
    string? ErrorMessage = null,
    string? WarningMessage = null);

public sealed class DatabaseTransferService
{
    public IReadOnlyList<CliToolStatus> DetectCliTools(CliToolsConfig? config = null) =>
        CliToolLocator.DetectAll(config);

    public EffectiveMethodResolution ResolveBackupMethod(
        DatabaseEngine engine,
        BackupFormat format,
        TransferMethod requested,
        CliToolsConfig? config = null)
    {
        if (engine == DatabaseEngine.Sqlite)
        {
            if (format == BackupFormat.PostgresCustom)
                return new EffectiveMethodResolution(false, "Unsupported format", "PostgreSQL custom archive (.dump) is not supported for SQLite.");

            var desc = format == BackupFormat.SqliteBinary
                ? "Built-in SQLite Online Backup API"
                : "Built-in SQLite SQL Engine";
            return new EffectiveMethodResolution(false, desc);
        }

        if (engine == DatabaseEngine.PostgreSql)
        {
            var pgDump = CliToolLocator.DetectTool(CliToolLocator.PgDumpKey, config, engine);

            if (format == BackupFormat.SqliteBinary)
                return new EffectiveMethodResolution(false, "Unsupported format", "SQLite binary format is only supported for SQLite.");

            if (format == BackupFormat.PostgresCustom)
            {
                if (!pgDump.IsAvailable || pgDump.ResolvedPath is null)
                {
                    return new EffectiveMethodResolution(
                        true,
                        "pg_dump required",
                        "PostgreSQL custom archive (.dump) requires 'pg_dump'. Install PostgreSQL client tools or configure the path in Settings → Backup & CLI Tools.");
                }

                return new EffectiveMethodResolution(true, FormatToolLabel("pg_dump", pgDump.Version), PrimaryToolPath: pgDump.ResolvedPath);
            }

            if (requested == TransferMethod.NativeCli)
            {
                if (!pgDump.IsAvailable || pgDump.ResolvedPath is null)
                {
                    return new EffectiveMethodResolution(
                        true,
                        "pg_dump not found",
                        "pg_dump was not found. Configure its path in Settings → Backup & CLI Tools or switch method to Auto / Built-in C#.");
                }

                return new EffectiveMethodResolution(true, FormatToolLabel("pg_dump", pgDump.Version), PrimaryToolPath: pgDump.ResolvedPath);
            }

            if (requested == TransferMethod.Auto && pgDump.IsAvailable && pgDump.ResolvedPath is not null)
                return new EffectiveMethodResolution(true, $"Auto → {FormatToolLabel("pg_dump", pgDump.Version)}", PrimaryToolPath: pgDump.ResolvedPath);

            return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in PostgreSQL C# Engine" : "Built-in PostgreSQL C# Engine");
        }

        // MySQL / MariaDB
        if (format is BackupFormat.PostgresCustom or BackupFormat.SqliteBinary)
            return new EffectiveMethodResolution(false, "Unsupported format", "Selected format is not supported for MySQL/MariaDB.");

        var dumpTool = CliToolLocator.DetectTool(CliToolLocator.MySqlDumpKey, config, engine);
        if (requested == TransferMethod.NativeCli)
        {
            if (!dumpTool.IsAvailable || dumpTool.ResolvedPath is null)
            {
                return new EffectiveMethodResolution(
                    true,
                    "mysqldump not found",
                    "mysqldump / mariadb-dump was not found. Configure its path in Settings → Backup & CLI Tools or switch method to Auto / Built-in C#.");
            }

            return new EffectiveMethodResolution(true, FormatToolLabel(Path.GetFileNameWithoutExtension(dumpTool.ResolvedPath), dumpTool.Version), PrimaryToolPath: dumpTool.ResolvedPath);
        }

        if (requested == TransferMethod.Auto && dumpTool.IsAvailable && dumpTool.ResolvedPath is not null)
            return new EffectiveMethodResolution(true, $"Auto → {FormatToolLabel(Path.GetFileNameWithoutExtension(dumpTool.ResolvedPath), dumpTool.Version)}", PrimaryToolPath: dumpTool.ResolvedPath);

        return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in MySQL/MariaDB C# Engine" : "Built-in MySQL/MariaDB C# Engine");
    }

    public EffectiveMethodResolution ResolveRestoreMethod(
        DatabaseEngine engine,
        BackupFormat format,
        TransferMethod requested,
        CliToolsConfig? config = null)
    {
        if (engine == DatabaseEngine.Sqlite)
        {
            if (format == BackupFormat.PostgresCustom)
                return new EffectiveMethodResolution(false, "Incompatible format", "Cannot restore a PostgreSQL .dump archive into a SQLite database.");

            var desc = format == BackupFormat.SqliteBinary
                ? "Built-in SQLite Online Backup API"
                : "Built-in SQLite SQL Engine";
            return new EffectiveMethodResolution(false, desc);
        }

        if (format == BackupFormat.SqliteBinary)
            return new EffectiveMethodResolution(false, "Incompatible format", "Cannot restore a SQLite binary file into a server database.");

        if (engine == DatabaseEngine.PostgreSql)
        {
            if (format == BackupFormat.PostgresCustom)
            {
                var pgRestore = CliToolLocator.DetectTool(CliToolLocator.PgRestoreKey, config, engine);
                if (!pgRestore.IsAvailable || pgRestore.ResolvedPath is null)
                {
                    return new EffectiveMethodResolution(
                        true,
                        "pg_restore required",
                        "Restoring a PostgreSQL .dump archive requires 'pg_restore'. Configure its path in Settings → Backup & CLI Tools.");
                }

                return new EffectiveMethodResolution(true, FormatToolLabel("pg_restore", pgRestore.Version), PrimaryToolPath: pgRestore.ResolvedPath);
            }

            var psql = CliToolLocator.DetectTool(CliToolLocator.PsqlKey, config, engine);
            if (requested == TransferMethod.NativeCli)
            {
                if (!psql.IsAvailable || psql.ResolvedPath is null)
                {
                    return new EffectiveMethodResolution(
                        true,
                        "psql not found",
                        "psql was not found. Configure its path in Settings → Backup & CLI Tools or switch method to Auto / Built-in C#.");
                }

                return new EffectiveMethodResolution(true, FormatToolLabel("psql", psql.Version), PrimaryToolPath: psql.ResolvedPath);
            }

            if (requested == TransferMethod.Auto && psql.IsAvailable && psql.ResolvedPath is not null)
                return new EffectiveMethodResolution(true, $"Auto → {FormatToolLabel("psql", psql.Version)}", PrimaryToolPath: psql.ResolvedPath);

            return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in PostgreSQL C# Engine" : "Built-in PostgreSQL C# Engine");
        }

        // MySQL / MariaDB
        if (format == BackupFormat.PostgresCustom)
            return new EffectiveMethodResolution(false, "Incompatible format", "Cannot restore a PostgreSQL .dump archive into MySQL/MariaDB.");

        var clientTool = CliToolLocator.DetectTool(CliToolLocator.MySqlClientKey, config, engine);
        if (requested == TransferMethod.NativeCli)
        {
            if (!clientTool.IsAvailable || clientTool.ResolvedPath is null)
            {
                return new EffectiveMethodResolution(
                    true,
                    "mysql client not found",
                    "mysql / mariadb client was not found. Configure its path in Settings → Backup & CLI Tools or switch method to Auto / Built-in C#.");
            }

            return new EffectiveMethodResolution(true, FormatToolLabel(Path.GetFileNameWithoutExtension(clientTool.ResolvedPath), clientTool.Version), PrimaryToolPath: clientTool.ResolvedPath);
        }

        if (requested == TransferMethod.Auto && clientTool.IsAvailable && clientTool.ResolvedPath is not null)
            return new EffectiveMethodResolution(true, $"Auto → {FormatToolLabel(Path.GetFileNameWithoutExtension(clientTool.ResolvedPath), clientTool.Version)}", PrimaryToolPath: clientTool.ResolvedPath);

        return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in MySQL/MariaDB C# Engine" : "Built-in MySQL/MariaDB C# Engine");
    }

    public EffectiveMethodResolution ResolveCopyMethod(
        DatabaseEngine sourceEngine,
        DatabaseEngine targetEngine,
        TransferMethod requested,
        CliToolsConfig? config = null)
    {
        if (sourceEngine == DatabaseEngine.Sqlite)
            return new EffectiveMethodResolution(false, "Built-in SQLite Engine");

        if (sourceEngine == DatabaseEngine.PostgreSql)
        {
            var pgDump = CliToolLocator.DetectTool(CliToolLocator.PgDumpKey, config, sourceEngine);
            var pgRestore = CliToolLocator.DetectTool(CliToolLocator.PgRestoreKey, config, targetEngine);
            var psql = CliToolLocator.DetectTool(CliToolLocator.PsqlKey, config, targetEngine);

            bool canCustomPipe = pgDump.IsAvailable && pgRestore.IsAvailable && pgDump.ResolvedPath is not null && pgRestore.ResolvedPath is not null;
            bool canSqlPipe = pgDump.IsAvailable && psql.IsAvailable && pgDump.ResolvedPath is not null && psql.ResolvedPath is not null;

            if (requested == TransferMethod.NativeCli)
            {
                if (canCustomPipe)
                    return new EffectiveMethodResolution(true, "pg_dump → pg_restore (CLI pipe)", PrimaryToolPath: pgDump.ResolvedPath, SecondaryToolPath: pgRestore.ResolvedPath, UseCustomPipe: true);
                if (canSqlPipe)
                    return new EffectiveMethodResolution(true, "pg_dump → psql (CLI pipe)", PrimaryToolPath: pgDump.ResolvedPath, SecondaryToolPath: psql.ResolvedPath, UseCustomPipe: false);

                return new EffectiveMethodResolution(
                    true,
                    "PostgreSQL CLI tools missing",
                    "PostgreSQL CLI copy requires 'pg_dump' and either 'pg_restore' or 'psql'. Configure paths in Settings → Backup & CLI Tools or use Built-in C#.");
            }

            if (requested == TransferMethod.Auto)
            {
                if (canCustomPipe)
                    return new EffectiveMethodResolution(true, "Auto → pg_dump → pg_restore (CLI pipe)", PrimaryToolPath: pgDump.ResolvedPath, SecondaryToolPath: pgRestore.ResolvedPath, UseCustomPipe: true);
                if (canSqlPipe)
                    return new EffectiveMethodResolution(true, "Auto → pg_dump → psql (CLI pipe)", PrimaryToolPath: pgDump.ResolvedPath, SecondaryToolPath: psql.ResolvedPath, UseCustomPipe: false);
            }

            return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in PostgreSQL C# (COPY stream)" : "Built-in PostgreSQL C# (COPY stream)");
        }

        // MySQL / MariaDB
        var dumpTool = CliToolLocator.DetectTool(CliToolLocator.MySqlDumpKey, config, sourceEngine);
        var clientTool = CliToolLocator.DetectTool(CliToolLocator.MySqlClientKey, config, targetEngine);
        bool canMySqlPipe = dumpTool.IsAvailable && clientTool.IsAvailable && dumpTool.ResolvedPath is not null && clientTool.ResolvedPath is not null;

        if (requested == TransferMethod.NativeCli)
        {
            if (!canMySqlPipe)
            {
                return new EffectiveMethodResolution(
                    true,
                    "MySQL CLI tools missing",
                    "MySQL/MariaDB CLI copy requires both 'mysqldump' (or 'mariadb-dump') and 'mysql' (or 'mariadb'). Configure paths in Settings → Backup & CLI Tools or use Built-in C#.");
            }

            return new EffectiveMethodResolution(
                true,
                $"{Path.GetFileNameWithoutExtension(dumpTool.ResolvedPath)} → {Path.GetFileNameWithoutExtension(clientTool.ResolvedPath)} (CLI pipe)",
                PrimaryToolPath: dumpTool.ResolvedPath,
                SecondaryToolPath: clientTool.ResolvedPath);
        }

        if (requested == TransferMethod.Auto && canMySqlPipe)
        {
            return new EffectiveMethodResolution(
                true,
                $"Auto → {Path.GetFileNameWithoutExtension(dumpTool.ResolvedPath)} → {Path.GetFileNameWithoutExtension(clientTool.ResolvedPath)} (CLI pipe)",
                PrimaryToolPath: dumpTool.ResolvedPath,
                SecondaryToolPath: clientTool.ResolvedPath);
        }

        return new EffectiveMethodResolution(false, requested == TransferMethod.Auto ? "Auto → Built-in MySQL/MariaDB C# Engine" : "Built-in MySQL/MariaDB C# Engine");
    }

    public static CopyCompatibilityResult ValidateCopyCompatibility(
        ConnectionProfile source,
        string sourceDatabase,
        ConnectionProfile target,
        string targetDatabase)
    {
        if (target.AccessMode == AccessMode.ReadOnly)
        {
            return new CopyCompatibilityResult(
                false,
                $"Target connection '{target.Name}' is set to Read-Only mode. Switch its access mode before copying into it.");
        }

        string? warning = null;
        if (source.Engine != target.Engine)
        {
            bool mySqlFamily = source.Engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb
                && target.Engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb;

            if (!mySqlFamily)
            {
                return new CopyCompatibilityResult(
                    false,
                    $"Cross-engine copy is not supported ({source.Engine} → {target.Engine}). Choose a target connection with a matching engine.");
            }

            warning = $"Copying across MySQL-compatible engines ({source.Engine} → {target.Engine}); verify engine-specific collations or features.";
        }

        if (source.Engine == DatabaseEngine.Sqlite)
        {
            if (string.IsNullOrWhiteSpace(source.FilePath) || string.IsNullOrWhiteSpace(target.FilePath))
                return new CopyCompatibilityResult(false, "Both source and target SQLite file paths are required.");

            if (string.Equals(Path.GetFullPath(source.FilePath), Path.GetFullPath(target.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                return new CopyCompatibilityResult(
                    false,
                    "Source and target SQLite database files cannot be the same file.");
            }

            return new CopyCompatibilityResult(true, WarningMessage: warning);
        }

        if (string.IsNullOrWhiteSpace(sourceDatabase))
            return new CopyCompatibilityResult(false, "Source database name is required.");
        if (string.IsNullOrWhiteSpace(targetDatabase))
            return new CopyCompatibilityResult(false, "Target database name is required.");

        bool sameHost = string.Equals(
            NormalizeHost(source.Host),
            NormalizeHost(target.Host),
            StringComparison.OrdinalIgnoreCase);
        bool samePort = EffectivePort(source) == EffectivePort(target);
        bool sameDb = string.Equals(sourceDatabase.Trim(), targetDatabase.Trim(), StringComparison.OrdinalIgnoreCase);

        if (sameHost && samePort && sameDb)
        {
            return new CopyCompatibilityResult(
                false,
                $"Source and target point to the same database '{targetDatabase.Trim()}' on {target.Host}:{EffectivePort(target)}. Choose a different target database name.");
        }

        return new CopyCompatibilityResult(true, WarningMessage: warning);
    }

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(
        ConnectionProfile profile,
        string? password,
        CancellationToken ct = default)
    {
        var provider = DatabaseProviderFactory.Create(profile.Engine);
        await using var session = await provider.OpenSessionAsync(profile, password, ct).ConfigureAwait(false);
        return await session.ListDatabasesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TableInfo>> ListTablesAsync(
        ConnectionProfile profile,
        string? password,
        string databaseName,
        CancellationToken ct = default)
    {
        var provider = DatabaseProviderFactory.Create(profile.Engine);
        await using var session = await provider.OpenSessionAsync(profile, password, ct).ConfigureAwait(false);
        if (session.SupportsDatabaseSwitching
            && !string.IsNullOrWhiteSpace(databaseName)
            && !string.Equals(session.CurrentDatabase, databaseName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            await session.SwitchDatabaseAsync(databaseName.Trim(), ct).ConfigureAwait(false);
        }

        var schema = await session.LoadSchemaAsync(ct).ConfigureAwait(false);
        return schema.AllTables().Where(t => !t.IsView).ToList();
    }

    public async Task<TransferResult> BackupAsync(
        DatabaseBackupRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (string.IsNullOrWhiteSpace(request.OutputFilePath))
                return Failed("Output file path is required.", sw.Elapsed);

            if (request.SourceProfile.Engine != DatabaseEngine.Sqlite && string.IsNullOrWhiteSpace(request.DatabaseName))
                return Failed("Source database name is required.", sw.Elapsed);

            var resolution = ResolveBackupMethod(request.SourceProfile.Engine, request.Format, request.Method, request.CliTools);
            if (resolution.MissingToolError is not null)
                return Failed(resolution.MissingToolError, sw.Elapsed);

            if (request.SourceProfile.Engine == DatabaseEngine.Sqlite)
                return await SqliteBackupEngine.BackupAsync(request, progress, ct).ConfigureAwait(false);

            if (request.SourceProfile.Engine == DatabaseEngine.PostgreSql)
            {
                return resolution.UseCli && resolution.PrimaryToolPath is not null
                    ? await CliBackupEngine.BackupPostgresAsync(request, resolution.PrimaryToolPath, progress, ct).ConfigureAwait(false)
                    : await PostgresBackupEngine.BackupSqlAsync(request, progress, ct).ConfigureAwait(false);
            }

            return resolution.UseCli && resolution.PrimaryToolPath is not null
                ? await CliBackupEngine.BackupMySqlAsync(request, resolution.PrimaryToolPath, progress, ct).ConfigureAwait(false)
                : await MySqlBackupEngine.BackupSqlAsync(request, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new TransferResult
            {
                Succeeded = false,
                WasCancelled = true,
                Elapsed = sw.Elapsed,
                ErrorMessage = "Backup cancelled."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Failed(ex.Message, sw.Elapsed);
        }
    }

    public async Task<TransferResult> RestoreAsync(
        DatabaseRestoreRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (request.TargetProfile.AccessMode == AccessMode.ReadOnly)
                return Failed($"Target connection '{request.TargetProfile.Name}' is in Read-Only mode.", sw.Elapsed);

            if (string.IsNullOrWhiteSpace(request.InputFilePath) || !File.Exists(request.InputFilePath))
                return Failed("Backup input file was not found.", sw.Elapsed);

            var format = request.FormatOverride ?? BackupFileHelper.DetectFormat(request.InputFilePath);
            var resolution = ResolveRestoreMethod(request.TargetProfile.Engine, format, request.Method, request.CliTools);
            if (resolution.MissingToolError is not null)
                return Failed(resolution.MissingToolError, sw.Elapsed);

            if (request.TargetProfile.Engine != DatabaseEngine.Sqlite && string.IsNullOrWhiteSpace(request.TargetDatabaseName))
                return Failed("Target database name is required.", sw.Elapsed);

            if (request.TargetProfile.Engine == DatabaseEngine.Sqlite)
                return await SqliteBackupEngine.RestoreAsync(request, format, progress, ct).ConfigureAwait(false);

            if (request.TargetProfile.Engine == DatabaseEngine.PostgreSql)
            {
                return resolution.UseCli && resolution.PrimaryToolPath is not null
                    ? await CliBackupEngine.RestorePostgresAsync(request, format, resolution.PrimaryToolPath, progress, ct).ConfigureAwait(false)
                    : await PostgresBackupEngine.RestoreSqlAsync(request, format, progress, ct).ConfigureAwait(false);
            }

            return resolution.UseCli && resolution.PrimaryToolPath is not null
                ? await CliBackupEngine.RestoreMySqlAsync(request, format, resolution.PrimaryToolPath, progress, ct).ConfigureAwait(false)
                : await MySqlBackupEngine.RestoreSqlAsync(request, format, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new TransferResult
            {
                Succeeded = false,
                WasCancelled = true,
                Elapsed = sw.Elapsed,
                ErrorMessage = "Restore cancelled."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Failed(ex.Message, sw.Elapsed);
        }
    }

    public async Task<TransferResult> CopyDatabaseAsync(
        DatabaseCopyRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var compat = ValidateCopyCompatibility(
                request.SourceProfile,
                request.SourceDatabaseName,
                request.TargetProfile,
                request.TargetDatabaseName);

            if (!compat.IsValid)
                return Failed(compat.ErrorMessage ?? "Incompatible copy configuration.", sw.Elapsed);

            var resolution = ResolveCopyMethod(request.SourceProfile.Engine, request.TargetProfile.Engine, request.Method, request.CliTools);
            if (resolution.MissingToolError is not null)
                return Failed(resolution.MissingToolError, sw.Elapsed);

            TransferResult result;
            if (request.SourceProfile.Engine == DatabaseEngine.Sqlite)
            {
                result = await SqliteBackupEngine.CopyAsync(request, progress, ct).ConfigureAwait(false);
            }
            else if (request.SourceProfile.Engine == DatabaseEngine.PostgreSql)
            {
                result = resolution.UseCli && resolution.PrimaryToolPath is not null && resolution.SecondaryToolPath is not null
                    ? await CliBackupEngine.CopyPostgresAsync(request, resolution.PrimaryToolPath, resolution.SecondaryToolPath, resolution.UseCustomPipe, progress, ct).ConfigureAwait(false)
                    : await PostgresBackupEngine.CopyAsync(request, progress, ct).ConfigureAwait(false);
            }
            else
            {
                result = resolution.UseCli && resolution.PrimaryToolPath is not null && resolution.SecondaryToolPath is not null
                    ? await CliBackupEngine.CopyMySqlAsync(request, resolution.PrimaryToolPath, resolution.SecondaryToolPath, progress, ct).ConfigureAwait(false)
                    : await MySqlBackupEngine.CopyAsync(request, progress, ct).ConfigureAwait(false);
            }

            if (compat.WarningMessage is not null && !result.Warnings.Contains(compat.WarningMessage))
                result.Warnings.Insert(0, compat.WarningMessage);

            return result;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new TransferResult
            {
                Succeeded = false,
                WasCancelled = true,
                Elapsed = sw.Elapsed,
                ErrorMessage = "Database copy cancelled."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Failed(ex.Message, sw.Elapsed);
        }
    }

    private static TransferResult Failed(string message, TimeSpan elapsed) => new()
    {
        Succeeded = false,
        Elapsed = elapsed,
        ErrorMessage = message
    };

    private static string FormatToolLabel(string toolName, string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return toolName;

        // Trim verbose version prefix if needed while keeping key info
        var shortVer = version.Length > 48 ? version[..48] + "..." : version;
        return $"{toolName} ({shortVer})";
    }

    private static string NormalizeHost(string? host) =>
        string.IsNullOrWhiteSpace(host) ? "localhost" : host.Trim();

    private static int EffectivePort(ConnectionProfile profile) => profile.Port > 0
        ? profile.Port
        : profile.Engine == DatabaseEngine.PostgreSql ? 5432 : 3306;
}
