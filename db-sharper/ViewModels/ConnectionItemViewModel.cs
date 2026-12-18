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

    public string Id => Profile.Id;
    public string Name => Profile.Name;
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
    public string Endpoint => Profile.GetDisplayEndpoint();
    public string FullEndpointDetail => Profile.Engine == DatabaseEngine.Sqlite
        ? (string.IsNullOrWhiteSpace(Profile.FilePath) ? "(no file path)" : Profile.FilePath)
        : string.IsNullOrWhiteSpace(Profile.Database)
            ? $"{Profile.Host}:{Profile.Port}"
            : $"{Profile.Host}:{Profile.Port}/{Profile.Database}";
    public string UsernameSummary => Profile.Engine == DatabaseEngine.Sqlite
        ? "Local file"
        : (string.IsNullOrWhiteSpace(Profile.Username) ? "(default user)" : $"User: {Profile.Username}");
    public string SecuritySummary => Profile.Engine == DatabaseEngine.Sqlite
        ? string.Empty
        : $"{(Profile.UseSsl ? "SSL" : "No SSL")} • {(Profile.PromptForPassword ? "Prompt password" : "Saved password")}";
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

    public void NotifyMetadataChanged()
    {
        _accentBrush = null;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(EngineBadge));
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
