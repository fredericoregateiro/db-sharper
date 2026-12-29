using System.Diagnostics;
using DbSharper.Core.Models;

namespace DbSharper.Core.Transfer;

public static class CliToolLocator
{
    public const string PgDumpKey = "pg_dump";
    public const string PgRestoreKey = "pg_restore";
    public const string PsqlKey = "psql";
    public const string MySqlDumpKey = "mysqldump";
    public const string MySqlClientKey = "mysql";
    public const string SshKey = "ssh";

    public static IReadOnlyList<CliToolStatus> DetectAll(CliToolsConfig? config = null) =>
    [
        DetectTool(PgDumpKey, config),
        DetectTool(PgRestoreKey, config),
        DetectTool(PsqlKey, config),
        DetectTool(MySqlDumpKey, config),
        DetectTool(MySqlClientKey, config),
        DetectTool(SshKey, config)
    ];

    public static CliToolStatus DetectTool(
        string toolKey,
        CliToolsConfig? config = null,
        DatabaseEngine? preferredEngine = null)
    {
        var displayName = GetDisplayName(toolKey);
        var customPath = GetCustomPath(toolKey, config);

        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var trimmed = customPath.Trim();
            if (File.Exists(trimmed))
            {
                var version = TryGetVersion(trimmed, toolKey);
                return new CliToolStatus(toolKey, displayName, true, trimmed, version, IsCustomPath: true);
            }

            return new CliToolStatus(toolKey, displayName, false, trimmed, "Custom path not found", IsCustomPath: true);
        }

        foreach (var candidateName in GetCandidateExecutableNames(toolKey, preferredEngine))
        {
            var found = FindExecutable(candidateName);
            if (found is not null)
            {
                var version = TryGetVersion(found, toolKey);
                return new CliToolStatus(toolKey, displayName, true, found, version, IsCustomPath: false);
            }
        }

        return new CliToolStatus(toolKey, displayName, false, null, null, IsCustomPath: false);
    }

    public static string GetDisplayName(string toolKey) => toolKey switch
    {
        PgDumpKey => "pg_dump (PostgreSQL Backup)",
        PgRestoreKey => "pg_restore (PostgreSQL Archive Restore)",
        PsqlKey => "psql (PostgreSQL SQL Restore)",
        MySqlDumpKey => "mysqldump / mariadb-dump (MySQL Backup)",
        MySqlClientKey => "mysql / mariadb (MySQL Restore)",
        SshKey => "ssh (OpenSSH Tunnel Client)",
        _ => toolKey
    };

    private static string? GetCustomPath(string toolKey, CliToolsConfig? config) => toolKey switch
    {
        PgDumpKey => config?.PgDumpPath,
        PgRestoreKey => config?.PgRestorePath,
        PsqlKey => config?.PsqlPath,
        MySqlDumpKey => config?.MySqlDumpPath,
        MySqlClientKey => config?.MySqlClientPath,
        SshKey => config?.SshPath,
        _ => null
    };

    private static IReadOnlyList<string> GetCandidateExecutableNames(string toolKey, DatabaseEngine? preferredEngine)
    {
        string ext = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        return toolKey switch
        {
            PgDumpKey => [$"pg_dump{ext}"],
            PgRestoreKey => [$"pg_restore{ext}"],
            PsqlKey => [$"psql{ext}"],
            MySqlDumpKey => preferredEngine == DatabaseEngine.MariaDb
                ? [$"mariadb-dump{ext}", $"mysqldump{ext}"]
                : [$"mysqldump{ext}", $"mariadb-dump{ext}"],
            MySqlClientKey => preferredEngine == DatabaseEngine.MariaDb
                ? [$"mariadb{ext}", $"mysql{ext}"]
                : [$"mysql{ext}", $"mariadb{ext}"],
            SshKey => [$"ssh{ext}"],
            _ => [$"{toolKey}{ext}"]
        };
    }

    private static string? FindExecutable(string exeName)
    {
        // 1. Search PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        // 2. Search well-known installation folders
        foreach (var dir in GetWellKnownSearchDirectories(exeName))
        {
            try
            {
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore inaccessible directories
            }
        }

        return null;
    }

    private static IEnumerable<string> GetWellKnownSearchDirectories(string exeName)
    {
        if (OperatingSystem.IsWindows())
        {
            if (exeName.StartsWith("ssh", StringComparison.OrdinalIgnoreCase))
            {
                var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
                if (!string.IsNullOrWhiteSpace(systemDir))
                    yield return Path.Combine(systemDir, "OpenSSH");

                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrWhiteSpace(programFiles))
                {
                    yield return Path.Combine(programFiles, "OpenSSH");
                    yield return Path.Combine(programFiles, "Git", "usr", "bin");
                }

                yield break;
            }

            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                if (exeName.StartsWith("pg_", StringComparison.OrdinalIgnoreCase)
                    || exeName.StartsWith("psql", StringComparison.OrdinalIgnoreCase))
                {
                    var pgRoot = Path.Combine(root, "PostgreSQL");
                    if (Directory.Exists(pgRoot))
                    {
                        foreach (var verDir in EnumerateSubdirectoriesDescending(pgRoot))
                            yield return Path.Combine(verDir, "bin");
                    }
                }
                else
                {
                    foreach (var mysqlDir in EnumerateMatchingDirectoriesDescending(root, "MySQL Server *"))
                        yield return Path.Combine(mysqlDir, "bin");

                    var mysqlNested = Path.Combine(root, "MySQL");
                    if (Directory.Exists(mysqlNested))
                    {
                        foreach (var mysqlDir in EnumerateMatchingDirectoriesDescending(mysqlNested, "MySQL Server *"))
                            yield return Path.Combine(mysqlDir, "bin");
                    }

                    foreach (var mariaDir in EnumerateMatchingDirectoriesDescending(root, "MariaDB *"))
                        yield return Path.Combine(mariaDir, "bin");
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
            yield return "/opt/homebrew/opt/libpq/bin";
            yield return "/opt/homebrew/opt/mysql-client/bin";
            yield return "/Applications/Postgres.app/Contents/Versions/latest/bin";
        }
        else
        {
            yield return "/usr/bin";
            yield return "/usr/local/bin";

            if (Directory.Exists("/usr/lib/postgresql"))
            {
                foreach (var verDir in EnumerateSubdirectoriesDescending("/usr/lib/postgresql"))
                    yield return Path.Combine(verDir, "bin");
            }
        }
    }

    private static IEnumerable<string> EnumerateSubdirectoriesDescending(string parent)
    {
        try
        {
            return Directory.GetDirectories(parent)
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> EnumerateMatchingDirectoriesDescending(string parent, string pattern)
    {
        try
        {
            return Directory.GetDirectories(parent, pattern)
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return [];
        }
    }

    private static string? TryGetVersion(string exePath, string toolKey)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.StartInfo.ArgumentList.Add(toolKey == SshKey ? "-V" : "--version");

            if (!proc.Start())
                return null;

            if (!proc.WaitForExit(2000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd();
            if (string.IsNullOrWhiteSpace(output))
                output = proc.StandardError.ReadToEnd();

            return output
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
