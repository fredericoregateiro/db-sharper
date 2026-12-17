using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;

namespace DbSharper.ViewModels;

public partial class ConnectionDialogViewModel : ObservableObject
{
    private readonly ConnectionProfile? _editingProfile;
    private readonly string? _existingDecryptedPassword;

    [ObservableProperty]
    public partial string Name { get; set; } = "Local Database";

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

    public IReadOnlyList<DatabaseEngine> AvailableEngines { get; } = Enum.GetValues<DatabaseEngine>();
    public IReadOnlyList<EnvironmentKind> AvailableEnvironments { get; } = Enum.GetValues<EnvironmentKind>();
    public IReadOnlyList<AccessMode> AvailableAccessModes { get; } = Enum.GetValues<AccessMode>();

    public Func<Task<string?>>? BrowseSqliteFileAsync { get; set; }

    public ConnectionDialogViewModel(ConnectionProfile? existing = null, string? decryptedPassword = null)
    {
        _editingProfile = existing;
        _existingDecryptedPassword = decryptedPassword;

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
    private async Task TestConnectionAsync()
    {
        IsTesting = true;
        IsTestSuccess = false;
        TestStatus = "Testing connection...";

        try
        {
            var profile = BuildProfile();
            var provider = DatabaseProviderFactory.Create(profile.Engine);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await provider.TestConnectionAsync(profile, Password, cts.Token);
            IsTestSuccess = true;
            TestStatus = "Connection succeeded!";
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
        return profile;
    }

    public string? GetPlainPasswordOrNull() =>
        PromptForPassword || string.IsNullOrEmpty(Password) ? null : Password;
}
