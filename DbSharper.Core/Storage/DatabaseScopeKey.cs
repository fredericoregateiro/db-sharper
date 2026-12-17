namespace DbSharper.Core.Storage;

/// <summary>
/// Identifies the connection and database scope that owns a set of open script tabs.
/// </summary>
public readonly record struct DatabaseScopeKey
{
    public const string DisconnectedStorageKey = "__disconnected__";
    public const string ServerLevelMarker = "__server__";
    private const string KeySeparator = "::";

    public string? ConnectionId { get; }
    public string DatabaseName { get; }

    public bool IsDisconnected => string.IsNullOrEmpty(ConnectionId);

    private DatabaseScopeKey(string? connectionId, string? databaseName)
    {
        ConnectionId = string.IsNullOrWhiteSpace(connectionId) ? null : connectionId.Trim();
        DatabaseName = ConnectionId is null || string.IsNullOrWhiteSpace(databaseName)
            ? string.Empty
            : databaseName.Trim();
    }

    public static DatabaseScopeKey Disconnected => default;

    public static DatabaseScopeKey ForConnection(string connectionId, string? databaseName = null)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
            throw new ArgumentException("Connection ID cannot be empty.", nameof(connectionId));

        return new DatabaseScopeKey(connectionId, databaseName);
    }

    public string ToStorageKey()
    {
        if (IsDisconnected)
            return DisconnectedStorageKey;

        return string.IsNullOrEmpty(DatabaseName)
            ? $"{ConnectionId}{KeySeparator}{ServerLevelMarker}"
            : $"{ConnectionId}{KeySeparator}{DatabaseName.ToLowerInvariant()}";
    }

    public static bool TryParse(string? key, out DatabaseScopeKey scope)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            scope = Disconnected;
            return false;
        }

        var trimmed = key.Trim();
        if (trimmed.Equals(DisconnectedStorageKey, StringComparison.OrdinalIgnoreCase))
        {
            scope = Disconnected;
            return true;
        }

        int sepIdx = trimmed.IndexOf(KeySeparator, StringComparison.Ordinal);
        if (sepIdx <= 0)
        {
            scope = Disconnected;
            return false;
        }

        var connId = trimmed[..sepIdx].Trim();
        var dbPart = trimmed[(sepIdx + KeySeparator.Length)..].Trim();
        if (string.IsNullOrEmpty(connId))
        {
            scope = Disconnected;
            return false;
        }

        scope = dbPart.Equals(ServerLevelMarker, StringComparison.OrdinalIgnoreCase)
            ? new DatabaseScopeKey(connId, null)
            : new DatabaseScopeKey(connId, dbPart);
        return true;
    }

    public bool Equals(DatabaseScopeKey other) =>
        string.Equals(ConnectionId, other.ConnectionId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(DatabaseName, other.DatabaseName, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ConnectionId, StringComparer.OrdinalIgnoreCase);
        hash.Add(DatabaseName, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public override string ToString() => ToStorageKey();
}
