using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public partial class ConnectionItemViewModel(ConnectionProfile profile) : ObservableObject
{
    private IBrush? _accentBrush;

    public ConnectionProfile Profile { get; } = profile;

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool IsPendingDelete { get; set; }

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    [ObservableProperty]
    public partial bool CanMoveUp { get; set; }

    [ObservableProperty]
    public partial bool CanMoveDown { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetBefore { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetAfter { get; set; }

    [ObservableProperty]
    public partial string? GroupName { get; set; }

    [ObservableProperty]
    public partial ConnectionGroupOption? SelectedGroupOption { get; set; }

    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string? GroupId => Profile.GroupId;
    public bool HasGroup => !string.IsNullOrWhiteSpace(GroupName);
    public string EngineBadge => Profile.Engine switch
    {
        DatabaseEngine.Sqlite => "SQLite",
        DatabaseEngine.PostgreSql => "PG",
        DatabaseEngine.MySql => "MySQL",
        DatabaseEngine.MariaDb => "MariaDB",
        _ => "DB"
    };
    public bool IsSqlite => Profile.Engine == DatabaseEngine.Sqlite;
    public bool IsPostgres => Profile.Engine == DatabaseEngine.PostgreSql;
    public bool IsMySql => Profile.Engine == DatabaseEngine.MySql;
    public bool IsMariaDb => Profile.Engine == DatabaseEngine.MariaDb;
    public bool UsesSshTunnel => Profile.UsesSshTunnel;
    public string Endpoint => Profile.GetDisplayEndpoint();
    public string FullEndpointDetail
    {
        get
        {
            if (Profile.Engine == DatabaseEngine.Sqlite)
                return string.IsNullOrWhiteSpace(Profile.FilePath) ? "(no file path)" : Profile.FilePath;

            var baseEndpoint = string.IsNullOrWhiteSpace(Profile.Database)
                ? $"{Profile.Host}:{Profile.Port}"
                : $"{Profile.Host}:{Profile.Port}/{Profile.Database}";

            if (Profile.UsesSshTunnel && Profile.SshTunnel is { } ssh)
            {
                var sshUser = string.IsNullOrWhiteSpace(ssh.Username) ? string.Empty : $"{ssh.Username}@";
                return $"{baseEndpoint} via ssh://{sshUser}{ssh.Host}:{ssh.EffectivePort}";
            }

            return baseEndpoint;
        }
    }
    public string UsernameSummary => Profile.Engine == DatabaseEngine.Sqlite
        ? "Local file"
        : (string.IsNullOrWhiteSpace(Profile.Username) ? "(default user)" : $"User: {Profile.Username}");
    public string SecuritySummary
    {
        get
        {
            if (Profile.Engine == DatabaseEngine.Sqlite)
                return string.Empty;

            var sslAndPw = $"{(Profile.UseSsl ? "SSL" : "No SSL")} • {(Profile.PromptForPassword ? "Prompt password" : "Saved password")}";
            return Profile.UsesSshTunnel ? $"SSH • {sslAndPw}" : sslAndPw;
        }
    }
    public bool HasSecuritySummary => !string.IsNullOrEmpty(SecuritySummary);
    public string LastConnectedText => Profile.LastConnectedAtUtc.HasValue
        ? $"Last connected {Profile.LastConnectedAtUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
        : "Never connected";
    public string ConnectButtonText => IsConnected ? "Disconnect" : "Connect";
    public string TestButtonText => IsTesting ? "Testing..." : "Test";
    public string EnvironmentLabel => Profile.Environment.ToString().ToUpperInvariant();
    public string AccessModeLabel => Profile.AccessMode switch
    {
        AccessMode.ReadOnly => "Read-Only",
        AccessMode.ReadWriteSafe => "Read/Write (Safe)",
        AccessMode.Full => "Full",
        _ => "Safe"
    };

    public IBrush AccentBrush => _accentBrush ??= new SolidColorBrush(Color.Parse(Profile.GetAccentHex()));

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));
    partial void OnIsTestingChanged(bool value) => OnPropertyChanged(nameof(TestButtonText));
    partial void OnGroupNameChanged(string? value) => OnPropertyChanged(nameof(HasGroup));

    public void NotifyMetadataChanged()
    {
        _accentBrush = null;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(GroupId));
        OnPropertyChanged(nameof(HasGroup));
        OnPropertyChanged(nameof(EngineBadge));
        OnPropertyChanged(nameof(UsesSshTunnel));
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(FullEndpointDetail));
        OnPropertyChanged(nameof(UsernameSummary));
        OnPropertyChanged(nameof(SecuritySummary));
        OnPropertyChanged(nameof(HasSecuritySummary));
        OnPropertyChanged(nameof(LastConnectedText));
        OnPropertyChanged(nameof(EnvironmentLabel));
        OnPropertyChanged(nameof(AccessModeLabel));
        OnPropertyChanged(nameof(AccentBrush));
    }
}
