using DbSharper.Core.Models;

namespace DbSharper.Core.Providers;

public readonly record struct SqliteFileValidationResult(
    bool IsValid,
    string? NormalizedPath,
    string? ErrorMessage);

public static class SqliteFileHelper
{
    private static ReadOnlySpan<byte> SqliteHeaderMagic => "SQLite format 3\0"u8;

    public static IReadOnlyList<string> SupportedExtensions { get; } =
        [".sqlite", ".sqlite3", ".db", ".db3", ".s3db", ".sl3"];

    public static IReadOnlyList<string> ExplorerRegistrationExtensions { get; } =
        [".sqlite", ".sqlite3", ".db", ".db3"];

    public static IReadOnlyList<string> FilePickerPatterns { get; } =
        ["*.sqlite", "*.sqlite3", "*.db", "*.db3", "*.s3db", "*.sl3"];

    public static bool HasKnownSqliteExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext))
            return false;

        foreach (var supported in SupportedExtensions)
        {
            if (ext.Equals(supported, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string? TryNormalizeFilePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        var trimmed = rawPath.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed))
            return null;

        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsFile)
                trimmed = uri.LocalPath;
            else
                return null;
        }

        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool PathsEqual(string? pathA, string? pathB)
    {
        var normA = TryNormalizeFilePath(pathA);
        var normB = TryNormalizeFilePath(pathB);
        if (normA is null || normB is null)
            return false;

        var comparison = (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(normA, normB, comparison);
    }

    public static SqliteFileValidationResult ValidateFile(string? rawPath)
    {
        var normalized = TryNormalizeFilePath(rawPath);
        if (normalized is null)
            return new SqliteFileValidationResult(false, null, "Invalid file path.");

        if (Directory.Exists(normalized))
        {
            var dirName = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(dirName))
                dirName = normalized;
            return new SqliteFileValidationResult(false, null, $"Cannot open '{dirName}': directories are not SQLite database files.");
        }

        if (!File.Exists(normalized))
            return new SqliteFileValidationResult(false, null, $"SQLite database file not found: '{normalized}'.");

        var fileName = Path.GetFileName(normalized);
        try
        {
            using var stream = new FileStream(
                normalized,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length == 0)
            {
                return HasKnownSqliteExtension(normalized)
                    ? new SqliteFileValidationResult(true, normalized, null)
                    : new SqliteFileValidationResult(false, null, $"Cannot open '{fileName}': empty file does not have a SQLite extension.");
            }

            if (stream.Length < 16)
                return new SqliteFileValidationResult(false, null, $"Cannot open '{fileName}': not a valid SQLite 3 database file.");

            Span<byte> buffer = stackalloc byte[16];
            int read = stream.ReadAtLeast(buffer, 16, throwOnEndOfStream: false);
            if (read == 16 && buffer.SequenceEqual(SqliteHeaderMagic))
                return new SqliteFileValidationResult(true, normalized, null);

            return new SqliteFileValidationResult(false, null, $"Cannot open '{fileName}': not a valid SQLite 3 database file.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SqliteFileValidationResult(false, null, $"Cannot open '{fileName}': {ex.Message}");
        }
    }

    public static IReadOnlyList<string> ExtractFilePathsFromArgs(string[]? args)
    {
        if (args is null || args.Length == 0)
            return [];

        var results = new List<string>();
        bool endOfOptions = false;

        foreach (var rawArg in args)
        {
            if (string.IsNullOrWhiteSpace(rawArg))
                continue;

            var trimmed = rawArg.Trim();
            if (!endOfOptions)
            {
                if (trimmed == "--")
                {
                    endOfOptions = true;
                    continue;
                }

                // Skip CLI flags starting with '-' while preserving Unix paths starting with '/'.
                if (trimmed.StartsWith('-'))
                    continue;
            }

            var normalized = TryNormalizeFilePath(trimmed);
            if (normalized is null)
                continue;

            if (!results.Any(existing => PathsEqual(existing, normalized)))
                results.Add(normalized);
        }

        return results;
    }

    public static ConnectionProfile? FindMatchingProfile(IEnumerable<ConnectionProfile> profiles, string normalizedPath)
    {
        foreach (var profile in profiles)
        {
            if (profile.Engine == DatabaseEngine.Sqlite && PathsEqual(profile.FilePath, normalizedPath))
                return profile;
        }

        return null;
    }

    public static ConnectionProfile CreateDefaultProfile(string normalizedPath, IEnumerable<string> existingNames)
    {
        var baseName = Path.GetFileNameWithoutExtension(normalizedPath);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = Path.GetFileName(normalizedPath);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "SQLite Database";

        var usedNames = new HashSet<string>(
            existingNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var resolvedName = baseName;
        if (usedNames.Contains(resolvedName))
        {
            var parentDir = Path.GetDirectoryName(normalizedPath);
            var parentName = string.IsNullOrWhiteSpace(parentDir) ? null : Path.GetFileName(parentDir);
            if (!string.IsNullOrWhiteSpace(parentName))
            {
                var withParent = $"{baseName} ({parentName})";
                if (!usedNames.Contains(withParent))
                {
                    resolvedName = withParent;
                }
                else
                {
                    resolvedName = ResolveNumericSuffix(withParent, usedNames);
                }
            }
            else
            {
                resolvedName = ResolveNumericSuffix(baseName, usedNames);
            }
        }

        return new ConnectionProfile
        {
            Name = resolvedName,
            Engine = DatabaseEngine.Sqlite,
            Environment = EnvironmentKind.Development,
            AccessMode = AccessMode.ReadWriteSafe,
            FilePath = normalizedPath
        };
    }

    private static string ResolveNumericSuffix(string candidateBase, HashSet<string> usedNames)
    {
        int suffix = 2;
        while (usedNames.Contains($"{candidateBase} ({suffix})"))
            suffix++;
        return $"{candidateBase} ({suffix})";
    }
}
