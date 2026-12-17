using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Transfer;

public static class CliBackupEngine
{
    public static async Task<TransferResult> BackupPostgresAsync(
        DatabaseBackupRequest req,
        string pgDumpPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var psi = BuildPgDumpStartInfo(
            pgDumpPath,
            req.SourceProfile,
            req.SourcePassword,
            req.DatabaseName,
            req.Format,
            req.Scope,
            req.SelectedTables,
            req.IncludeDropStatements,
            req.IncludeCreateDatabase);

        progress?.Report(new TransferProgress("Starting pg_dump", $"Backing up '{req.DatabaseName}' via {Path.GetFileName(pgDumpPath)}...", 0, LogLine: $"Running {Path.GetFileName(pgDumpPath)} on {req.SourceProfile.Host}:{req.SourceProfile.Port}/{req.DatabaseName}"));

        bool gzip = req.Format == BackupFormat.SqlGzip;
        await using var atomicWriter = BackupFileHelper.CreateAtomicWriter(req.OutputFilePath, gzip);
        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            throw new InvalidOperationException($"Failed to start '{pgDumpPath}'.");

        using var reg = ct.Register(() => TryKillProcess(proc));
        var stderrTask = ReadStderrAsync(proc.StandardError, warnings, progress, ct);

        var buffer = new byte[65536];
        long totalRead = 0;
        var stdout = proc.StandardOutput.BaseStream;
        while (true)
        {
            int read = await stdout.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
                break;

            await atomicWriter.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;
            progress?.Report(new TransferProgress(
                "Backing up",
                $"Streaming dump ({FormatBytes(totalRead)})...",
                BytesProcessed: totalRead));
        }

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            var errMsg = string.IsNullOrWhiteSpace(stderr)
                ? $"pg_dump exited with code {proc.ExitCode}."
                : stderr.Trim();
            throw new InvalidOperationException(errMsg);
        }

