using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DbSharper.Core.Models;

namespace DbSharper.Core.Storage;

public sealed class AppStorageService
{
    private const int MaxHistoryEntries = 1000;
    private readonly string _rootDirectory;
    private readonly object _ioLock = new();

    public string RootDirectory => _rootDirectory;
    public string DefaultScriptsDirectory => Path.Combine(_rootDirectory, "scripts");
    public ISecretProtector SecretProtector { get; }

    public string GetEffectiveScriptsDirectory(AppSettings settings) =>
        string.IsNullOrWhiteSpace(settings.ScriptsDirectory)
            ? DefaultScriptsDirectory
            : settings.ScriptsDirectory.Trim();

    public AppStorageService(string? rootDirectory = null, ISecretProtector? secretProtector = null)
    {
        _rootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "db-sharper");
        SecretProtector = secretProtector ?? new PlatformSecretProtector(_rootDirectory);
    }

    public List<ConnectionProfile> LoadConnections() =>
        LoadOrDefault("connections.json", DbSharperJsonContext.Default.ListConnectionProfile) ?? [];

    public void SaveConnections(List<ConnectionProfile> connections) =>
        Save("connections.json", connections, DbSharperJsonContext.Default.ListConnectionProfile);

    public List<QueryHistoryEntry> LoadHistory() =>
        LoadOrDefault("history.json", DbSharperJsonContext.Default.ListQueryHistoryEntry) ?? [];

    public void SaveHistory(List<QueryHistoryEntry> history)
    {
        var trimmed = history.Count > MaxHistoryEntries
            ? history.Take(MaxHistoryEntries).ToList()
            : history;
        Save("history.json", trimmed, DbSharperJsonContext.Default.ListQueryHistoryEntry);
    }

    public WorkspaceSession LoadSession() =>
        LoadOrDefault("session.json", DbSharperJsonContext.Default.WorkspaceSession) ?? new WorkspaceSession();

    public void SaveSession(WorkspaceSession session) =>
        Save("session.json", session, DbSharperJsonContext.Default.WorkspaceSession);

    public AppSettings LoadSettings() =>
        (LoadOrDefault("settings.json", DbSharperJsonContext.Default.AppSettings) ?? new AppSettings()).Normalize();

    public void SaveSettings(AppSettings settings) =>
        Save("settings.json", settings, DbSharperJsonContext.Default.AppSettings);

    public string? DecryptPassword(ConnectionProfile profile)
    {
        if (string.IsNullOrEmpty(profile.EncryptedPassword))
            return null;

        try
        {
            return SecretProtector.Unprotect(profile.EncryptedPassword);
        }
        catch
        {
            return null;
        }
    }

    public void SetEncryptedPassword(ConnectionProfile profile, string? plainPassword)
    {
        profile.EncryptedPassword = string.IsNullOrEmpty(plainPassword)
            ? null
            : SecretProtector.Protect(plainPassword);
    }

    private T? LoadOrDefault<T>(string fileName, JsonTypeInfo<T> typeInfo)
    {
        lock (_ioLock)
        {
            var path = Path.Combine(_rootDirectory, fileName);
            if (!File.Exists(path))
                return default;

            try
            {
                var json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                    return default;
                return JsonSerializer.Deserialize(json, typeInfo);
            }
            catch
            {
                return default;
            }
        }
    }

    private void Save<T>(string fileName, T value, JsonTypeInfo<T> typeInfo)
    {
        lock (_ioLock)
        {
            Directory.CreateDirectory(_rootDirectory);
            var path = Path.Combine(_rootDirectory, fileName);
            var tempPath = path + ".tmp";
            var json = JsonSerializer.Serialize(value, typeInfo);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
    }
}
