using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;

namespace DbSharper.ViewModels;

public partial class ConnectionDialogViewModel : ObservableObject
{
    private readonly ConnectionProfile? _editingProfile;
    private readonly string? _existingDecryptedPassword;
    private readonly string? _existingDecryptedSshPassword;
    private readonly string? _existingDecryptedSshPassphrase;
    private readonly string? _sshExecutablePath;

    [ObservableProperty]
    public partial string Name { get; set; } = "Local Database";

    [ObservableProperty]
    public partial ConnectionGroupOption? SelectedGroup { get; set; }

    public ObservableCollection<ConnectionGroupOption> AvailableGroups { get; } = [];

    [ObservableProperty]
    public partial DatabaseEngine Engine { get; set; } = DatabaseEngine.Sqlite;

    [ObservableProperty]
    public partial EnvironmentKind Environment { get; set; } = EnvironmentKind.Development;

    [ObservableProperty]
    public partial string CustomColorHex { get; set; } = "#3B82F6";

    [ObservableProperty]
    public partial AccessMode AccessMode { get; set; } = AccessMode.ReadWriteSafe;

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Host { get; set; } = "localhost";

    [ObservableProperty]
    public partial int Port { get; set; } = 5432;

    [ObservableProperty]
    public partial string Database { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool PromptForPassword { get; set; }

    [ObservableProperty]
    public partial bool UseSsl { get; set; }

    [ObservableProperty]
    public partial string AdditionalParameters { get; set; } = string.Empty;

    // SSH Tunnel
    [ObservableProperty]
    public partial bool UseSshTunnel { get; set; }

    [ObservableProperty]
    public partial string SshHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SshPort { get; set; } = 22;

    [ObservableProperty]
    public partial string SshUsername { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SshAuthMethod SshAuthMethod { get; set; } = SshAuthMethod.AgentOrConfig;

    [ObservableProperty]
    public partial string SshPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SshPrivateKeyPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SshPassphrase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SshPromptForSecret { get; set; }

    [ObservableProperty]
    public partial SshHostKeyPolicy SshHostKeyPolicy { get; set; } = SshHostKeyPolicy.AcceptNew;

    [ObservableProperty]
    public partial string TestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    [ObservableProperty]
    public partial bool IsTestSuccess { get; set; }

    public bool IsSqlite => Engine == DatabaseEngine.Sqlite;
    public bool IsServerEngine => Engine != DatabaseEngine.Sqlite;
    public bool IsCustomEnvironment => Environment == EnvironmentKind.Custom;
    public string DatabasePlaceholder => Engine == DatabaseEngine.PostgreSql
        ? "postgres"
        : "optional (pick after connecting)";

    public bool IsSshAgentOrConfigAuth => SshAuthMethod == SshAuthMethod.AgentOrConfig;
    public bool IsSshPrivateKeyAuth => SshAuthMethod == SshAuthMethod.PrivateKey;
    public bool IsSshPasswordAuth => SshAuthMethod == SshAuthMethod.Password;
    public bool IsSshSecretAuth => SshAuthMethod is SshAuthMethod.Password or SshAuthMethod.PrivateKey;
    public string SshSecretPromptLabel => SshAuthMethod == SshAuthMethod.Password
        ? "Prompt for SSH password on connect"
        : "Prompt for key passphrase on connect";

    public IReadOnlyList<DatabaseEngine> AvailableEngines { get; } = Enum.GetValues<DatabaseEngine>();
    public IReadOnlyList<EnvironmentKind> AvailableEnvironments { get; } = Enum.GetValues<EnvironmentKind>();
    public IReadOnlyList<AccessMode> AvailableAccessModes { get; } = Enum.GetValues<AccessMode>();
    public IReadOnlyList<SshAuthMethod> AvailableSshAuthMethods { get; } = Enum.GetValues<SshAuthMethod>();
    public IReadOnlyList<SshHostKeyPolicy> AvailableSshHostKeyPolicies { get; } = Enum.GetValues<SshHostKeyPolicy>();

    public Func<Task<string?>>? BrowseSqliteFileAsync { get; set; }
    public Func<Task<string?>>? BrowseSshKeyFileAsync { get; set; }
    public Func<Task<ConnectionGroup?>>? CreateGroupAsync { get; set; }

    public ConnectionDialogViewModel(
        ConnectionProfile? existing = null,
        string? decryptedPassword = null,
        string? decryptedSshPassword = null,
        string? decryptedSshPassphrase = null,
        string? sshExecutablePath = null,
        IReadOnlyList<ConnectionGroup>? groups = null,
        string? initialGroupId = null)
    {
        _editingProfile = existing;
        _existingDecryptedPassword = decryptedPassword;
        _existingDecryptedSshPassword = decryptedSshPassword;
        _existingDecryptedSshPassphrase = decryptedSshPassphrase;
        _sshExecutablePath = sshExecutablePath;

        AvailableGroups.Add(new ConnectionGroupOption(null, "(No Group)"));
        if (groups is not null)
        {
            foreach (var group in groups)
                AvailableGroups.Add(new ConnectionGroupOption(group.Id, group.Name));
        }

        var preselectedGroupId = existing?.GroupId ?? initialGroupId;
        SelectedGroup = AvailableGroups.FirstOrDefault(g =>
                !string.IsNullOrWhiteSpace(preselectedGroupId)
                && string.Equals(g.Id, preselectedGroupId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableGroups[0];

        if (existing is not null)
        {
            Name = existing.Name;
            Engine = existing.Engine;
            Environment = existing.Environment;
            CustomColorHex = existing.CustomColorHex ?? "#3B82F6";
            AccessMode = existing.AccessMode;
            FilePath = existing.FilePath;
            Host = existing.Host;
            Port = existing.Port;
            Database = existing.Database;
            Username = existing.Username;
            Password = decryptedPassword ?? string.Empty;
            PromptForPassword = existing.PromptForPassword;
            UseSsl = existing.UseSsl;
            AdditionalParameters = existing.AdditionalParameters;

            if (existing.SshTunnel is { } ssh)
            {
                UseSshTunnel = ssh.Enabled;
                SshHost = ssh.Host;
                SshPort = ssh.Port > 0 ? ssh.Port : 22;
                SshUsername = ssh.Username;
                SshAuthMethod = ssh.AuthMethod;
                SshPassword = decryptedSshPassword ?? string.Empty;
                SshPrivateKeyPath = ssh.PrivateKeyPath;
                SshPassphrase = decryptedSshPassphrase ?? string.Empty;
                SshPromptForSecret = ssh.PromptForSecret;
                SshHostKeyPolicy = ssh.HostKeyPolicy;
            }
        }
    }

    partial void OnEngineChanged(DatabaseEngine value)
    {
        OnPropertyChanged(nameof(IsSqlite));
        OnPropertyChanged(nameof(IsServerEngine));
        OnPropertyChanged(nameof(DatabasePlaceholder));

        if (_editingProfile is null)
        {
            Port = value switch
            {
                DatabaseEngine.PostgreSql => 5432,
                DatabaseEngine.MySql or DatabaseEngine.MariaDb => 3306,
                _ => 0
            };
        }
    }

    partial void OnEnvironmentChanged(EnvironmentKind value)
    {
        OnPropertyChanged(nameof(IsCustomEnvironment));
    }

    partial void OnSshAuthMethodChanged(SshAuthMethod value)
    {
        OnPropertyChanged(nameof(IsSshAgentOrConfigAuth));
        OnPropertyChanged(nameof(IsSshPrivateKeyAuth));
        OnPropertyChanged(nameof(IsSshPasswordAuth));
        OnPropertyChanged(nameof(IsSshSecretAuth));
        OnPropertyChanged(nameof(SshSecretPromptLabel));
    }

    [RelayCommand]
    private async Task CreateNewGroupAsync()
    {
        if (CreateGroupAsync is null)
            return;

        var created = await CreateGroupAsync();
        if (created is null)
            return;

        var existingOption = AvailableGroups.FirstOrDefault(o =>
            string.Equals(o.Id, created.Id, StringComparison.OrdinalIgnoreCase));
        if (existingOption is null)
        {
            existingOption = new ConnectionGroupOption(created.Id, created.Name);
            AvailableGroups.Add(existingOption);
        }

        SelectedGroup = existingOption;
    }

    [RelayCommand]
    private async Task BrowseFileAsync()
    {
        if (BrowseSqliteFileAsync is null)
            return;
        var path = await BrowseSqliteFileAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            FilePath = path;
            if (Name == "Local Database")
                Name = Path.GetFileNameWithoutExtension(path);
        }
    }

    [RelayCommand]
    private async Task BrowseSshKeyAsync()
    {
        if (BrowseSshKeyFileAsync is null)
            return;
        var path = await BrowseSshKeyFileAsync();
        if (!string.IsNullOrWhiteSpace(path))
            SshPrivateKeyPath = path;
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsTesting = true;
        IsTestSuccess = false;
        TestStatus = UseSshTunnel && IsServerEngine
            ? "Opening SSH tunnel and testing connection..."
            : "Testing connection...";

        try
        {
            var profile = BuildProfile();
            var secrets = new ConnectionSecrets(
                DatabasePassword: Password,
                SshPassword: SshAuthMethod == SshAuthMethod.Password ? SshPassword : null,
                SshPassphrase: SshAuthMethod == SshAuthMethod.PrivateKey ? SshPassphrase : null,
                SshExecutablePath: _sshExecutablePath);
            var provider = DatabaseProviderFactory.Create(profile.Engine);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await provider.TestConnectionAsync(profile, secrets, cts.Token);
            IsTestSuccess = true;
            TestStatus = profile.UsesSshTunnel
                ? "SSH tunnel and database connection succeeded!"
                : "Connection succeeded!";
        }
        catch (Exception ex)
        {
            IsTestSuccess = false;
            TestStatus = $"Failed: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    public ConnectionProfile BuildProfile()
    {
        var profile = _editingProfile?.Clone() ?? new ConnectionProfile();
        profile.Name = string.IsNullOrWhiteSpace(Name) ? "Untitled Connection" : Name.Trim();
        profile.GroupId = SelectedGroup?.Id;
        profile.Engine = Engine;
        profile.Environment = Environment;
        profile.CustomColorHex = Environment == EnvironmentKind.Custom ? CustomColorHex.Trim() : null;
        profile.AccessMode = AccessMode;
        profile.FilePath = FilePath.Trim();
        profile.Host = Host.Trim();
        profile.Port = Port;
        profile.Database = Database.Trim();
        profile.Username = Username.Trim();
        profile.PromptForPassword = PromptForPassword;
        profile.UseSsl = UseSsl;
        profile.AdditionalParameters = AdditionalParameters.Trim();

        if (IsServerEngine && UseSshTunnel)
        {
            profile.SshTunnel = new SshTunnelConfig
            {
                Enabled = true,
                Host = SshHost.Trim(),
                Port = SshPort > 0 ? SshPort : 22,
                Username = SshUsername.Trim(),
                AuthMethod = SshAuthMethod,
                PrivateKeyPath = SshPrivateKeyPath.Trim(),
                PromptForSecret = SshAuthMethod is SshAuthMethod.Password or SshAuthMethod.PrivateKey && SshPromptForSecret,
                HostKeyPolicy = SshHostKeyPolicy
            };
        }
        else
        {
            profile.SshTunnel = null;
        }

        return profile;
    }

    public string? GetPlainPasswordOrNull() =>
        PromptForPassword || string.IsNullOrEmpty(Password) ? null : Password;

    public string? GetPlainSshPasswordOrNull() =>
        !UseSshTunnel || SshAuthMethod != SshAuthMethod.Password || SshPromptForSecret || string.IsNullOrEmpty(SshPassword)
            ? null
            : SshPassword;

    public string? GetPlainSshPassphraseOrNull() =>
        !UseSshTunnel || SshAuthMethod != SshAuthMethod.PrivateKey || SshPromptForSecret || string.IsNullOrEmpty(SshPassphrase)
            ? null
            : SshPassphrase;
}