        long finalBytes = await atomicWriter.CommitAsync(ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Backup saved ({FormatBytes(finalBytes)}).", 100, BytesProcessed: finalBytes, LogLine: $"Backup completed in {sw.Elapsed.TotalSeconds:F1}s ({FormatBytes(finalBytes)})."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = $"CLI ({Path.GetFileName(pgDumpPath)})",
            Elapsed = sw.Elapsed,
            OutputBytes = finalBytes,
            OutputPath = req.OutputFilePath,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> RestorePostgresAsync(
        DatabaseRestoreRequest req,
        BackupFormat format,
        string toolPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();

        progress?.Report(new TransferProgress("Preparing database", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}' ({req.TargetMode})..."));
        await PostgresBackupEngine.PrepareTargetDatabaseAsync(
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            req.TargetMode,
            ct).ConfigureAwait(false);

        if (format == BackupFormat.PostgresCustom)
        {
            var psi = BuildPgRestoreStartInfo(
                toolPath,
                req.TargetProfile,
                req.TargetPassword,
                req.TargetDatabaseName,
                req.InputFilePath,
                cleanBeforeRestore: req.TargetMode == TargetDatabaseMode.UseExisting,
                stopOnError: req.StopOnError);

            progress?.Report(new TransferProgress("Restoring archive", $"Restoring custom dump via {Path.GetFileName(toolPath)}...", 15, LogLine: $"Running {Path.GetFileName(toolPath)} into '{req.TargetDatabaseName}'..."));

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
                throw new InvalidOperationException($"Failed to start '{toolPath}'.");

            using var reg = ct.Register(() => TryKillProcess(proc));
            var stdoutTask = DrainStreamAsync(proc.StandardOutput, progress, ct);
            var stderrTask = ReadStderrAsync(proc.StandardError, warnings, progress, ct);

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 && req.StopOnError)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"pg_restore exited with code {proc.ExitCode}." : stderr.Trim());

            if (proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
                warnings.Add(stderr.Trim());

            sw.Stop();
            progress?.Report(new TransferProgress("Completed", "Restore completed.", 100, LogLine: $"Restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
            return new TransferResult
            {
                Succeeded = true,
                EngineUsed = $"CLI ({Path.GetFileName(toolPath)})",
                Elapsed = sw.Elapsed,
                Warnings = warnings
            };
        }
        else
        {
            var psi = BuildPsqlRestoreStartInfo(
                toolPath,
                req.TargetProfile,
                req.TargetPassword,
                req.TargetDatabaseName,
                req.StopOnError);

            progress?.Report(new TransferProgress("Restoring SQL", $"Streaming SQL into {Path.GetFileName(toolPath)}...", 10, LogLine: $"Streaming SQL via {Path.GetFileName(toolPath)} into '{req.TargetDatabaseName}'..."));

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
                throw new InvalidOperationException($"Failed to start '{toolPath}'.");

            using var reg = ct.Register(() => TryKillProcess(proc));
            var stdoutTask = DrainStreamAsync(proc.StandardOutput, progress, ct);
            var stderrTask = ReadStderrAsync(proc.StandardError, warnings, progress, ct);

            await StreamFileToStdinAsync(req.InputFilePath, format == BackupFormat.SqlGzip, proc.StandardInput.BaseStream, progress, ct).ConfigureAwait(false);
            proc.StandardInput.Close();

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"psql exited with code {proc.ExitCode}." : stderr.Trim());

            sw.Stop();
            progress?.Report(new TransferProgress("Completed", "Restore completed.", 100, LogLine: $"Restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
            return new TransferResult
            {
                Succeeded = true,
                EngineUsed = $"CLI ({Path.GetFileName(toolPath)})",
                Elapsed = sw.Elapsed,
                Warnings = warnings
            };
        }
    }

    public static async Task<TransferResult> CopyPostgresAsync(
        DatabaseCopyRequest req,
        string pgDumpPath,
        string targetCliPath,
        bool useCustomPipe,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();

        progress?.Report(new TransferProgress("Preparing target", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}'..."));
        await PostgresBackupEngine.PrepareTargetDatabaseAsync(
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            req.TargetMode,
            ct).ConfigureAwait(false);

        var dumpFormat = useCustomPipe ? BackupFormat.PostgresCustom : BackupFormat.SqlPlain;
        var dumpPsi = BuildPgDumpStartInfo(
            pgDumpPath,
            req.SourceProfile,
            req.SourcePassword,
            req.SourceDatabaseName,
            dumpFormat,
            req.Scope,
            req.SelectedTables,
            includeDrop: req.IncludeDropTableStatements && req.TargetMode == TargetDatabaseMode.UseExisting,
            includeCreateDb: false);

        var restorePsi = useCustomPipe
            ? BuildPgRestoreStartInfo(targetCliPath, req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, inputPath: null, cleanBeforeRestore: req.TargetMode == TargetDatabaseMode.UseExisting, stopOnError: true)
            : BuildPsqlRestoreStartInfo(targetCliPath, req.TargetProfile, req.TargetPassword, req.TargetDatabaseName, stopOnError: true);

        progress?.Report(new TransferProgress("Copying database", $"Piping {Path.GetFileName(pgDumpPath)} → {Path.GetFileName(targetCliPath)}...", 15, LogLine: $"Streaming {req.SourceDatabaseName} → {req.TargetDatabaseName} via CLI pipe..."));

        using var dumpProc = new Process { StartInfo = dumpPsi };
        using var restoreProc = new Process { StartInfo = restorePsi };

        if (!dumpProc.Start())
            throw new InvalidOperationException($"Failed to start '{pgDumpPath}'.");
        if (!restoreProc.Start())
        {
            TryKillProcess(dumpProc);
            throw new InvalidOperationException($"Failed to start '{targetCliPath}'.");
        }

        using var reg = ct.Register(() =>
        {
            TryKillProcess(dumpProc);
            TryKillProcess(restoreProc);
        });

        var dumpErrTask = ReadStderrAsync(dumpProc.StandardError, warnings, progress, ct);
        var restoreOutTask = DrainStreamAsync(restoreProc.StandardOutput, progress, ct);
        var restoreErrTask = ReadStderrAsync(restoreProc.StandardError, warnings, progress, ct);

        long bytesPiped = 0;
        var buffer = new byte[65536];
        try
        {
            var srcStream = dumpProc.StandardOutput.BaseStream;
            var dstStream = restoreProc.StandardInput.BaseStream;
            while (true)
            {
                int read = await srcStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                    break;

                await dstStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                bytesPiped += read;
                progress?.Report(new TransferProgress("Copying database", $"Streamed {FormatBytes(bytesPiped)}...", BytesProcessed: bytesPiped));
            }

            await dstStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            try { restoreProc.StandardInput.Close(); } catch { }
        }

        await Task.WhenAll(
            dumpProc.WaitForExitAsync(ct),
            restoreProc.WaitForExitAsync(ct)).ConfigureAwait(false);

        var dumpErr = await dumpErrTask.ConfigureAwait(false);
        await restoreOutTask.ConfigureAwait(false);
        var restoreErr = await restoreErrTask.ConfigureAwait(false);

        if (dumpProc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(dumpErr) ? $"pg_dump exited with code {dumpProc.ExitCode}." : dumpErr.Trim());

        if (restoreProc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(restoreErr) ? $"{Path.GetFileName(targetCliPath)} exited with code {restoreProc.ExitCode}." : restoreErr.Trim());

        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Copy completed ({FormatBytes(bytesPiped)}).", 100, BytesProcessed: bytesPiped, LogLine: $"Database copy completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = $"CLI ({Path.GetFileName(pgDumpPath)} -> {Path.GetFileName(targetCliPath)})",
            Elapsed = sw.Elapsed,
            OutputBytes = bytesPiped,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> BackupMySqlAsync(
        DatabaseBackupRequest req,
        string dumpToolPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var psi = BuildMySqlDumpStartInfo(
            dumpToolPath,
            req.SourceProfile,
            req.SourcePassword,
            req.DatabaseName,
            req.Scope,
            req.SelectedTables,
            req.IncludeDropStatements,
            req.IncludeCreateDatabase,
            req.WrapInTransaction);

        progress?.Report(new TransferProgress("Starting dump", $"Backing up '{req.DatabaseName}' via {Path.GetFileName(dumpToolPath)}...", 0, LogLine: $"Running {Path.GetFileName(dumpToolPath)} on {req.SourceProfile.Host}:{req.SourceProfile.Port}/{req.DatabaseName}"));

        bool gzip = req.Format == BackupFormat.SqlGzip;
        await using var atomicWriter = BackupFileHelper.CreateAtomicWriter(req.OutputFilePath, gzip);
        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            throw new InvalidOperationException($"Failed to start '{dumpToolPath}'.");

        using var reg = ct.Register(() => TryKillProcess(proc));
        var stderrTask = ReadStderrAsync(proc.StandardError, warnings, progress, ct);

        var buffer = new byte[65536];
        long totalRead = 0;
        var stdout = proc.StandardOutput.BaseStream;
        while (true)
        {
            int read = await stdout.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
                break;

            await atomicWriter.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;
            progress?.Report(new TransferProgress("Backing up", $"Streaming dump ({FormatBytes(totalRead)})...", BytesProcessed: totalRead));
        }

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"{Path.GetFileName(dumpToolPath)} exited with code {proc.ExitCode}." : stderr.Trim());

        long finalBytes = await atomicWriter.CommitAsync(ct).ConfigureAwait(false);
        sw.Stop();

        progress?.Report(new TransferProgress("Completed", $"Backup saved ({FormatBytes(finalBytes)}).", 100, BytesProcessed: finalBytes, LogLine: $"Backup completed in {sw.Elapsed.TotalSeconds:F1}s ({FormatBytes(finalBytes)})."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = $"CLI ({Path.GetFileName(dumpToolPath)})",
            Elapsed = sw.Elapsed,
            OutputBytes = finalBytes,
            OutputPath = req.OutputFilePath,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> RestoreMySqlAsync(
        DatabaseRestoreRequest req,
        BackupFormat format,
        string clientToolPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();

        progress?.Report(new TransferProgress("Preparing database", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}' ({req.TargetMode})..."));
        await MySqlBackupEngine.PrepareTargetDatabaseAsync(
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            req.TargetMode,
            charset: null,
            collation: null,
            ct).ConfigureAwait(false);

        var psi = BuildMySqlClientStartInfo(
            clientToolPath,
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            req.StopOnError);

        progress?.Report(new TransferProgress("Restoring SQL", $"Streaming SQL into {Path.GetFileName(clientToolPath)}...", 10, LogLine: $"Streaming SQL via {Path.GetFileName(clientToolPath)} into '{req.TargetDatabaseName}'..."));

        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            throw new InvalidOperationException($"Failed to start '{clientToolPath}'.");

        using var reg = ct.Register(() => TryKillProcess(proc));
        var stdoutTask = DrainStreamAsync(proc.StandardOutput, progress, ct);
        var stderrTask = ReadStderrAsync(proc.StandardError, warnings, progress, ct);

        await StreamFileToStdinAsync(req.InputFilePath, format == BackupFormat.SqlGzip, proc.StandardInput.BaseStream, progress, ct).ConfigureAwait(false);
        proc.StandardInput.Close();

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0 && req.StopOnError)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"{Path.GetFileName(clientToolPath)} exited with code {proc.ExitCode}." : stderr.Trim());

        if (proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
            warnings.Add(stderr.Trim());

        sw.Stop();
        progress?.Report(new TransferProgress("Completed", "Restore completed.", 100, LogLine: $"Restore completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = $"CLI ({Path.GetFileName(clientToolPath)})",
            Elapsed = sw.Elapsed,
            Warnings = warnings
        };
    }

    public static async Task<TransferResult> CopyMySqlAsync(
        DatabaseCopyRequest req,
        string dumpToolPath,
        string clientToolPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();

        progress?.Report(new TransferProgress("Preparing target", $"Preparing target database '{req.TargetDatabaseName}'...", 5, LogLine: $"Preparing target database '{req.TargetDatabaseName}'..."));
        var (charset, collation) = await MySqlBackupEngine.GetDatabaseCharsetAsync(req.SourceProfile, req.SourcePassword, req.SourceDatabaseName, ct).ConfigureAwait(false);
        await MySqlBackupEngine.PrepareTargetDatabaseAsync(
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            req.TargetMode,
            charset,
            collation,
            ct).ConfigureAwait(false);

        var dumpPsi = BuildMySqlDumpStartInfo(
            dumpToolPath,
            req.SourceProfile,
            req.SourcePassword,
            req.SourceDatabaseName,
            req.Scope,
            req.SelectedTables,
            includeDrop: req.IncludeDropTableStatements,
            includeCreateDb: false,
            singleTransaction: true);

        var clientPsi = BuildMySqlClientStartInfo(
            clientToolPath,
            req.TargetProfile,
            req.TargetPassword,
            req.TargetDatabaseName,
            stopOnError: true);

        progress?.Report(new TransferProgress("Copying database", $"Piping {Path.GetFileName(dumpToolPath)} → {Path.GetFileName(clientToolPath)}...", 15, LogLine: $"Streaming {req.SourceDatabaseName} → {req.TargetDatabaseName} via CLI pipe..."));

        using var dumpProc = new Process { StartInfo = dumpPsi };
        using var clientProc = new Process { StartInfo = clientPsi };

        if (!dumpProc.Start())
            throw new InvalidOperationException($"Failed to start '{dumpToolPath}'.");
        if (!clientProc.Start())
        {
            TryKillProcess(dumpProc);
            throw new InvalidOperationException($"Failed to start '{clientToolPath}'.");
        }

        using var reg = ct.Register(() =>
        {
            TryKillProcess(dumpProc);
            TryKillProcess(clientProc);
        });

        var dumpErrTask = ReadStderrAsync(dumpProc.StandardError, warnings, progress, ct);
        var clientOutTask = DrainStreamAsync(clientProc.StandardOutput, progress, ct);
        var clientErrTask = ReadStderrAsync(clientProc.StandardError, warnings, progress, ct);

        long bytesPiped = 0;
        var buffer = new byte[65536];
        try
        {
            var srcStream = dumpProc.StandardOutput.BaseStream;
            var dstStream = clientProc.StandardInput.BaseStream;
            while (true)
            {
                int read = await srcStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                    break;

                await dstStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                bytesPiped += read;
                progress?.Report(new TransferProgress("Copying database", $"Streamed {FormatBytes(bytesPiped)}...", BytesProcessed: bytesPiped));
            }

            await dstStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            try { clientProc.StandardInput.Close(); } catch { }
        }

        await Task.WhenAll(
            dumpProc.WaitForExitAsync(ct),
            clientProc.WaitForExitAsync(ct)).ConfigureAwait(false);

        var dumpErr = await dumpErrTask.ConfigureAwait(false);
        await clientOutTask.ConfigureAwait(false);
        var clientErr = await clientErrTask.ConfigureAwait(false);

        if (dumpProc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(dumpErr) ? $"{Path.GetFileName(dumpToolPath)} exited with code {dumpProc.ExitCode}." : dumpErr.Trim());

        if (clientProc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(clientErr) ? $"{Path.GetFileName(clientToolPath)} exited with code {clientProc.ExitCode}." : clientErr.Trim());

        sw.Stop();
        progress?.Report(new TransferProgress("Completed", $"Copy completed ({FormatBytes(bytesPiped)}).", 100, BytesProcessed: bytesPiped, LogLine: $"Database copy completed in {sw.Elapsed.TotalSeconds:F1}s."));
        return new TransferResult
        {
            Succeeded = true,
            EngineUsed = $"CLI ({Path.GetFileName(dumpToolPath)} -> {Path.GetFileName(clientToolPath)})",
            Elapsed = sw.Elapsed,
            OutputBytes = bytesPiped,
            Warnings = warnings
        };
    }

    internal static ProcessStartInfo BuildPgDumpStartInfo(
        string pgDumpPath,
        ConnectionProfile profile,
        string? password,
        string databaseName,
        BackupFormat format,
        TransferScope scope,
        IReadOnlyList<TableRef>? selectedTables,
        bool includeDrop,
        bool includeCreateDb)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pgDumpPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add((profile.Port > 0 ? profile.Port : 5432).ToString());
        if (!string.IsNullOrWhiteSpace(profile.Username))
        {
            psi.ArgumentList.Add("-U");
            psi.ArgumentList.Add(profile.Username);
        }
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(databaseName);

        psi.ArgumentList.Add("-F");
        psi.ArgumentList.Add(format == BackupFormat.PostgresCustom ? "c" : "p");
        psi.ArgumentList.Add("--no-owner");
        psi.ArgumentList.Add("--no-privileges");

        if (scope == TransferScope.SchemaOnly)
            psi.ArgumentList.Add("--schema-only");
        else if (scope == TransferScope.DataOnly)
            psi.ArgumentList.Add("--data-only");

        if (includeDrop && scope != TransferScope.DataOnly && format != BackupFormat.PostgresCustom)
        {
            psi.ArgumentList.Add("--clean");
            psi.ArgumentList.Add("--if-exists");
        }

        if (includeCreateDb && format != BackupFormat.PostgresCustom)
            psi.ArgumentList.Add("--create");

        if (selectedTables is { Count: > 0 })
        {
            foreach (var tbl in selectedTables)
            {
                psi.ArgumentList.Add("-t");
                var schema = string.IsNullOrWhiteSpace(tbl.Schema) ? "public" : tbl.Schema;
                psi.ArgumentList.Add($"\"{schema.Replace("\"", "\"\"", StringComparison.Ordinal)}\".\"{tbl.Name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
            }
        }

        psi.Environment["PGPASSWORD"] = password ?? string.Empty;
        psi.Environment["PGSSLMODE"] = profile.UseSsl ? "require" : "prefer";
        return psi;
    }

    internal static ProcessStartInfo BuildPgRestoreStartInfo(
        string pgRestorePath,
        ConnectionProfile profile,
        string? password,
        string targetDatabaseName,
        string? inputPath,
        bool cleanBeforeRestore,
        bool stopOnError)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pgRestorePath,
            UseShellExecute = false,
            RedirectStandardInput = inputPath is null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add((profile.Port > 0 ? profile.Port : 5432).ToString());
        if (!string.IsNullOrWhiteSpace(profile.Username))
        {
            psi.ArgumentList.Add("-U");
            psi.ArgumentList.Add(profile.Username);
        }
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(targetDatabaseName);
        psi.ArgumentList.Add("--no-owner");
        psi.ArgumentList.Add("--no-privileges");

        if (cleanBeforeRestore)
        {
            psi.ArgumentList.Add("--clean");
            psi.ArgumentList.Add("--if-exists");
        }

        if (stopOnError)
            psi.ArgumentList.Add("--exit-on-error");

        if (!string.IsNullOrWhiteSpace(inputPath))
            psi.ArgumentList.Add(inputPath);

        psi.Environment["PGPASSWORD"] = password ?? string.Empty;
        psi.Environment["PGSSLMODE"] = profile.UseSsl ? "require" : "prefer";
        return psi;
    }

    internal static ProcessStartInfo BuildPsqlRestoreStartInfo(
        string psqlPath,
        ConnectionProfile profile,
        string? password,
        string targetDatabaseName,
        bool stopOnError)
    {
        var psi = new ProcessStartInfo
        {
            FileName = psqlPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add((profile.Port > 0 ? profile.Port : 5432).ToString());
        if (!string.IsNullOrWhiteSpace(profile.Username))
        {
            psi.ArgumentList.Add("-U");
            psi.ArgumentList.Add(profile.Username);
        }
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(targetDatabaseName);
        if (stopOnError)
        {
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("ON_ERROR_STOP=1");
        }

        psi.Environment["PGPASSWORD"] = password ?? string.Empty;
        psi.Environment["PGSSLMODE"] = profile.UseSsl ? "require" : "prefer";
        return psi;
    }

    internal static ProcessStartInfo BuildMySqlDumpStartInfo(
        string dumpToolPath,
        ConnectionProfile profile,
        string? password,
        string databaseName,
        TransferScope scope,
        IReadOnlyList<TableRef>? selectedTables,
        bool includeDrop,
        bool includeCreateDb,
        bool singleTransaction)
    {
        var psi = new ProcessStartInfo
        {
            FileName = dumpToolPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host);
        psi.ArgumentList.Add("-P");
        psi.ArgumentList.Add((profile.Port > 0 ? profile.Port : 3306).ToString());
        if (!string.IsNullOrWhiteSpace(profile.Username))
        {
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(profile.Username);
        }

        psi.ArgumentList.Add("--default-character-set=utf8mb4");
        psi.ArgumentList.Add("--hex-blob");

        if (singleTransaction)
            psi.ArgumentList.Add("--single-transaction");

        bool hasTableFilter = selectedTables is { Count: > 0 };
        if (!hasTableFilter && scope != TransferScope.DataOnly)
        {
            psi.ArgumentList.Add("--routines");
            psi.ArgumentList.Add("--triggers");
            psi.ArgumentList.Add("--events");
        }

        if (scope == TransferScope.SchemaOnly)
            psi.ArgumentList.Add("--no-data");
        else if (scope == TransferScope.DataOnly)
            psi.ArgumentList.Add("--no-create-info");

        psi.ArgumentList.Add(includeDrop && scope != TransferScope.DataOnly ? "--add-drop-table" : "--skip-add-drop-table");

        if (profile.UseSsl)
        {
            var exeName = Path.GetFileName(dumpToolPath);
            psi.ArgumentList.Add(exeName.Contains("mariadb", StringComparison.OrdinalIgnoreCase)
                ? "--ssl"
                : "--ssl-mode=REQUIRED");
        }

        if (includeCreateDb && !hasTableFilter)
            psi.ArgumentList.Add("--databases");

        psi.ArgumentList.Add(databaseName);

        if (hasTableFilter)
        {
            foreach (var tbl in selectedTables!)
                psi.ArgumentList.Add(tbl.Name);
        }

        if (!string.IsNullOrEmpty(password))
            psi.Environment["MYSQL_PWD"] = password;
        return psi;
    }

    internal static ProcessStartInfo BuildMySqlClientStartInfo(
        string clientToolPath,
        ConnectionProfile profile,
        string? password,
        string targetDatabaseName,
        bool stopOnError)
    {
        var psi = new ProcessStartInfo
        {
            FileName = clientToolPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host);
        psi.ArgumentList.Add("-P");
        psi.ArgumentList.Add((profile.Port > 0 ? profile.Port : 3306).ToString());
        if (!string.IsNullOrWhiteSpace(profile.Username))
        {
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(profile.Username);
        }

        psi.ArgumentList.Add("--default-character-set=utf8mb4");

        if (!stopOnError)
            psi.ArgumentList.Add("--force");

        if (profile.UseSsl)
        {
            var exeName = Path.GetFileName(clientToolPath);
            psi.ArgumentList.Add(exeName.Contains("mariadb", StringComparison.OrdinalIgnoreCase)
                ? "--ssl"
                : "--ssl-mode=REQUIRED");
        }

        psi.ArgumentList.Add(targetDatabaseName);

        if (!string.IsNullOrEmpty(password))
            psi.Environment["MYSQL_PWD"] = password;
        return psi;
    }

    private static async Task StreamFileToStdinAsync(
        string filePath,
        bool isGzip,
        Stream stdin,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        await using var rawFs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        await using Stream input = isGzip
            ? new GZipStream(rawFs, CompressionMode.Decompress, leaveOpen: true)
            : rawFs;

        var buffer = new byte[65536];
        long totalLen = rawFs.Length;
        long totalDecompressed = 0;

        while (true)
        {
            int read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
                break;

            await stdin.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalDecompressed += read;

            double pct = totalLen > 0 ? Math.Clamp((double)rawFs.Position / totalLen * 100.0, 0, 99.0) : 0;
            progress?.Report(new TransferProgress(
                "Restoring SQL",
                $"Streaming SQL ({FormatBytes(totalDecompressed)})...",
                pct,
                BytesProcessed: totalDecompressed));
        }

        await stdin.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string> ReadStderrAsync(
        StreamReader stderr,
        List<string> warnings,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (!ct.IsCancellationRequested)
        {
            var line = await stderr.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

            sb.AppendLine(line);
            if (!string.IsNullOrWhiteSpace(line))
            {
                if (line.Contains("warning", StringComparison.OrdinalIgnoreCase))
                    warnings.Add(line.Trim());
                progress?.Report(new TransferProgress("CLI Output", line.Trim(), LogLine: line.Trim()));
            }
        }
        return sb.ToString();
    }

    private static async Task DrainStreamAsync(
        StreamReader reader,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;
            if (!string.IsNullOrWhiteSpace(line))
                progress?.Report(new TransferProgress("CLI Output", line.Trim(), LogLine: line.Trim()));
        }
    }

    private static void TryKillProcess(Process proc)
    {
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // Process may have already exited.
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return idx == 0 ? $"{bytes} B" : $"{value:F1} {units[idx]}";
    }
}
