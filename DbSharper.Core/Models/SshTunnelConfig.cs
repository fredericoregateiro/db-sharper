using System.Text.Json.Serialization;

namespace DbSharper.Core.Models;

public sealed class SshTunnelConfig
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = string.Empty;
    public SshAuthMethod AuthMethod { get; set; } = SshAuthMethod.AgentOrConfig;
    public string? EncryptedPassword { get; set; }
    public string PrivateKeyPath { get; set; } = string.Empty;
    public string? EncryptedPassphrase { get; set; }
    public bool PromptForSecret { get; set; }
    public SshHostKeyPolicy HostKeyPolicy { get; set; } = SshHostKeyPolicy.AcceptNew;

    [JsonIgnore]
    public int EffectivePort => Port > 0 ? Port : 22;

    public SshTunnelConfig Clone() => new()
    {
        Enabled = Enabled,
        Host = Host,
        Port = Port,
        Username = Username,
        AuthMethod = AuthMethod,
        EncryptedPassword = EncryptedPassword,
        PrivateKeyPath = PrivateKeyPath,
        EncryptedPassphrase = EncryptedPassphrase,
        PromptForSecret = PromptForSecret,
        HostKeyPolicy = HostKeyPolicy
    };
}

public sealed record ConnectionSecrets(
    string? DatabasePassword = null,
    string? SshPassword = null,
    string? SshPassphrase = null,
    string? SshExecutablePath = null)
{
    public static readonly ConnectionSecrets Empty = new();
}
