using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Storage;

/// <summary>
/// Manages reading, writing, renaming, deleting, discovering, and migrating individual .sql script files on disk.
/// </summary>
public sealed class ScriptFileStore
{
    public const string ScratchFolderName = "_scratch";
    public const string ServerScopeFolderName = "_server";
    private const int MaxSegmentLength = 80;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] ExtraInvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private readonly object _ioLock = new();

    public static string SanitizeSegment(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        bool prevWasSpace = false;

        foreach (char ch in raw.Trim())
        {
            if (char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0 || Array.IndexOf(ExtraInvalidChars, ch) >= 0)
            {
                sb.Append('_');
                prevWasSpace = false;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (!prevWasSpace)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevWasSpace = false;
            }
        }

        var cleaned = sb.ToString().Trim().TrimEnd('.');
        if (cleaned.Length > MaxSegmentLength)
            cleaned = cleaned[..MaxSegmentLength].Trim().TrimEnd('.');

        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return fallback;

        int dotIdx = cleaned.IndexOf('.');
        var stem = dotIdx >= 0 ? cleaned[..dotIdx] : cleaned;
        if (WindowsReservedNames.Contains(stem))
        {
            cleaned = "_" + cleaned;
            if (cleaned.Length > MaxSegmentLength)
                cleaned = cleaned[..MaxSegmentLength].TrimEnd('.');
        }

        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    public static string SanitizeScriptBaseName(string? title, string fallback = "Query")
    {
        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4].Trim();

        return SanitizeSegment(trimmed, fallback);
    }

    public static string NormalizeRelativePath(string relativePath)
    {
        return relativePath.Replace('\\', '/').TrimStart('/');
    }

    public string EnsureConnectionFolderName(WorkspaceSession session, ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(profile);

        if (TryGetConnectionFolderName(session, profile.Id, out var existing) && !string.IsNullOrWhiteSpace(existing))
            return existing;

        var baseName = SanitizeSegment(profile.Name, "connection");
        var folderName = baseName;

        bool usedByOther = session.ConnectionFolderNames.Any(kv =>
            !string.Equals(kv.Key, profile.Id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(kv.Value, folderName, StringComparison.OrdinalIgnoreCase));

        if (usedByOther)
        {
            var shortId = profile.Id.Length >= 8 ? profile.Id[..8] : profile.Id;
            folderName = SanitizeSegment($"{baseName} ({shortId})", $"connection_{shortId}");
        }

        SetConnectionFolderName(session, profile.Id, folderName);
        return folderName;
    }

    public string GetScopeRelativeDirectory(WorkspaceSession session, DatabaseScopeKey scope, ConnectionProfile? profile)
    {
        if (scope.IsDisconnected)
            return ScratchFolderName;

        string connFolder;
        if (TryGetConnectionFolderName(session, scope.ConnectionId!, out var stored) && !string.IsNullOrWhiteSpace(stored))
            connFolder = stored;
        else if (profile is not null)
            connFolder = EnsureConnectionFolderName(session, profile);
        else
            connFolder = SanitizeSegment(scope.ConnectionId, "connection");

        var dbFolder = string.IsNullOrEmpty(scope.DatabaseName)
            ? ServerScopeFolderName
            : SanitizeSegment(scope.DatabaseName, "default");

        return $"{connFolder}/{dbFolder}";
    }

    public string ResolveFullPath(string scriptsRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(scriptsRoot))
            throw new ArgumentException("Scripts root directory cannot be empty.", nameof(scriptsRoot));
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));

        var rootFull = EnsureTrailingSeparator(Path.GetFullPath(scriptsRoot));
        var normalized = NormalizeRelativePath(relativePath).Replace('/', Path.DirectorySeparatorChar);
        var combinedFull = Path.GetFullPath(Path.Combine(rootFull, normalized));

        if (!combinedFull.StartsWith(rootFull, GetPathComparison()))
            throw new InvalidOperationException($"Script path escapes scripts directory: '{relativePath}'.");

        return combinedFull;
    }

    public string AllocateUniqueRelativePath(
        string scriptsRoot,
        string scopeRelativeDir,
        string tabTitle,
        ISet<string> reservedRelativePaths)
    {
        var dirNormalized = NormalizeRelativePath(scopeRelativeDir).TrimEnd('/');
        var baseName = SanitizeScriptBaseName(tabTitle);

        for (int suffix = 1; ; suffix++)
        {
            var fileName = suffix == 1 ? $"{baseName}.sql" : $"{baseName} ({suffix}).sql";
            var candidate = string.IsNullOrEmpty(dirNormalized) ? fileName : $"{dirNormalized}/{fileName}";

            if (reservedRelativePaths.Contains(candidate))
                continue;

            var fullPath = ResolveFullPath(scriptsRoot, candidate);
            if (File.Exists(fullPath))
                continue;

            reservedRelativePaths.Add(candidate);
            return candidate;
        }
    }

    public void WriteScript(string scriptsRoot, string relativePath, string sql)
    {
        lock (_ioLock)
        {
            var fullPath = ResolveFullPath(scriptsRoot, relativePath);
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var content = sql ?? string.Empty;
            var tempPath = fullPath + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content, Utf8NoBom);
                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                TryDeleteFileQuietly(tempPath);
                File.WriteAllText(fullPath, content, Utf8NoBom);
            }
        }
    }

    public bool TryReadScript(string scriptsRoot, string relativePath, out string sql)
    {
        lock (_ioLock)
        {
            string fullPath;
            try
            {
                fullPath = ResolveFullPath(scriptsRoot, relativePath);
            }
            catch
            {
                sql = string.Empty;
                return false;
            }

            if (!File.Exists(fullPath))
            {
                sql = string.Empty;
                return false;
            }

            sql = File.ReadAllText(fullPath, Encoding.UTF8);
            return true;
        }
    }

    public string RenameScript(
        string scriptsRoot,
        string currentRelativePath,
        string newTitle,
        ISet<string> reservedRelativePaths)
    {
        lock (_ioLock)
        {
            var normalizedCurrent = NormalizeRelativePath(currentRelativePath);
            var currentFull = ResolveFullPath(scriptsRoot, normalizedCurrent);

            int lastSlash = normalizedCurrent.LastIndexOf('/');
            var scopeDir = lastSlash >= 0 ? normalizedCurrent[..lastSlash] : string.Empty;
            var desiredBase = SanitizeScriptBaseName(newTitle);
            var desiredRelative = string.IsNullOrEmpty(scopeDir)
                ? $"{desiredBase}.sql"
                : $"{scopeDir}/{desiredBase}.sql";

            if (string.Equals(normalizedCurrent, desiredRelative, StringComparison.Ordinal))
                return normalizedCurrent;

            reservedRelativePaths.Remove(normalizedCurrent);

            // Handle case-only rename (for example on Windows case-insensitive NTFS).
            if (string.Equals(normalizedCurrent, desiredRelative, StringComparison.OrdinalIgnoreCase))
            {
                var desiredFull = ResolveFullPath(scriptsRoot, desiredRelative);
                if (File.Exists(currentFull))
                {
                    var tempPath = currentFull + $".ren_{Guid.NewGuid():N}";
                    File.Move(currentFull, tempPath);
                    File.Move(tempPath, desiredFull);
                }
                reservedRelativePaths.Add(desiredRelative);
                return desiredRelative;
            }

            var targetRelative = AllocateUniqueRelativePath(scriptsRoot, scopeDir, newTitle, reservedRelativePaths);
            var targetFull = ResolveFullPath(scriptsRoot, targetRelative);
            var targetParent = Path.GetDirectoryName(targetFull);
            if (!string.IsNullOrEmpty(targetParent))
                Directory.CreateDirectory(targetParent);

            if (File.Exists(currentFull))
                File.Move(currentFull, targetFull, overwrite: false);

            return targetRelative;
        }
    }

    public void DeleteScript(string scriptsRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return;

        lock (_ioLock)
        {
            string fullPath;
            try
            {
                fullPath = ResolveFullPath(scriptsRoot, relativePath);
            }
            catch
            {
                return;
            }

            if (File.Exists(fullPath))
                File.Delete(fullPath);

            PruneEmptyParentDirectories(scriptsRoot, Path.GetDirectoryName(fullPath));
        }
    }

    public void DeleteConnectionFolder(string scriptsRoot, string connectionFolderName)
    {
        if (string.IsNullOrWhiteSpace(connectionFolderName))
            return;

        lock (_ioLock)
        {
            string fullPath;
            try
            {
                fullPath = ResolveFullPath(scriptsRoot, connectionFolderName);
            }
            catch
            {
                return;
            }

            if (Directory.Exists(fullPath))
                Directory.Delete(fullPath, recursive: true);
        }
    }

    public bool TryRenameConnectionFolder(
        string scriptsRoot,
        WorkspaceSession session,
        ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(profile);

        lock (_ioLock)
        {
            if (!TryGetConnectionFolderName(session, profile.Id, out var oldFolder) || string.IsNullOrWhiteSpace(oldFolder))
            {
                EnsureConnectionFolderName(session, profile);
                return false;
            }

            var baseName = SanitizeSegment(profile.Name, "connection");
            var desiredFolder = baseName;

            bool usedByOther = session.ConnectionFolderNames.Any(kv =>
                !string.Equals(kv.Key, profile.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(kv.Value, desiredFolder, StringComparison.OrdinalIgnoreCase));

            if (usedByOther)
            {
                var shortId = profile.Id.Length >= 8 ? profile.Id[..8] : profile.Id;
                desiredFolder = SanitizeSegment($"{baseName} ({shortId})", $"connection_{shortId}");
            }

            if (string.Equals(oldFolder, desiredFolder, StringComparison.Ordinal))
                return false;

            var oldFull = ResolveFullPath(scriptsRoot, oldFolder);
            var newFull = ResolveFullPath(scriptsRoot, desiredFolder);

            bool isCaseOnly = string.Equals(oldFolder, desiredFolder, StringComparison.OrdinalIgnoreCase);
            if (!isCaseOnly && Directory.Exists(newFull))
            {
                var shortId = profile.Id.Length >= 8 ? profile.Id[..8] : profile.Id;
                desiredFolder = SanitizeSegment($"{baseName} ({shortId})", $"connection_{shortId}");
                newFull = ResolveFullPath(scriptsRoot, desiredFolder);
                if (string.Equals(oldFolder, desiredFolder, StringComparison.OrdinalIgnoreCase) || Directory.Exists(newFull))
                    return false;
            }

            if (Directory.Exists(oldFull))
            {
                try
                {
                    if (isCaseOnly)
                    {
                        var tempDir = oldFull + $"_ren_{Guid.NewGuid():N}";
                        Directory.Move(oldFull, tempDir);
                        Directory.Move(tempDir, newFull);
                    }
                    else
                    {
                        Directory.Move(oldFull, newFull);
                    }
                }
                catch
                {
                    return false;
                }
            }

            SetConnectionFolderName(session, profile.Id, desiredFolder);
            var oldPrefix = NormalizeRelativePath(oldFolder) + "/";
            var newPrefix = NormalizeRelativePath(desiredFolder) + "/";

            foreach (var workspace in session.Workspaces.Values)
            {
                if (!string.Equals(workspace.ConnectionId, profile.Id, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var tab in workspace.Tabs)
                {
                    if (string.IsNullOrWhiteSpace(tab.RelativeFilePath))
                        continue;

                    var normalizedTabPath = NormalizeRelativePath(tab.RelativeFilePath);
                    if (normalizedTabPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                        tab.RelativeFilePath = newPrefix + normalizedTabPath[oldPrefix.Length..];
                }
            }

            return true;
        }
    }

    public List<string> DiscoverUntrackedSqlFiles(
        string scriptsRoot,
        string scopeRelativeDir,
        ISet<string> trackedRelativePaths)
    {
        lock (_ioLock)
        {
            string scopeFull;
            try
            {
                scopeFull = ResolveFullPath(scriptsRoot, scopeRelativeDir);
            }
            catch
            {
                return [];
            }

            if (!Directory.Exists(scopeFull))
                return [];

            var rootFull = EnsureTrailingSeparator(Path.GetFullPath(scriptsRoot));
            var discovered = new List<string>();

            foreach (var file in Directory.EnumerateFiles(scopeFull, "*.sql", SearchOption.TopDirectoryOnly))
            {
                var rel = NormalizeRelativePath(Path.GetRelativePath(rootFull, file));
                if (!trackedRelativePaths.Contains(rel))
                    discovered.Add(rel);
            }

            discovered.Sort(StringComparer.OrdinalIgnoreCase);
            return discovered;
        }
    }

    public bool MigrateLegacySessionIfNeeded(
        WorkspaceSession session,
        string scriptsRoot,
        IReadOnlyList<ConnectionProfile> connections)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connections);

        if (session.Workspaces.Count > 0 || session.Tabs.Count == 0)
            return false;

        var activeProfile = string.IsNullOrWhiteSpace(session.ActiveConnectionId)
            ? null
            : connections.FirstOrDefault(c => string.Equals(c.Id, session.ActiveConnectionId, StringComparison.OrdinalIgnoreCase));

        DatabaseScopeKey targetScope;
        if (activeProfile is not null)
        {
            string? db = null;
            if (session.LastDatabasesByConnection.TryGetValue(activeProfile.Id, out var remembered)
                && !string.IsNullOrWhiteSpace(remembered))
            {
                db = remembered;
            }
            else if (!string.IsNullOrWhiteSpace(activeProfile.Database))
            {
                db = activeProfile.Database;
            }
            else if (activeProfile.Engine == DatabaseEngine.Sqlite && !string.IsNullOrWhiteSpace(activeProfile.FilePath))
            {
                db = Path.GetFileName(activeProfile.FilePath);
            }

            targetScope = DatabaseScopeKey.ForConnection(activeProfile.Id, db);
        }
        else
        {
            targetScope = DatabaseScopeKey.Disconnected;
        }

        var scopeDir = GetScopeRelativeDirectory(session, targetScope, activeProfile);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var migratedTabs = new List<SavedTabState>(session.Tabs.Count);

        foreach (var legacyTab in session.Tabs)
        {
            string? relPath = null;
            if (!string.IsNullOrWhiteSpace(legacyTab.Sql))
            {
                relPath = AllocateUniqueRelativePath(scriptsRoot, scopeDir, legacyTab.Title, reserved);
                WriteScript(scriptsRoot, relPath, legacyTab.Sql);
            }

            migratedTabs.Add(new SavedTabState
            {
                Id = string.IsNullOrWhiteSpace(legacyTab.Id) ? Guid.NewGuid().ToString("N") : legacyTab.Id,
                Title = string.IsNullOrWhiteSpace(legacyTab.Title) ? "Query 1" : legacyTab.Title,
                Sql = null,
                RelativeFilePath = relPath,
                ConnectionId = targetScope.ConnectionId,
                DatabaseName = targetScope.DatabaseName,
                BrowseSchema = legacyTab.BrowseSchema,
                BrowseTable = legacyTab.BrowseTable,
                RowLimit = legacyTab.RowLimit > 0 ? legacyTab.RowLimit : 500,
                ResultViewMode = legacyTab.ResultViewMode
            });
        }

        session.Workspaces[targetScope.ToStorageKey()] = new DatabaseTabWorkspace
        {
            ConnectionId = targetScope.ConnectionId,
            DatabaseName = targetScope.DatabaseName,
            ActiveTabIndex = Math.Clamp(session.ActiveTabIndex, 0, Math.Max(0, migratedTabs.Count - 1)),
            Tabs = migratedTabs
        };
        session.Tabs.Clear();
        return true;
    }

    public (bool Success, string Message, int MovedCount) MigrateScriptsDirectory(
        WorkspaceSession session,
        string oldScriptsRoot,
        string newScriptsRoot)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (string.IsNullOrWhiteSpace(newScriptsRoot))
            return (false, "Scripts directory cannot be empty.", 0);

        lock (_ioLock)
        {
            string oldFull;
            string newFull;
            try
            {
                oldFull = EnsureTrailingSeparator(Path.GetFullPath(oldScriptsRoot));
                newFull = EnsureTrailingSeparator(Path.GetFullPath(newScriptsRoot));
            }
            catch (Exception ex)
            {
                return (false, $"Invalid scripts directory path: {ex.Message}", 0);
            }

            var comparison = GetPathComparison();
            if (string.Equals(oldFull, newFull, comparison))
                return (true, "Scripts directory is already set to this folder.", 0);

            if (newFull.StartsWith(oldFull, comparison) || oldFull.StartsWith(newFull, comparison))
                return (false, "New scripts folder cannot be inside or contain the current scripts folder.", 0);

            try
            {
                Directory.CreateDirectory(newFull);
                var probe = Path.Combine(newFull, $".write_probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, string.Empty, Utf8NoBom);
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                return (false, $"Cannot write to selected folder: {ex.Message}", 0);
            }

            var filesToMove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var workspace in session.Workspaces.Values)
            {
                foreach (var tab in workspace.Tabs)
                {
                    if (!string.IsNullOrWhiteSpace(tab.RelativeFilePath))
                        filesToMove.Add(NormalizeRelativePath(tab.RelativeFilePath));
                }
            }

            if (Directory.Exists(oldFull))
            {
                var managedRoots = new HashSet<string>(session.ConnectionFolderNames.Values, StringComparer.OrdinalIgnoreCase)
                {
                    ScratchFolderName
                };

                foreach (var folder in managedRoots)
                {
                    if (string.IsNullOrWhiteSpace(folder))
                        continue;

                    var subDir = Path.Combine(oldFull, folder);
                    if (!Directory.Exists(subDir))
                        continue;

                    foreach (var file in Directory.EnumerateFiles(subDir, "*.sql", SearchOption.AllDirectories))
                        filesToMove.Add(NormalizeRelativePath(Path.GetRelativePath(oldFull, file)));
                }
            }

            var copiedPairs = new List<(string Source, string Destination)>();
            try
            {
                foreach (var relPath in filesToMove)
                {
                    var src = ResolveFullPath(oldFull, relPath);
                    if (!File.Exists(src))
                        continue;

                    var dst = ResolveFullPath(newFull, relPath);
                    var dstDir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dstDir))
                        Directory.CreateDirectory(dstDir);

                    File.Copy(src, dst, overwrite: true);
                    copiedPairs.Add((src, dst));
                }
            }
            catch (Exception ex)
            {
                return (false, $"Failed copying scripts to new folder: {ex.Message}", 0);
            }

            foreach (var (src, _) in copiedPairs)
            {
                try
                {
                    if (File.Exists(src))
                        File.Delete(src);
                    PruneEmptyParentDirectories(oldFull, Path.GetDirectoryName(src));
                }
                catch
                {
                    // Destination already has the verified copy; ignore source cleanup locks.
                }
            }

            return (true, $"Moved {copiedPairs.Count} script file(s) to {newFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}.", copiedPairs.Count);
        }
    }

    private static bool TryGetConnectionFolderName(WorkspaceSession session, string connectionId, out string folderName)
    {
        foreach (var kv in session.ConnectionFolderNames)
        {
            if (string.Equals(kv.Key, connectionId, StringComparison.OrdinalIgnoreCase))
            {
                folderName = kv.Value;
                return true;
            }
        }

        folderName = string.Empty;
        return false;
    }

    private static void SetConnectionFolderName(WorkspaceSession session, string connectionId, string folderName)
    {
        var existingKey = session.ConnectionFolderNames.Keys
            .FirstOrDefault(k => string.Equals(k, connectionId, StringComparison.OrdinalIgnoreCase));

        if (existingKey is not null && !string.Equals(existingKey, connectionId, StringComparison.Ordinal))
            session.ConnectionFolderNames.Remove(existingKey);

        session.ConnectionFolderNames[connectionId] = folderName;
    }

    private static void PruneEmptyParentDirectories(string scriptsRoot, string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
            return;

        var rootFull = EnsureTrailingSeparator(Path.GetFullPath(scriptsRoot));
        var comparison = GetPathComparison();
        var current = Path.GetFullPath(startDirectory);

        while (true)
        {
            var currentWithSep = EnsureTrailingSeparator(current);
            if (string.Equals(currentWithSep, rootFull, comparison) || !currentWithSep.StartsWith(rootFull, comparison))
                break;

            if (!Directory.Exists(current))
                break;

            if (Directory.EnumerateFileSystemEntries(current).Any())
                break;

            Directory.Delete(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
                break;
            current = parent;
        }
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure for transient .tmp files.
        }
    }

    private static string EnsureTrailingSeparator(string path)
    {
        if (path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
            return path;

        return path + Path.DirectorySeparatorChar;
    }

    private static StringComparison GetPathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
