using System.Text.Json.Serialization;

namespace DbSharper.Core.Models;

public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New Connection";
    public string? GroupId { get; set; }
    public DatabaseEngine Engine { get; set; } = DatabaseEngine.Sqlite;
    public EnvironmentKind Environment { get; set; } = EnvironmentKind.Development;
    public string? CustomColorHex { get; set; }
    public AccessMode AccessMode { get; set; } = AccessMode.ReadWriteSafe;

    // File-based (SQLite)
    public string FilePath { get; set; } = string.Empty;

    // Server-based (PostgreSQL, MySQL, MariaDB)
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string Database { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string? EncryptedPassword { get; set; }
    public bool PromptForPassword { get; set; }
    public bool UseSsl { get; set; }
    public string AdditionalParameters { get; set; } = string.Empty;

    public SshTunnelConfig? SshTunnel { get; set; }

    [JsonIgnore]
    public bool UsesSshTunnel => Engine != DatabaseEngine.Sqlite && SshTunnel is { Enabled: true };

    [JsonIgnore]
    public bool RequiresPasswordPromptOnConnect => Engine != DatabaseEngine.Sqlite
        && (PromptForPassword
            || (SshTunnel is
            {
                Enabled: true,
                PromptForSecret: true,
                AuthMethod: SshAuthMethod.Password or SshAuthMethod.PrivateKey
            }));

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedAtUtc { get; set; }

    public string GetAccentHex() => Environment switch
    {
        EnvironmentKind.Development => "#22C55E",
        EnvironmentKind.Staging => "#F59E0B",
        EnvironmentKind.Production => "#EF4444",
        EnvironmentKind.Custom when !string.IsNullOrWhiteSpace(CustomColorHex) => CustomColorHex!,
        _ => "#3B82F6"
    };

    public string GetDisplayEndpoint() => Engine == DatabaseEngine.Sqlite
        ? (string.IsNullOrWhiteSpace(FilePath) ? "(no file)" : Path.GetFileName(FilePath))
        : string.IsNullOrWhiteSpace(Database)
            ? $"{Host}:{Port}"
            : $"{Host}:{Port}/{Database}";

    public ConnectionProfile WithEndpoint(string host, int port)
    {
        var clone = Clone();
        clone.Host = host;
        clone.Port = port;
        clone.SshTunnel = null;
        return clone;
    }

    public ConnectionProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        GroupId = GroupId,
        Engine = Engine,
        Environment = Environment,
        CustomColorHex = CustomColorHex,
        AccessMode = AccessMode,
        FilePath = FilePath,
        Host = Host,
        Port = Port,
        Database = Database,
        Username = Username,
        EncryptedPassword = EncryptedPassword,
        PromptForPassword = PromptForPassword,
        UseSsl = UseSsl,
        AdditionalParameters = AdditionalParameters,
        SshTunnel = SshTunnel?.Clone(),
        CreatedAtUtc = CreatedAtUtc,
        LastConnectedAtUtc = LastConnectedAtUtc
    };
}
