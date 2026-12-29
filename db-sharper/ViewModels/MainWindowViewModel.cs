using System.Collections.ObjectModel;
using System.Runtime;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Export;
using DbSharper.Core.Maintenance;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using DbSharper.Core.Storage;
using DbSharper.Core.Transfer;
using DbSharper.Core.Updates;
using DbSharper.Theming;

namespace DbSharper.ViewModels;

public sealed record DatabaseOptionViewModel(string Name, bool IsSelected);

public partial class MainWindowViewModel : ObservableObject
{
    private readonly AppStorageService _storage;
    private readonly ScriptFileStore _scriptStore = new();
    private readonly GitHubUpdateService _updateService = new();
    private readonly AppVersion _currentAppVersion = AppVersionHelper.GetCurrentVersion();
    private readonly Dictionary<string, string> _lastDatabasesByConnection = new(StringComparer.OrdinalIgnoreCase);
    private WorkspaceSession _workspaceSession = new();
    private DatabaseScopeKey _activeWorkspaceScope = DatabaseScopeKey.Disconnected;
    private int _queryCounter = 1;
    private bool _isLoadingState;
    private bool _isSwitchingWorkspace;
    private CancellationTokenSource? _autoSaveCts;
    private CancellationTokenSource? _schemaFilterCts;
    private SchemaSearchIndex? _schemaSearchIndex;
    private readonly SemaphoreSlim _openSqliteFileGate = new(1, 1);
    private string? _pendingStartupFilePath;
    private const int AutoSaveDebounceMs = 600;
    private const int SchemaFilterDebounceMs = 50;
    private const int OffThreadSearchTableThreshold = 500;
    private const int OffThreadSearchColumnThreshold = 10_000;
    private const int AutoExpandMaxMatchedTables = 25;

    public bool HasCompletedStartup { get; private set; }

    private SettingsViewModel? _settings;
    private bool _historyLoaded;
    private FontFamily? _editorFontFamilyCache;
    private string? _editorFontFamilyCacheKey;
    private FontFamily? _jsonEditorFontFamilyCache;
    private string? _jsonEditorFontFamilyCacheKey;
    private FontFamily? _resultGridFontFamilyCache;
    private string? _resultGridFontFamilyCacheKey;
    private IBrush? _environmentBannerBrushCache;
    private string? _environmentBannerHexCache;
    private IBrush? _topBarBackgroundBrushCache;
    private IBrush? _topBarBorderBrushCache;
    private IBrush? _topBarForegroundBrushCache;
    private IBrush? _topBarSecondaryForegroundBrushCache;
    private string? _topBarChromeCacheKey;

    public AppStorageService Storage => _storage;
    public IDatabaseSession? ActiveSession { get; private set; }
    public ConnectionProfile? ActiveProfile => ActiveSession?.Profile;
    public DatabaseSchema? CurrentSchema { get; private set; }
    internal SchemaSearchIndex? SchemaSearchIndex => _schemaSearchIndex;
    public CommandPaletteViewModel CommandPalette { get; }

    public ObservableCollection<ConnectionGroupItemViewModel> ConnectionGroups { get; } = [];
    public ObservableCollection<ConnectionItemViewModel> Connections { get; } = [];
    public BulkObservableCollection<ConnectionTreeRowViewModel> ConnectionTree { get; } = [];
    public ObservableCollection<QuickConnectionRowViewModel> FilteredQuickConnectionRows { get; } = [];
    public ObservableCollection<string> AvailableDatabases { get; } = [];
    public ObservableCollection<DatabaseOptionViewModel> FilteredDatabases { get; } = [];
    public BulkObservableCollection<SchemaTreeNodeViewModel> SchemaTree { get; } = [];
    public ObservableCollection<QueryTabViewModel> Tabs { get; } = [];
    public ObservableCollection<QueryHistoryEntry> FilteredHistory { get; } = [];
    private readonly List<QueryHistoryEntry> _allHistory = [];
    private bool _isSyncingConnectionSelection;

    public IReadOnlyList<string> ThemeNames { get; } = ThemeManager.Palettes.Select(p => p.Name).ToList();

    [ObservableProperty]
    public partial ConnectionItemViewModel? SelectedConnection { get; set; }

    [ObservableProperty]
    public partial ConnectionTreeRowViewModel? SelectedConnectionTreeRow { get; set; }

    [ObservableProperty]
    public partial QueryTabViewModel? ActiveTab { get; set; }

    [ObservableProperty]
    public partial string SchemaFilter { get; set; } = string.Empty;

    public bool HasSchemaFilter => !string.IsNullOrEmpty(SchemaFilter);

    [ObservableProperty]
    public partial string HistoryFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowHistoryDrawer { get; set; }

    [ObservableProperty]
    public partial string SelectedThemeName { get; set; } = AppSettings.DefaultThemeName;

    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    [ObservableProperty]
    public partial string EditorFontFamilyName { get; set; } = AppSettings.DefaultEditorFontFamily;

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = AppSettings.DefaultEditorFontSize;

    [ObservableProperty]
    public partial string JsonEditorFontFamilyName { get; set; } = AppSettings.DefaultJsonEditorFontFamily;

    [ObservableProperty]
    public partial double JsonEditorFontSize { get; set; } = AppSettings.DefaultJsonEditorFontSize;

    [ObservableProperty]
    public partial string ResultGridFontFamilyName { get; set; } = AppSettings.DefaultResultGridFontFamily;

    [ObservableProperty]
    public partial double ResultGridFontSize { get; set; } = AppSettings.DefaultResultGridFontSize;

    [ObservableProperty]
    public partial string CsvSeparator { get; set; } = AppSettings.DefaultCsvSeparator;

    [ObservableProperty]
    public partial CsvEncoding CsvEncoding { get; set; } = AppSettings.DefaultCsvEncoding;

    [ObservableProperty]
    public partial bool CsvQuoteTextColumns { get; set; } = AppSettings.DefaultCsvQuoteTextColumns;

    [ObservableProperty]
    public partial bool QuoteAutocompleteIdentifiers { get; set; } = AppSettings.DefaultQuoteAutocompleteIdentifiers;

    [ObservableProperty]
    public partial string? ScriptsDirectory { get; set; }

    [ObservableProperty]
    public partial string? DefaultBackupDirectory { get; set; }

    [ObservableProperty]
    public partial bool UseLowMemoryRenderer { get; set; }

    [ObservableProperty]
    public partial bool CheckForUpdatesOnStartup { get; set; } = true;

    [ObservableProperty]
    public partial string? SkippedUpdateVersion { get; set; }

    [ObservableProperty]
    public partial UpdateCheckResult? AvailableUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingForUpdates { get; set; }

    [ObservableProperty]
    public partial string LastUpdateStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsUpdateStatusError { get; set; }

    [ObservableProperty]
    public partial bool IsUpdateBannerDismissed { get; set; }

    public AppVersion CurrentAppVersion => _currentAppVersion;
    public string CurrentAppVersionDisplay => _currentAppVersion.ToDisplayString();
    public string CurrentPlatformLabel => ReleaseAssetSelector.GetPlatformLabel(
        ReleaseAssetSelector.GetCurrentPlatform(),
        ReleaseAssetSelector.GetCurrentArchitecture());
    public string GitHubReleasesUrl => GitHubUpdateService.ReleasesPageUrl;
    public bool HasAvailableUpdate => AvailableUpdate?.IsUpdateAvailable == true;
    public bool ShowUpdateBanner => HasAvailableUpdate && !IsUpdateBannerDismissed;
    public bool HasSkippedUpdateVersion => !string.IsNullOrWhiteSpace(SkippedUpdateVersion);
    public bool HasLastUpdateStatus => !string.IsNullOrWhiteSpace(LastUpdateStatusMessage);
    public string UpdateBadgeLabel => AvailableUpdate?.LatestRelease is { } rel
        ? $"Update {rel.Version.ToDisplayString()}"
        : string.Empty;
    public string UpdateBannerText => AvailableUpdate?.LatestRelease is { } rel
        ? $"DbSharper {rel.Version.ToDisplayString()} is available (current: {CurrentAppVersionDisplay})."
        : string.Empty;

    public CliToolsConfig CliTools { get; private set; } = new();

    public string EffectiveScriptsDirectory => string.IsNullOrWhiteSpace(ScriptsDirectory)
        ? _storage.DefaultScriptsDirectory
        : ScriptsDirectory.Trim();
    public bool IsCustomScriptsDirectory => !string.IsNullOrWhiteSpace(ScriptsDirectory);
    public string EffectiveBackupDirectory => string.IsNullOrWhiteSpace(DefaultBackupDirectory)
        ? Path.Combine(_storage.RootDirectory, "backups")
        : DefaultBackupDirectory.Trim();
    public bool IsCustomBackupDirectory => !string.IsNullOrWhiteSpace(DefaultBackupDirectory);

    public FontFamily EditorFontFamily
    {
        get
        {
            if (_editorFontFamilyCache is null || !string.Equals(_editorFontFamilyCacheKey, EditorFontFamilyName, StringComparison.Ordinal))
            {
                _editorFontFamilyCacheKey = EditorFontFamilyName;
                _editorFontFamilyCache = FontHelper.BuildFontFamily(EditorFontFamilyName, FontHelper.EditorFallbackStack);
            }
            return _editorFontFamilyCache;
        }
    }

    public FontFamily JsonEditorFontFamily
    {
        get
        {
            if (_jsonEditorFontFamilyCache is null || !string.Equals(_jsonEditorFontFamilyCacheKey, JsonEditorFontFamilyName, StringComparison.Ordinal))
            {
                _jsonEditorFontFamilyCacheKey = JsonEditorFontFamilyName;
                _jsonEditorFontFamilyCache = FontHelper.BuildFontFamily(JsonEditorFontFamilyName, FontHelper.EditorFallbackStack);
            }
            return _jsonEditorFontFamilyCache;
        }
    }

    public FontFamily ResultGridFontFamily
    {
        get
        {
            if (_resultGridFontFamilyCache is null || !string.Equals(_resultGridFontFamilyCacheKey, ResultGridFontFamilyName, StringComparison.Ordinal))
            {
                _resultGridFontFamilyCacheKey = ResultGridFontFamilyName;
                _resultGridFontFamilyCache = FontHelper.BuildFontFamily(ResultGridFontFamilyName, FontHelper.GridFallbackStack);
            }
            return _resultGridFontFamilyCache;
        }
    }
    public CsvExportOptions CsvExportOptions => new(CsvSeparator, CsvEncoding, CsvQuoteTextColumns);

    [ObservableProperty]
    public partial string GlobalStatus { get; set; } = "Ready — connect to a database or create a demo SQLite DB";

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    public partial bool IsSidebarVisible { get; set; } = true;

    [ObservableProperty]
    public partial string ActiveDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DatabaseFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConnectionQuickFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSwitchingDatabase { get; set; }

    public bool HasActiveConnection => ActiveSession is not null;
    public bool SupportsDatabaseSwitching => ActiveSession?.SupportsDatabaseSwitching == true;
    public bool HasActiveDatabase => !string.IsNullOrWhiteSpace(ActiveDatabase);
    public bool IsDatabasePromptState => HasActiveConnection && SupportsDatabaseSwitching && !HasActiveDatabase;
    public bool HasAvailableDatabases => AvailableDatabases.Count > 0;
    public bool HasFilteredDatabases => FilteredDatabases.Count > 0;
    public bool HasFilteredQuickConnections => FilteredQuickConnectionRows.Any(r => r.IsConnection);

    public string QuickConnectionLabel => ActiveProfile?.Name ?? "Select connection";
    public string QuickDatabaseLabel => ActiveProfile is null
        ? string.Empty
        : HasActiveDatabase
            ? ActiveDatabase
            : SupportsDatabaseSwitching
                ? "Select database"
                : Path.GetFileName(ActiveProfile.FilePath);

    public DatabaseEngine? ActiveEffectiveEngine => ActiveSession?.EffectiveEngine;
    public bool IsActiveMariaDb => ActiveEffectiveEngine == DatabaseEngine.MariaDb;
    public bool IsActiveMySql => ActiveEffectiveEngine == DatabaseEngine.MySql;
    public bool IsActivePostgres => ActiveEffectiveEngine == DatabaseEngine.PostgreSql;
    public bool IsActiveSqlite => ActiveEffectiveEngine == DatabaseEngine.Sqlite;

    public bool IsModeReadOnly => ActiveProfile?.AccessMode == AccessMode.ReadOnly;
    public bool IsModeReadWrite => ActiveProfile?.AccessMode == AccessMode.ReadWriteSafe;
    public bool IsModeFull => ActiveProfile?.AccessMode == AccessMode.Full;
    public string QuickAccessModeLabel => ActiveProfile?.AccessMode switch
    {
        AccessMode.ReadOnly => "Read-only",
        AccessMode.ReadWriteSafe => "Read-write",
        AccessMode.Full => "Full access",
        _ => "Read-write"
    };

    public string ActiveConnectionTitle => ActiveProfile is null
        ? "Not connected"
        : !string.IsNullOrWhiteSpace(ActiveDatabase) && ActiveProfile.Engine != DatabaseEngine.Sqlite
            ? $"{ActiveProfile.Name}  •  {ActiveProfile.Host}:{ActiveProfile.Port}/{ActiveDatabase}"
            : $"{ActiveProfile.Name}  •  {ActiveProfile.GetDisplayEndpoint()}";
    public string ActiveEnvironmentBadge => ActiveProfile?.Environment.ToString().ToUpperInvariant() ?? "OFFLINE";
    public string ActiveAccessModeBadge => ActiveProfile is null
        ? "—"
        : ActiveProfile.AccessMode switch
        {
            AccessMode.ReadOnly => "READ-ONLY",
            AccessMode.ReadWriteSafe => "SAFE R/W",
            AccessMode.Full => "FULL ACCESS",
            _ => "SAFE"
        };
    public IBrush EnvironmentBannerBrush
    {
        get
        {
            var hex = ActiveProfile?.GetAccentHex() ?? "#334155";
            if (_environmentBannerBrushCache is null || !string.Equals(_environmentBannerHexCache, hex, StringComparison.Ordinal))
            {
                _environmentBannerHexCache = hex;
                var color = Color.TryParse(hex, out var parsed) ? parsed : Color.Parse("#3B82F6");
                _environmentBannerBrushCache = new SolidColorBrush(color);
            }
            return _environmentBannerBrushCache;
        }
    }

    public IBrush TopBarBackgroundBrush
    {
        get
        {
            EnsureTopBarChromeBrushes();
            return _topBarBackgroundBrushCache!;
        }
    }

    public IBrush TopBarBorderBrush
    {
        get
        {
            EnsureTopBarChromeBrushes();
            return _topBarBorderBrushCache!;
        }
    }

    public IBrush TopBarForegroundBrush
    {
        get
        {
            EnsureTopBarChromeBrushes();
            return _topBarForegroundBrushCache!;
        }
    }

    public IBrush TopBarSecondaryForegroundBrush
    {
        get
        {
            EnsureTopBarChromeBrushes();
            return _topBarSecondaryForegroundBrushCache!;
        }
    }

    private void EnsureTopBarChromeBrushes()
    {
        var palette = ThemeManager.CurrentPalette;
        var key = $"{HasActiveConnection}|{ActiveProfile?.GetAccentHex() ?? "offline"}|{palette.Name}";
        if (_topBarBackgroundBrushCache is not null && string.Equals(_topBarChromeCacheKey, key, StringComparison.Ordinal))
            return;

        _topBarChromeCacheKey = key;

        if (!HasActiveConnection)
        {
            _topBarBackgroundBrushCache = new SolidColorBrush(palette.PanelHeaderBg);
            _topBarBorderBrushCache = new SolidColorBrush(palette.BorderSubtle);
            _topBarForegroundBrushCache = new SolidColorBrush(palette.TextPrimary);
            _topBarSecondaryForegroundBrushCache = new SolidColorBrush(palette.TextSecondary);
            return;
        }

        var isLightTheme = palette.BaseVariant == Avalonia.Styling.ThemeVariant.Light;
        var chrome = ConnectionChromePalette.FromAccentHex(ActiveProfile?.GetAccentHex(), isLightTheme);
        _topBarBackgroundBrushCache = new SolidColorBrush(Color.FromRgb(chrome.Background.R, chrome.Background.G, chrome.Background.B));
        _topBarBorderBrushCache = new SolidColorBrush(Color.FromRgb(chrome.Border.R, chrome.Border.G, chrome.Border.B));
        _topBarForegroundBrushCache = new SolidColorBrush(Color.FromRgb(chrome.Foreground.R, chrome.Foreground.G, chrome.Foreground.B));
        _topBarSecondaryForegroundBrushCache = new SolidColorBrush(Color.FromRgb(chrome.SecondaryForeground.R, chrome.SecondaryForeground.G, chrome.SecondaryForeground.B));
    }

    private void NotifyTopBarChromeChanged()
    {
        _topBarChromeCacheKey = null;
        OnPropertyChanged(nameof(TopBarBackgroundBrush));
        OnPropertyChanged(nameof(TopBarBorderBrush));
        OnPropertyChanged(nameof(TopBarForegroundBrush));
        OnPropertyChanged(nameof(TopBarSecondaryForegroundBrush));
    }

    // UI dialog hooks injected by MainWindow
    public Func<ConnectionDialogViewModel, Task<ConnectionProfile?>>? ShowConnectionDialogAsync { get; set; }
    public Func<GroupNameDialogViewModel, Task<string?>>? ShowGroupNameDialogAsync { get; set; }
    public Func<string, bool, bool, string, Task<CredentialsPromptResult?>>? PromptCredentialsAsync { get; set; }
    public Func<string, string, Task<bool>>? ConfirmSqlPreviewAsync { get; set; }
    public Func<string, string, string, Task<bool>>? ConfirmDestructiveSqlAsync { get; set; }
    public Func<string, string, Task<string?>>? PickSaveExportPathAsync { get; set; }
    public Func<string, Task<string?>>? PickDemoDbSavePathAsync { get; set; }
    public Func<Task<string?>>? PickOpenSqliteFileAsync { get; set; }
    public Func<string, Task>? CopyTextToClipboardAsync { get; set; }
    public Func<string, Task<string?>>? PickFolderAsync { get; set; }
    public Func<string, string?, Task<string?>>? PickExecutablePathAsync { get; set; }
    public Func<BackupDatabaseDialogViewModel, Task>? ShowBackupDialogAsync { get; set; }
    public Func<RestoreBackupDialogViewModel, Task<bool>>? ShowRestoreDialogAsync { get; set; }
    public Func<CopyDatabaseDialogViewModel, Task<bool>>? ShowCopyDatabaseDialogAsync { get; set; }
    public Func<DatabaseMaintenanceDialogViewModel, Task>? ShowMaintenanceDialogAsync { get; set; }
    public Func<UpdateDialogViewModel, Task>? ShowUpdateDialogAsync { get; set; }
    public Action? ShutdownForUpdate { get; set; }
    public Action<string, bool>? OpenPathInExplorer { get; set; }

    public MainWindowViewModel() : this(new AppStorageService())
    {
    }

    public MainWindowViewModel(AppStorageService storage)
    {
        _storage = storage;
        CommandPalette = new CommandPaletteViewModel(this);
        ConnectionGroups.CollectionChanged += (_, _) =>
        {
            if (!_isLoadingState)
                RefreshConnectionGroupsAndTree();
        };
        Connections.CollectionChanged += (_, _) =>
        {
            RefreshConnectionOrderState();
            if (!_isLoadingState)
                RefreshConnectionGroupsAndTree();
        };
        LoadInitialState();
    }

    public SettingsViewModel GetOrCreateSettings() => _settings ??= new SettingsViewModel(this);

    public void ReleaseSettings()
    {
        if (_settings is null)
            return;

        _settings.Dispose();
        _settings = null;
    }

    private void LoadInitialState()
    {
        _isLoadingState = true;
        try
        {
            var settings = _storage.LoadSettings();
            SelectedThemeName = settings.ThemeName;
            ShowHistoryDrawer = settings.ShowHistoryDrawer;
            EditorFontFamilyName = settings.EditorFontFamily;
            EditorFontSize = settings.EditorFontSize;
            JsonEditorFontFamilyName = settings.JsonEditorFontFamily;
            JsonEditorFontSize = settings.JsonEditorFontSize;
            ResultGridFontFamilyName = settings.ResultGridFontFamily;
            ResultGridFontSize = settings.ResultGridFontSize;
            CsvSeparator = settings.CsvSeparator;
            CsvEncoding = settings.CsvEncoding;
            CsvQuoteTextColumns = settings.CsvQuoteTextColumns;
            QuoteAutocompleteIdentifiers = settings.QuoteAutocompleteIdentifiers;
            ScriptsDirectory = settings.ScriptsDirectory;
            DefaultBackupDirectory = settings.DefaultBackupDirectory;
            UseLowMemoryRenderer = settings.UseLowMemoryRenderer;
            CheckForUpdatesOnStartup = settings.CheckForUpdatesOnStartup;
            SkippedUpdateVersion = settings.SkippedUpdateVersion;
            CliTools = settings.CliTools.Clone();
            ThemeManager.ApplyTheme(SelectedThemeName);

            foreach (var group in _storage.LoadConnectionGroups())
                ConnectionGroups.Add(new ConnectionGroupItemViewModel(group));

            foreach (var profile in _storage.LoadConnections())
                Connections.Add(new ConnectionItemViewModel(profile));

            _workspaceSession = _storage.LoadSession();
            if (_workspaceSession.CollapsedConnectionGroupIds is { Count: > 0 })
            {
                var collapsed = new HashSet<string>(_workspaceSession.CollapsedConnectionGroupIds, StringComparer.OrdinalIgnoreCase);
                foreach (var groupVm in ConnectionGroups)
                    groupVm.IsExpanded = !collapsed.Contains(groupVm.Id);
            }

            if (ConnectionGrouping.SanitizeOrphanedGroupIds(
                ConnectionGroups.Select(g => g.Group),
                Connections.Select(c => c.Profile)))
            {
                PersistConnections();
            }

            RefreshConnectionOrderState();
            RefreshConnectionGroupsAndTree();

            if (ShowHistoryDrawer)
            {
                EnsureHistoryLoaded();
                RebuildFilteredHistory();
            }

            if (_workspaceSession.LastDatabasesByConnection is { Count: > 0 })
            {
                foreach (var kv in _workspaceSession.LastDatabasesByConnection)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        _lastDatabasesByConnection[kv.Key] = kv.Value;
                }
            }

            if (_scriptStore.MigrateLegacySessionIfNeeded(
                _workspaceSession,
                EffectiveScriptsDirectory,
                [.. Connections.Select(c => c.Profile)]))
            {
                _storage.SaveSession(_workspaceSession);
            }

            LoadWorkspaceIntoTabs(DatabaseScopeKey.Disconnected, profile: null, settings.DefaultRowLimit);
        }
        finally
        {
            _isLoadingState = false;
        }
    }

    public void EnqueueStartupFile(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _pendingStartupFilePath = path;
    }

    public async Task InitializeStartupConnectionAsync()
    {
        HasCompletedStartup = true;
        if (!string.IsNullOrWhiteSpace(_pendingStartupFilePath))
        {
            var path = _pendingStartupFilePath;
            _pendingStartupFilePath = null;
            await OpenSqliteFileAsync(path);
            return;
        }

        await RestoreLastConnectionIfSafeAsync();
    }

    public async Task RestoreLastConnectionIfSafeAsync()
    {
        if (string.IsNullOrWhiteSpace(_workspaceSession.ActiveConnectionId))
            return;

        var conn = Connections.FirstOrDefault(c => c.Id == _workspaceSession.ActiveConnectionId);
        if (conn is not null && !conn.Profile.RequiresPasswordPromptOnConnect)
            await ConnectAsync(conn);
    }

    public void PersistSettings()
    {
        var settings = _storage.LoadSettings();
        settings.ThemeName = SelectedThemeName;
        settings.ShowHistoryDrawer = ShowHistoryDrawer;
        settings.EditorFontFamily = EditorFontFamilyName;
        settings.EditorFontSize = EditorFontSize;
        settings.JsonEditorFontFamily = JsonEditorFontFamilyName;
        settings.JsonEditorFontSize = JsonEditorFontSize;
        settings.ResultGridFontFamily = ResultGridFontFamilyName;
        settings.ResultGridFontSize = ResultGridFontSize;
        settings.CsvSeparator = CsvSeparator;
        settings.CsvEncoding = CsvEncoding;
        settings.CsvQuoteTextColumns = CsvQuoteTextColumns;
        settings.QuoteAutocompleteIdentifiers = QuoteAutocompleteIdentifiers;
        settings.ScriptsDirectory = ScriptsDirectory;
        settings.DefaultBackupDirectory = DefaultBackupDirectory;
        settings.UseLowMemoryRenderer = UseLowMemoryRenderer;
        settings.CheckForUpdatesOnStartup = CheckForUpdatesOnStartup;
        settings.SkippedUpdateVersion = SkippedUpdateVersion;
        settings.CliTools = CliTools.Clone();
        settings.Normalize();
        _storage.SaveSettings(settings);
    }

    public void SaveSession()
    {
        CancelPendingAutoSave();
        FlushDirtyTabs();
        SnapshotCurrentScopeIntoSession();
        PersistSettings();
        _storage.SaveSession(_workspaceSession);
        if (_historyLoaded)
            _storage.SaveHistory(_allHistory);
    }

    partial void OnSelectedThemeNameChanged(string value)
    {
        ThemeManager.ApplyTheme(value);
        NotifyTopBarChromeChanged();
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnUseLowMemoryRendererChanged(bool value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnCheckForUpdatesOnStartupChanged(bool value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnSkippedUpdateVersionChanged(string? value)
    {
        OnPropertyChanged(nameof(HasSkippedUpdateVersion));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnAvailableUpdateChanged(UpdateCheckResult? value)
    {
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(UpdateBadgeLabel));
        OnPropertyChanged(nameof(UpdateBannerText));
    }

    partial void OnIsUpdateBannerDismissedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowUpdateBanner));
    }

    partial void OnLastUpdateStatusMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasLastUpdateStatus));
    }

    public async Task CheckForUpdatesOnStartupAsync()
    {
        if (!CheckForUpdatesOnStartup)
            return;

        try
        {
            await Task.Delay(2000);
            var result = await _updateService.CheckForUpdatesAsync(_currentAppVersion);
            if (!result.IsUpdateAvailable || result.LatestRelease is null)
                return;

            if (IsVersionSkipped(result.LatestRelease.TagName, result.LatestRelease.Version))
                return;

            AvailableUpdate = result;
            IsUpdateBannerDismissed = false;
            IsUpdateStatusError = false;
            LastUpdateStatusMessage = $"Update available: {result.LatestRelease.Version.ToDisplayString()}";
        }
        catch
        {
            // Ignore errors during silent background startup check.
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesManuallyAsync()
    {
        if (IsCheckingForUpdates)
            return;

        IsCheckingForUpdates = true;
        IsUpdateStatusError = false;
        LastUpdateStatusMessage = "Checking GitHub releases...";

        try
        {
            var result = await _updateService.CheckForUpdatesAsync(_currentAppVersion);
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.LatestRelease is not null:
                    AvailableUpdate = result;
                    IsUpdateBannerDismissed = false;
                    IsUpdateStatusError = false;
                    LastUpdateStatusMessage = $"Update available: {result.LatestRelease.Version.ToDisplayString()}";
                    break;

                case UpdateCheckStatus.UpToDate:
                    AvailableUpdate = null;
                    IsUpdateStatusError = false;
                    LastUpdateStatusMessage = $"You're up to date ({CurrentAppVersionDisplay}).";
                    break;

                case UpdateCheckStatus.NoReleasesFound:
                    AvailableUpdate = null;
                    IsUpdateStatusError = false;
                    LastUpdateStatusMessage = result.ErrorMessage ?? "No published releases were found on GitHub.";
                    break;

                default:
                    IsUpdateStatusError = true;
                    LastUpdateStatusMessage = result.ErrorMessage ?? "Could not check for updates.";
                    break;
            }
        }
        catch (Exception ex)
        {
            IsUpdateStatusError = true;
            LastUpdateStatusMessage = $"Could not check for updates: {ex.Message}";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    public async Task OpenUpdateDialogAsync()
    {
        if (AvailableUpdate is not { IsUpdateAvailable: true } update || ShowUpdateDialogAsync is null)
            return;

        using var dialogVm = new UpdateDialogViewModel(
            update,
            _updateService,
            onSkipVersion: SkipUpdateVersion,
            onRevealInFolder: path => OpenPathInExplorer?.Invoke(path, true),
            onShutdownForUpdate: ShutdownForUpdate);

        await ShowUpdateDialogAsync(dialogVm);
    }

    [RelayCommand]
    private void DismissUpdateBanner() => IsUpdateBannerDismissed = true;

    [RelayCommand]
    private void SkipAvailableUpdate()
    {
        if (AvailableUpdate?.LatestRelease is { } release)
            SkipUpdateVersion(release.TagName);
    }

    public void SkipUpdateVersion(string versionTag)
    {
        if (string.IsNullOrWhiteSpace(versionTag))
            return;

        var trimmed = versionTag.Trim();
        SkippedUpdateVersion = trimmed;
        AvailableUpdate = null;
        IsUpdateBannerDismissed = true;
        IsUpdateStatusError = false;
        LastUpdateStatusMessage = $"Skipped {trimmed}.";
    }

    [RelayCommand]
    public void ClearSkippedUpdateVersion()
    {
        SkippedUpdateVersion = null;
        IsUpdateStatusError = false;
        LastUpdateStatusMessage = string.Empty;
    }

    private bool IsVersionSkipped(string tagName, AppVersion releaseVersion)
    {
        if (string.IsNullOrWhiteSpace(SkippedUpdateVersion))
            return false;

        var skipped = SkippedUpdateVersion.Trim();
        if (string.Equals(skipped, tagName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (AppVersion.TryParse(skipped, out var skippedVersion))
            return skippedVersion == releaseVersion;

        return false;
    }

    partial void OnShowHistoryDrawerChanged(bool value)
    {
        if (value)
        {
            EnsureHistoryLoaded();
            RebuildFilteredHistory();
        }
        else
        {
            FilteredHistory.Clear();
        }

        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnEditorFontFamilyNameChanged(string value)
    {
        OnPropertyChanged(nameof(EditorFontFamily));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnEditorFontSizeChanged(double value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnJsonEditorFontFamilyNameChanged(string value)
    {
        OnPropertyChanged(nameof(JsonEditorFontFamily));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnJsonEditorFontSizeChanged(double value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnResultGridFontFamilyNameChanged(string value)
    {
        OnPropertyChanged(nameof(ResultGridFontFamily));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnResultGridFontSizeChanged(double value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnCsvSeparatorChanged(string value)
    {
        OnPropertyChanged(nameof(CsvExportOptions));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnCsvEncodingChanged(CsvEncoding value)
    {
        OnPropertyChanged(nameof(CsvExportOptions));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnCsvQuoteTextColumnsChanged(bool value)
    {
        OnPropertyChanged(nameof(CsvExportOptions));
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnQuoteAutocompleteIdentifiersChanged(bool value)
    {
        if (!_isLoadingState)
            PersistSettings();
    }

    partial void OnScriptsDirectoryChanged(string? value)
    {
        OnPropertyChanged(nameof(EffectiveScriptsDirectory));
        OnPropertyChanged(nameof(IsCustomScriptsDirectory));
        foreach (var tab in Tabs)
            tab.NotifyFilePathChanged();
    }

    partial void OnDefaultBackupDirectoryChanged(string? value)
    {
        OnPropertyChanged(nameof(EffectiveBackupDirectory));
        OnPropertyChanged(nameof(IsCustomBackupDirectory));
        if (!_isLoadingState)
            PersistSettings();
    }

    public void UpdateCliTools(CliToolsConfig updated)
    {
        CliTools = updated.Clone().Normalize();
        PersistSettings();
    }

    partial void OnSchemaFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasSchemaFilter));
        ScheduleSchemaTreeUpdate();
    }

    [RelayCommand]
    private void ClearSchemaFilter() => SchemaFilter = string.Empty;
    partial void OnHistoryFilterChanged(string value) => RebuildFilteredHistory();
    partial void OnDatabaseFilterChanged(string value) => RebuildFilteredDatabases();
    partial void OnConnectionQuickFilterChanged(string value) => RebuildFilteredQuickConnections();
    partial void OnActiveDatabaseChanged(string value) => NotifyConnectionMetadataChanged();

    partial void OnSelectedConnectionTreeRowChanged(ConnectionTreeRowViewModel? value)
    {
        if (_isSyncingConnectionSelection)
            return;

        _isSyncingConnectionSelection = true;
        try
        {
            SelectedConnection = value?.Connection;
        }
        finally
        {
            _isSyncingConnectionSelection = false;
        }
    }

    partial void OnSelectedConnectionChanged(ConnectionItemViewModel? value)
    {
        if (_isSyncingConnectionSelection)
            return;

        _isSyncingConnectionSelection = true;
        try
        {
            SelectedConnectionTreeRow = value is null
                ? null
                : ConnectionTree.FirstOrDefault(r => r.Connection is not null && ReferenceEquals(r.Connection, value));
        }
        finally
        {
            _isSyncingConnectionSelection = false;
        }
    }

    [RelayCommand]
    public void OpenCommandPalette() => CommandPalette.Open(CommandPaletteScope.All);

    public void OpenCommandPaletteInScope(CommandPaletteScope scope) => CommandPalette.Open(scope);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    [RelayCommand]
    private void AddNewTab()
    {
        var tab = new QueryTabViewModel(this, $"Query {_queryCounter++}");
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    [RelayCommand]
    private Task OpenBackupDialogAsync() => OpenBackupDialogForAsync(null, null);

    [RelayCommand]
    private Task OpenRestoreDialogAsync() => OpenRestoreDialogForAsync(null, null);

    [RelayCommand]
    private Task OpenCopyDatabaseDialogAsync() => OpenCopyDatabaseDialogForAsync(null, null);

    public async Task OpenBackupDialogForAsync(ConnectionItemViewModel? preselectedConnection, string? preselectedDatabase)
    {
        if (ShowBackupDialogAsync is null)
            return;

        if (Connections.Count == 0)
        {
            GlobalStatus = "Create or connect to a database first before running a backup.";
            return;
        }

        var conn = preselectedConnection ?? Connections.FirstOrDefault(c => c.IsConnected) ?? SelectedConnection ?? Connections.FirstOrDefault();
        var db = !string.IsNullOrWhiteSpace(preselectedDatabase)
            ? preselectedDatabase
            : (conn?.IsConnected == true ? ActiveDatabase : conn?.Profile.Database);

        var vm = new BackupDatabaseDialogViewModel(_storage, Connections, CliTools, EffectiveBackupDirectory, conn, db)
        {
            PromptCredentialsAsync = PromptCredentialsAsync,
            OpenPathInExplorer = OpenPathInExplorer
        };

        await ShowBackupDialogAsync(vm);
    }

    public async Task OpenRestoreDialogForAsync(ConnectionItemViewModel? preselectedConnection, string? preselectedDatabase)
    {
        if (ShowRestoreDialogAsync is null)
            return;

        if (Connections.Count == 0)
        {
            GlobalStatus = "Create a target connection first before restoring a backup.";
            return;
        }

        var conn = preselectedConnection ?? Connections.FirstOrDefault(c => c.IsConnected) ?? SelectedConnection ?? Connections.FirstOrDefault();
        var db = !string.IsNullOrWhiteSpace(preselectedDatabase)
            ? preselectedDatabase
            : (conn?.IsConnected == true ? ActiveDatabase : conn?.Profile.Database);

        var vm = new RestoreBackupDialogViewModel(_storage, Connections, CliTools, conn, db)
        {
            PromptCredentialsAsync = PromptCredentialsAsync,
            ConfirmDestructiveSqlAsync = ConfirmDestructiveSqlAsync
        };

        var succeeded = await ShowRestoreDialogAsync(vm);
        if (succeeded)
        {
            GlobalStatus = $"Backup restored into '{vm.TargetDatabaseName}'.";
            if (!string.IsNullOrWhiteSpace(vm.TargetConnectionId) && vm.TargetConnectionId == ActiveProfile?.Id)
                await RefreshConnectionContextAsync();
        }
    }

    public async Task OpenCopyDatabaseDialogForAsync(ConnectionItemViewModel? preselectedSourceConnection, string? preselectedSourceDatabase)
    {
        if (ShowCopyDatabaseDialogAsync is null)
            return;

        if (Connections.Count == 0)
        {
            GlobalStatus = "Create database connections first before copying a database.";
            return;
        }

        var conn = preselectedSourceConnection ?? Connections.FirstOrDefault(c => c.IsConnected) ?? SelectedConnection ?? Connections.FirstOrDefault();
        var db = !string.IsNullOrWhiteSpace(preselectedSourceDatabase)
            ? preselectedSourceDatabase
            : (conn?.IsConnected == true ? ActiveDatabase : conn?.Profile.Database);

        var vm = new CopyDatabaseDialogViewModel(_storage, Connections, CliTools, conn, db)
        {
            PromptCredentialsAsync = PromptCredentialsAsync,
            ConfirmDestructiveSqlAsync = ConfirmDestructiveSqlAsync
        };

        var succeeded = await ShowCopyDatabaseDialogAsync(vm);
        if (succeeded)
        {
            GlobalStatus = $"Copied database '{vm.SourceDatabase}' → '{vm.TargetDatabase}'.";
            if (!string.IsNullOrWhiteSpace(vm.TargetConnectionId) && vm.TargetConnectionId == ActiveProfile?.Id)
                await RefreshConnectionContextAsync();
        }
    }

    public async Task RunMaintenanceOperationAsync(
        ConnectionItemViewModel? connection,
        string? targetDatabase,
        string? schemaName,
        string? tableName,
        MaintenanceOperationDescriptor operation)
    {
        if (connection is null || ShowMaintenanceDialogAsync is null)
            return;

        if (connection.Profile.AccessMode == AccessMode.ReadOnly && operation.Safety != MaintenanceSafety.ReadOnly)
        {
            GlobalStatus = $"Blocked: '{operation.DisplayName}' requires write access (connection is Read-Only).";
            return;
        }

        var effectiveEngine = connection.IsConnected
            ? (ActiveEffectiveEngine ?? connection.Profile.Engine)
            : connection.Profile.Engine;

        var dbName = effectiveEngine == DatabaseEngine.Sqlite
            ? (string.IsNullOrWhiteSpace(connection.Profile.FilePath) ? null : Path.GetFileName(connection.Profile.FilePath))
            : (!string.IsNullOrWhiteSpace(targetDatabase)
                ? targetDatabase.Trim()
                : (connection.IsConnected ? ActiveDatabase : connection.Profile.Database));

        var previewReq = new DatabaseMaintenanceRequest
        {
            Profile = connection.Profile,
            EffectiveEngine = effectiveEngine,
            DatabaseName = dbName,
            SchemaName = schemaName,
            TableName = tableName,
            Operation = operation
        };

        var previewSql = DatabaseMaintenanceCatalog.BuildPreviewSql(previewReq);
        if (operation.Safety == MaintenanceSafety.HeavyConfirmation
            && connection.Profile.AccessMode == AccessMode.ReadWriteSafe
            && ConfirmDestructiveSqlAsync is not null)
        {
            var confirmed = await ConfirmDestructiveSqlAsync(
                connection.EnvironmentLabel,
                $"{operation.DisplayName}: {operation.Description}",
                previewSql);
            if (!confirmed)
            {
                GlobalStatus = $"{operation.DisplayName} cancelled.";
                return;
            }
        }

        var secrets = await ResolveConnectionSecretsAsync(connection);
        if (secrets is null)
            return;

        var request = new DatabaseMaintenanceRequest
        {
            Profile = connection.Profile,
            EffectiveEngine = effectiveEngine,
            Password = secrets.DatabasePassword,
            Secrets = secrets,
            DatabaseName = dbName,
            SchemaName = schemaName,
            TableName = tableName,
            Operation = operation
        };

        var dialogVm = new DatabaseMaintenanceDialogViewModel(request, CopyTextToClipboardAsync);
        await ShowMaintenanceDialogAsync(dialogVm);

        if (dialogVm.LastResult is { } res)
        {
            GlobalStatus = $"{operation.DisplayName}: {res.Summary}";
            if (res.ShouldRefreshSchema
                && connection.IsConnected
                && ActiveProfile?.Id == connection.Id
                && (effectiveEngine == DatabaseEngine.Sqlite
                    || string.Equals(dbName, ActiveDatabase, StringComparison.OrdinalIgnoreCase)))
            {
                await RefreshSchemaAsync();
            }
        }
    }

    public async Task TestConnectionFromMenuAsync(ConnectionItemViewModel? item)
    {
        if (item is null || item.IsTesting)
            return;

        item.IsTesting = true;
        GlobalStatus = $"Testing connection to '{item.Name}'...";
        try
        {
            var (_, message) = await TestConnectionProfileAsync(item);
            GlobalStatus = message;
        }
        finally
        {
            item.IsTesting = false;
        }
    }

    [RelayCommand]
    private void CloseTab(QueryTabViewModel? tab)
    {
        if (tab is null)
            return;

        int idx = Tabs.IndexOf(tab);
        if (idx < 0)
            return;

        tab.IsFileDirty = false;
        if (!string.IsNullOrWhiteSpace(tab.RelativeFilePath))
            _scriptStore.DeleteScript(EffectiveScriptsDirectory, tab.RelativeFilePath);

        bool wasActive = ActiveTab == tab;

        if (Tabs.Count == 1)
        {
            var replacement = new QueryTabViewModel(this, $"Query {_queryCounter++}");
            Tabs.Add(replacement);
            ActiveTab = replacement;
            Tabs.Remove(tab);
        }
        else
        {
            if (wasActive)
            {
                int nextIdx = idx > 0 ? idx - 1 : 1;
                ActiveTab = Tabs[nextIdx];
            }

            Tabs.Remove(tab);

            if (ActiveTab is null || !Tabs.Contains(ActiveTab))
                ActiveTab = Tabs[Math.Clamp(idx - 1, 0, Tabs.Count - 1)];
        }

        tab.Dispose();
        SnapshotCurrentScopeIntoSession();
        _storage.SaveSession(_workspaceSession);
    }

    [RelayCommand]
    private void ToggleHistoryDrawer() => ShowHistoryDrawer = !ShowHistoryDrawer;

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    public void CloseSettings() => IsSettingsOpen = false;

    [RelayCommand]
    private async Task OpenSqliteFileDialogAsync()
    {
        if (PickOpenSqliteFileAsync is null)
            return;

        var path = await PickOpenSqliteFileAsync();
        if (!string.IsNullOrWhiteSpace(path))
            await OpenSqliteFileAsync(path);
    }

    public async Task<bool> OpenSqliteFileAsync(string? rawPath)
    {
        await _openSqliteFileGate.WaitAsync();
        try
        {
            var validation = SqliteFileHelper.ValidateFile(rawPath);
            if (!validation.IsValid || string.IsNullOrWhiteSpace(validation.NormalizedPath))
            {
                GlobalStatus = validation.ErrorMessage ?? "Unsupported SQLite file.";
                return false;
            }

            var normalizedPath = validation.NormalizedPath;
            IsSettingsOpen = false;

            if (ActiveProfile?.Engine == DatabaseEngine.Sqlite
                && SqliteFileHelper.PathsEqual(ActiveProfile.FilePath, normalizedPath))
            {
                GlobalStatus = $"Already connected to '{ActiveProfile.Name}' ({Path.GetFileName(normalizedPath)}).";
                return true;
            }

            var existingProfile = SqliteFileHelper.FindMatchingProfile(Connections.Select(c => c.Profile), normalizedPath);
            ConnectionItemViewModel targetItem;
            if (existingProfile is not null
                && Connections.FirstOrDefault(c => c.Id == existingProfile.Id) is { } matchedItem)
            {
                targetItem = matchedItem;
            }
            else
            {
                var newProfile = SqliteFileHelper.CreateDefaultProfile(normalizedPath, Connections.Select(c => c.Name));
                targetItem = new ConnectionItemViewModel(newProfile);
                Connections.Add(targetItem);
                PersistConnections();
            }

            await ConnectAsync(targetItem);
            return ActiveProfile?.Id == targetItem.Id && ActiveSession is not null;
        }
        finally
        {
            _openSqliteFileGate.Release();
        }
    }

    [RelayCommand]
    private Task NewConnectionAsync() => NewConnectionInGroupAsync(null);

    public async Task NewConnectionInGroupAsync(ConnectionGroupItemViewModel? targetGroup)
    {
        if (ShowConnectionDialogAsync is null)
            return;

        var vm = new ConnectionDialogViewModel(
            groups: [.. ConnectionGroups.Select(g => g.Group)],
            initialGroupId: targetGroup?.Id)
        {
            CreateGroupAsync = NewConnectionGroupAsync
        };
        var result = await ShowConnectionDialogAsync(vm);
        if (result is null)
            return;

        _storage.SetEncryptedPassword(result, vm.GetPlainPasswordOrNull());
        _storage.SetEncryptedSshSecrets(result, vm.GetPlainSshPasswordOrNull(), vm.GetPlainSshPassphraseOrNull());

        if (!string.IsNullOrWhiteSpace(result.GroupId)
            && ConnectionGroups.FirstOrDefault(g => string.Equals(g.Id, result.GroupId, StringComparison.OrdinalIgnoreCase)) is { IsExpanded: false } destGroup)
        {
            SetConnectionGroupExpanded(destGroup, true);
        }

        var item = new ConnectionItemViewModel(result);
        Connections.Add(item);
        PersistConnections();
        await ConnectAsync(item);
    }

    [RelayCommand]
    public async Task<ConnectionGroup?> NewConnectionGroupAsync()
    {
        if (ShowGroupNameDialogAsync is null)
            return null;

        var dialogVm = new GroupNameDialogViewModel(
            title: "New Connection Group",
            promptText: "Group name:",
            confirmButtonText: "Create",
            initialName: string.Empty,
            validateName: candidate =>
                ConnectionGrouping.ValidateGroupName(candidate, ConnectionGroups.Select(g => g.Group)).ErrorMessage);

        var name = await ShowGroupNameDialogAsync(dialogVm);
        var (isValid, normalized, error) = ConnectionGrouping.ValidateGroupName(
            name,
            ConnectionGroups.Select(g => g.Group));
        if (!isValid || normalized is null)
        {
            if (name is not null && !string.IsNullOrWhiteSpace(error))
                GlobalStatus = error;
            return null;
        }

        var group = new ConnectionGroup { Name = normalized };
        var groupVm = new ConnectionGroupItemViewModel(group);
        ConnectionGroups.Add(groupVm);
        PersistConnectionGroups();
        RefreshConnectionGroupsAndTree();
        GlobalStatus = $"Created group '{normalized}'.";
        return group;
    }

    public async Task<bool> RenameConnectionGroupAsync(ConnectionGroupItemViewModel? groupVm)
    {
        if (groupVm is null || ShowGroupNameDialogAsync is null)
            return false;

        var dialogVm = new GroupNameDialogViewModel(
            title: "Rename Connection Group",
            promptText: "Group name:",
            confirmButtonText: "Save",
            initialName: groupVm.Name,
            validateName: candidate =>
                ConnectionGrouping.ValidateGroupName(candidate, ConnectionGroups.Select(g => g.Group), groupVm.Id).ErrorMessage);

        var name = await ShowGroupNameDialogAsync(dialogVm);
        if (name is null)
            return false;

        var (isValid, normalized, error) = ConnectionGrouping.ValidateGroupName(
            name,
            ConnectionGroups.Select(g => g.Group),
            groupVm.Id);
        if (!isValid || normalized is null)
        {
            if (!string.IsNullOrWhiteSpace(error))
                GlobalStatus = error;
            return false;
        }

        groupVm.Group.Name = normalized;
        groupVm.NotifyMetadataChanged();
        PersistConnectionGroups();
        RefreshConnectionGroupsAndTree();
        GlobalStatus = $"Renamed group to '{normalized}'.";
        return true;
    }

    public (bool Success, string Message) TryDeleteConnectionGroup(ConnectionGroupItemViewModel? groupVm)
    {
        if (groupVm is null)
            return (false, "No group selected.");

        if (!ConnectionGrouping.CanDeleteGroup(groupVm.Id, Connections.Select(c => c.Profile), out int associatedCount))
        {
            var blocked = ConnectionGrouping.GetDeleteBlockedMessage(groupVm.Name, associatedCount);
            GlobalStatus = blocked;
            return (false, blocked);
        }

        var deletedName = groupVm.Name;
        ConnectionGroups.Remove(groupVm);
        _workspaceSession.CollapsedConnectionGroupIds.RemoveAll(
            id => string.Equals(id, groupVm.Id, StringComparison.OrdinalIgnoreCase));
        PersistConnectionGroups();
        _storage.SaveSession(_workspaceSession);
        var msg = $"Deleted group '{deletedName}'.";
        GlobalStatus = msg;
        return (true, msg);
    }

    public void ToggleConnectionGroupExpanded(ConnectionGroupItemViewModel? groupVm)
    {
        if (groupVm is null)
            return;

        SetConnectionGroupExpanded(groupVm, !groupVm.IsExpanded);
    }

    public void SetConnectionGroupExpanded(ConnectionGroupItemViewModel? groupVm, bool expand)
    {
        if (groupVm is null || groupVm.IsExpanded == expand)
            return;

        groupVm.IsExpanded = expand;
        SyncCollapsedGroupIdsIntoSession();
        _storage.SaveSession(_workspaceSession);
        RebuildConnectionTree();
    }

    public bool MoveConnectionGroup(int sourceIndex, int targetIndex)
    {
        if (!ConnectionOrdering.TryComputeMoveIndex(ConnectionGroups.Count, sourceIndex, targetIndex, out var destinationIndex))
            return false;

        ConnectionGroups.Move(sourceIndex, destinationIndex);
        PersistConnectionGroups();
        return true;
    }

    public bool MoveConnectionGroupUp(ConnectionGroupItemViewModel? groupVm)
    {
        if (groupVm is null)
            return false;

        int idx = ConnectionGroups.IndexOf(groupVm);
        return MoveConnectionGroup(idx, idx - 1);
    }

    public bool MoveConnectionGroupDown(ConnectionGroupItemViewModel? groupVm)
    {
        if (groupVm is null)
            return false;

        int idx = ConnectionGroups.IndexOf(groupVm);
        return MoveConnectionGroup(idx, idx + 1);
    }

    public bool MoveConnectionGroupTo(
        ConnectionGroupItemViewModel? source,
        ConnectionGroupItemViewModel? target,
        bool insertAfter)
    {
        if (source is null || target is null)
            return false;

        int sourceIdx = ConnectionGroups.IndexOf(source);
        int targetIdx = ConnectionGroups.IndexOf(target);
        if (!ConnectionOrdering.TryComputeDropTargetIndex(ConnectionGroups.Count, sourceIdx, targetIdx, insertAfter, out var destIdx))
            return false;

        return MoveConnectionGroup(sourceIdx, destIdx);
    }

    public void AssignConnectionToGroup(ConnectionItemViewModel? connection, string? groupId)
    {
        if (connection is null)
            return;

        var normalizedGroupId = string.IsNullOrWhiteSpace(groupId) ? null : groupId.Trim();
        ConnectionGroupItemViewModel? targetGroup = null;
        if (normalizedGroupId is not null)
        {
            targetGroup = ConnectionGroups.FirstOrDefault(
                g => string.Equals(g.Id, normalizedGroupId, StringComparison.OrdinalIgnoreCase));
            if (targetGroup is null)
                return;

            normalizedGroupId = targetGroup.Id;
        }

        if (string.Equals(connection.Profile.GroupId, normalizedGroupId, StringComparison.OrdinalIgnoreCase))
            return;

        connection.Profile.GroupId = normalizedGroupId;
        connection.NotifyMetadataChanged();

        if (targetGroup is { IsExpanded: false })
        {
            targetGroup.IsExpanded = true;
            SyncCollapsedGroupIdsIntoSession();
            _storage.SaveSession(_workspaceSession);
        }

        PersistConnections();
        RefreshConnectionGroupsAndTree();
        GlobalStatus = targetGroup is null
            ? $"Moved '{connection.Name}' out of group."
            : $"Moved '{connection.Name}' to '{targetGroup.Name}'.";
    }

    public async Task MoveConnectionToNewGroupAsync(ConnectionItemViewModel? connection)
    {
        if (connection is null)
            return;

        var created = await NewConnectionGroupAsync();
        if (created is not null)
            AssignConnectionToGroup(connection, created.Id);
    }

    public bool DropConnectionOnConnection(
        ConnectionItemViewModel? source,
        ConnectionItemViewModel? target,
        bool insertAfter)
    {
        if (source is null || target is null || ReferenceEquals(source, target))
            return false;

        bool groupChanged = !string.Equals(source.Profile.GroupId, target.Profile.GroupId, StringComparison.OrdinalIgnoreCase);
        if (groupChanged)
        {
            source.Profile.GroupId = target.Profile.GroupId;
            source.NotifyMetadataChanged();
        }

        bool moved = MoveConnectionTo(source, target, insertAfter);
        if (!moved && groupChanged)
        {
            PersistConnections();
            RefreshConnectionGroupsAndTree();
        }

        if (groupChanged)
        {
            var destGroup = string.IsNullOrWhiteSpace(target.Profile.GroupId)
                ? null
                : ConnectionGroups.FirstOrDefault(g => string.Equals(g.Id, target.Profile.GroupId, StringComparison.OrdinalIgnoreCase));
            GlobalStatus = destGroup is null
                ? $"Moved '{source.Name}' out of group."
                : $"Moved '{source.Name}' to '{destGroup.Name}'.";
        }

        return moved || groupChanged;
    }

    [RelayCommand]
    private async Task EditConnectionAsync(ConnectionItemViewModel? item)
    {
        if (item is null || ShowConnectionDialogAsync is null)
            return;

        var decrypted = _storage.DecryptPassword(item.Profile);
        var decryptedSshPw = _storage.DecryptSshPassword(item.Profile);
        var decryptedSshPassphrase = _storage.DecryptSshPassphrase(item.Profile);
        var vm = new ConnectionDialogViewModel(
            item.Profile,
            decrypted,
            decryptedSshPw,
            decryptedSshPassphrase,
            CliTools.SshPath,
            [.. ConnectionGroups.Select(g => g.Group)])
        {
            CreateGroupAsync = NewConnectionGroupAsync
        };
        var updated = await ShowConnectionDialogAsync(vm);
        if (updated is null)
            return;

        if (updated.PromptForPassword)
            updated.EncryptedPassword = null;
        else if (!string.IsNullOrEmpty(vm.GetPlainPasswordOrNull()))
            _storage.SetEncryptedPassword(updated, vm.GetPlainPasswordOrNull());
        else
            updated.EncryptedPassword = item.Profile.EncryptedPassword;

        if (updated.SshTunnel is { } updatedSsh)
        {
            var prevSsh = item.Profile.SshTunnel;
            if (updatedSsh.AuthMethod == SshAuthMethod.Password)
            {
                updatedSsh.EncryptedPassphrase = null;
                if (updatedSsh.PromptForSecret)
                    updatedSsh.EncryptedPassword = null;
                else if (!string.IsNullOrEmpty(vm.GetPlainSshPasswordOrNull()))
                    _storage.SetEncryptedSshSecrets(updated, vm.GetPlainSshPasswordOrNull(), null);
                else
                    updatedSsh.EncryptedPassword = prevSsh?.EncryptedPassword;
            }
            else if (updatedSsh.AuthMethod == SshAuthMethod.PrivateKey)
            {
                updatedSsh.EncryptedPassword = null;
                if (updatedSsh.PromptForSecret)
                    updatedSsh.EncryptedPassphrase = null;
                else if (!string.IsNullOrEmpty(vm.GetPlainSshPassphraseOrNull()))
                    _storage.SetEncryptedSshSecrets(updated, null, vm.GetPlainSshPassphraseOrNull());
                else
                    updatedSsh.EncryptedPassphrase = prevSsh?.EncryptedPassphrase;
            }
            else
            {
                updatedSsh.EncryptedPassword = null;
                updatedSsh.EncryptedPassphrase = null;
            }
        }

        int idx = Connections.IndexOf(item);
        var newItem = new ConnectionItemViewModel(updated)
        {
            IsConnected = item.IsConnected
        };
        if (idx >= 0)
            Connections[idx] = newItem;

        if (!string.IsNullOrWhiteSpace(updated.GroupId)
            && ConnectionGroups.FirstOrDefault(g => string.Equals(g.Id, updated.GroupId, StringComparison.OrdinalIgnoreCase)) is { IsExpanded: false } destGroup)
        {
            SetConnectionGroupExpanded(destGroup, true);
        }

        PersistConnections();
        RefreshConnectionGroupsAndTree();

        FlushDirtyTabs();
        if (_scriptStore.TryRenameConnectionFolder(EffectiveScriptsDirectory, _workspaceSession, updated))
        {
            if (ActiveProfile?.Id == updated.Id)
            {
                var scopeKey = _activeWorkspaceScope.ToStorageKey();
                if (_workspaceSession.Workspaces.TryGetValue(scopeKey, out var ws))
                {
                    foreach (var tab in Tabs)
                    {
                        var saved = ws.Tabs.FirstOrDefault(s => string.Equals(s.Id, tab.Id, StringComparison.OrdinalIgnoreCase));
                        if (saved is not null)
                        {
                            tab.RelativeFilePath = saved.RelativeFilePath;
                            tab.NotifyFilePathChanged();
                        }
                    }
                }
            }
            _storage.SaveSession(_workspaceSession);
        }

        if (ActiveProfile?.Id == updated.Id)
            await ConnectAsync(newItem);
    }

    [RelayCommand]
    private async Task DeleteConnectionAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        if (ActiveProfile?.Id == item.Id)
            await DisconnectAsync();

        if (_workspaceSession.ConnectionFolderNames.TryGetValue(item.Id, out var folderName))
        {
            _scriptStore.DeleteConnectionFolder(EffectiveScriptsDirectory, folderName);
            _workspaceSession.ConnectionFolderNames.Remove(item.Id);
        }

        var keysToRemove = _workspaceSession.Workspaces
            .Where(kv => string.Equals(kv.Value.ConnectionId, item.Id, StringComparison.OrdinalIgnoreCase)
                || kv.Key.StartsWith(item.Id + "::", StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in keysToRemove)
            _workspaceSession.Workspaces.Remove(key);

        _lastDatabasesByConnection.Remove(item.Id);
        _workspaceSession.LastDatabasesByConnection.Remove(item.Id);
        _storage.SaveSession(_workspaceSession);

        Connections.Remove(item);
        PersistConnections();
    }

    [RelayCommand]
    public void DuplicateConnection(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        var copy = item.Profile.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = $"{item.Profile.Name} (Copy)";
        copy.CreatedAtUtc = DateTimeOffset.UtcNow;
        copy.LastConnectedAtUtc = null;

        var newItem = new ConnectionItemViewModel(copy);
        int idx = Connections.IndexOf(item);
        if (idx >= 0 && idx + 1 <= Connections.Count)
            Connections.Insert(idx + 1, newItem);
        else
            Connections.Add(newItem);

        PersistConnections();
    }

    public bool MoveConnection(int sourceIndex, int targetIndex)
    {
        if (!ConnectionOrdering.TryComputeMoveIndex(Connections.Count, sourceIndex, targetIndex, out var destinationIndex))
            return false;

        var selected = SelectedConnection;
        Connections.Move(sourceIndex, destinationIndex);
        if (selected is not null && !ReferenceEquals(SelectedConnection, selected) && Connections.Contains(selected))
            SelectedConnection = selected;

        PersistConnections();
        return true;
    }

    public bool MoveConnectionUp(ConnectionItemViewModel? item)
    {
        if (item is null)
            return false;

        int idx = Connections.IndexOf(item);
        return MoveConnection(idx, idx - 1);
    }

    public bool MoveConnectionDown(ConnectionItemViewModel? item)
    {
        if (item is null)
            return false;

        int idx = Connections.IndexOf(item);
        return MoveConnection(idx, idx + 1);
    }

    public bool MoveConnectionTo(ConnectionItemViewModel? source, ConnectionItemViewModel? target, bool insertAfter)
    {
        if (source is null || target is null)
            return false;

        int sourceIdx = Connections.IndexOf(source);
        int targetIdx = Connections.IndexOf(target);
        if (!ConnectionOrdering.TryComputeDropTargetIndex(Connections.Count, sourceIdx, targetIdx, insertAfter, out var destIdx))
            return false;

        return MoveConnection(sourceIdx, destIdx);
    }

    private Task<ConnectionSecrets?> ResolveConnectionSecretsAsync(ConnectionItemViewModel item) =>
        ConnectionSecretsResolver.ResolveAsync(
            _storage,
            item.Profile,
            item.Name,
            CliTools.SshPath,
            PromptCredentialsAsync);

    public async Task<(bool Success, string Message)> TestConnectionProfileAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return (false, "No connection selected.");

        if (item.Profile.RequiresPasswordPromptOnConnect && PromptCredentialsAsync is null)
            return (false, "Credentials prompt is unavailable.");

        var secrets = await ResolveConnectionSecretsAsync(item);
        if (secrets is null)
            return (false, "Connection test cancelled.");

        try
        {
            var provider = DatabaseProviderFactory.Create(item.Profile.Engine);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await provider.TestConnectionAsync(item.Profile, secrets, cts.Token);
            return (true, $"Connection to '{item.Name}' succeeded.");
        }
        catch (Exception ex)
        {
            return (false, $"Connection to '{item.Name}' failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ConnectAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        var secrets = await ResolveConnectionSecretsAsync(item);
        if (secrets is null)
            return;

        IsConnecting = true;
        GlobalStatus = item.Profile.UsesSshTunnel
            ? $"Connecting to {item.Name} via SSH..."
            : $"Connecting to {item.Name}...";

        try
        {
            await DisconnectCoreAsync(switchToDisconnectedWorkspace: false);
            var provider = DatabaseProviderFactory.Create(item.Profile.Engine);
            ActiveSession = await provider.OpenSessionAsync(item.Profile, secrets);

            item.Profile.LastConnectedAtUtc = DateTimeOffset.UtcNow;
            PersistConnections();

            foreach (var c in Connections)
                c.IsConnected = c.Id == item.Id;
            SelectedConnection = item;
            RefreshConnectionGroupsAndTree();

            await LoadAvailableDatabasesAsync();

            if (ActiveSession.SupportsDatabaseSwitching && string.IsNullOrWhiteSpace(ActiveSession.CurrentDatabase))
            {
                if (_lastDatabasesByConnection.TryGetValue(item.Id, out var remembered)
                    && AvailableDatabases.FirstOrDefault(d => d.Equals(remembered, StringComparison.OrdinalIgnoreCase)) is { } matchedDb)
                {
                    try
                    {
                        await ActiveSession.SwitchDatabaseAsync(matchedDb);
                    }
                    catch
                    {
                        // Remembered database may have been dropped or permission revoked; stay connected at server level.
                    }
                }
            }

            ActiveDatabase = ActiveSession.CurrentDatabase;
            if (!string.IsNullOrWhiteSpace(ActiveDatabase))
                _lastDatabasesByConnection[item.Id] = ActiveDatabase;

            SwitchWorkspaceScope(DatabaseScopeKey.ForConnection(item.Id, ActiveDatabase), item.Profile);

            NotifyConnectionMetadataChanged();
            RebuildFilteredDatabases();
            await RefreshSchemaAsync();

            GlobalStatus = ActiveSession.SupportsDatabaseSwitching && string.IsNullOrWhiteSpace(ActiveDatabase)
                ? $"Connected to {item.Name} — select a database to browse tables"
                : $"Connected to {item.Name} / {ActiveDatabase} ({item.EnvironmentLabel})";
        }
        catch (Exception ex)
        {
            SwitchWorkspaceScope(DatabaseScopeKey.Disconnected, profile: null);
            GlobalStatus = $"Connection error: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    public async Task SwitchDatabaseAsync(string? database)
    {
        if (ActiveSession is null || ActiveProfile is null || string.IsNullOrWhiteSpace(database))
            return;

        if (!ActiveSession.SupportsDatabaseSwitching)
            return;

        var target = database.Trim();
        IsSwitchingDatabase = true;
        GlobalStatus = $"Switching to {target}...";

        try
        {
            await ActiveSession.SwitchDatabaseAsync(target);
            ActiveDatabase = ActiveSession.CurrentDatabase;
            if (!string.IsNullOrWhiteSpace(ActiveDatabase))
                _lastDatabasesByConnection[ActiveProfile.Id] = ActiveDatabase;

            SwitchWorkspaceScope(DatabaseScopeKey.ForConnection(ActiveProfile.Id, ActiveDatabase), ActiveProfile);

            NotifyConnectionMetadataChanged();
            RebuildFilteredDatabases();
            await RefreshSchemaAsync();
            RequestMemoryTrim();

            GlobalStatus = $"Connected to {ActiveProfile.Name} / {ActiveDatabase} ({ActiveProfile.Environment.ToString().ToUpperInvariant()})";
        }
        catch (Exception ex)
        {
            GlobalStatus = $"Failed to switch database: {ex.Message}";
        }
        finally
        {
            IsSwitchingDatabase = false;
        }
    }

    [RelayCommand]
    public async Task RefreshConnectionContextAsync()
    {
        if (ActiveSession is null)
            return;

        if (ActiveSession.SupportsDatabaseSwitching)
        {
            await LoadAvailableDatabasesAsync();
            RebuildFilteredDatabases();
        }

        await RefreshSchemaAsync();
    }

    public async Task SetActiveAccessModeAsync(AccessMode mode)
    {
        if (ActiveProfile is null)
            return;

        if (ActiveProfile.AccessMode == mode)
            return;

        bool sqliteModeChanged = ActiveProfile.Engine == DatabaseEngine.Sqlite
            && (ActiveProfile.AccessMode == AccessMode.ReadOnly) != (mode == AccessMode.ReadOnly);

        ActiveProfile.AccessMode = mode;
        var item = Connections.FirstOrDefault(c => c.Id == ActiveProfile.Id);
        if (item is not null)
        {
            item.Profile.AccessMode = mode;
            item.NotifyMetadataChanged();
        }

        PersistConnections();
        NotifyConnectionMetadataChanged();

        if (sqliteModeChanged && item is not null)
            await ConnectAsync(item);

        GlobalStatus = $"Access mode changed to {QuickAccessModeLabel}";
    }

    public async Task SyncActiveDatabaseFromSessionAsync()
    {
        if (ActiveSession is null || ActiveProfile is null)
            return;

        ActiveDatabase = ActiveSession.CurrentDatabase;
        if (!string.IsNullOrWhiteSpace(ActiveDatabase))
        {
            _lastDatabasesByConnection[ActiveProfile.Id] = ActiveDatabase;
            if (!AvailableDatabases.Contains(ActiveDatabase, StringComparer.OrdinalIgnoreCase))
                await LoadAvailableDatabasesAsync();
        }

        SwitchWorkspaceScope(DatabaseScopeKey.ForConnection(ActiveProfile.Id, ActiveDatabase), ActiveProfile);

        NotifyConnectionMetadataChanged();
        RebuildFilteredDatabases();
        await RefreshSchemaAsync();
    }

    private async Task LoadAvailableDatabasesAsync()
    {
        AvailableDatabases.Clear();
        if (ActiveSession is null)
            return;

        try
        {
            var dbs = await ActiveSession.ListDatabasesAsync();
            foreach (var db in dbs)
                AvailableDatabases.Add(db);
        }
        catch (Exception ex)
        {
            GlobalStatus = $"Could not list databases: {ex.Message}";
        }

        OnPropertyChanged(nameof(HasAvailableDatabases));
        RebuildFilteredDatabases();
    }

    [RelayCommand]
    public async Task DisconnectAsync() =>
        await DisconnectCoreAsync(switchToDisconnectedWorkspace: true);

    private async Task DisconnectCoreAsync(bool switchToDisconnectedWorkspace)
    {
        CancelPendingAutoSave();
        FlushDirtyTabs();
        SnapshotCurrentScopeIntoSession();
        _storage.SaveSession(_workspaceSession);

        if (ActiveSession is not null)
        {
            await ActiveSession.DisposeAsync();
            ActiveSession = null;
        }

        ActiveDatabase = string.Empty;
        AvailableDatabases.Clear();
        FilteredDatabases.Clear();
        CancelPendingSchemaFilter();
        _schemaSearchIndex = null;
        CurrentSchema = null;
        SchemaTree.Clear();
        foreach (var c in Connections)
            c.IsConnected = false;
        RefreshConnectionGroupsAndTree();

        if (switchToDisconnectedWorkspace)
            SwitchWorkspaceScope(DatabaseScopeKey.Disconnected, profile: null);

        NotifyConnectionMetadataChanged();
        foreach (var t in Tabs)
        {
            t.NotifySchemaUpdated();
            t.NotifyAccessModeUpdated();
        }
        if (switchToDisconnectedWorkspace)
            RequestMemoryTrim();
        GlobalStatus = "Disconnected";
    }

    [RelayCommand]
    public async Task RefreshSchemaAsync()
    {
        if (ActiveSession is null)
            return;

        try
        {
            var schema = await ActiveSession.LoadSchemaAsync();
            var index = await Task.Run(() => SchemaSearchIndex.Build(schema));
            CurrentSchema = schema;
            _schemaSearchIndex = index;
            ApplySchemaFilterImmediate();
            foreach (var t in Tabs)
                t.NotifySchemaUpdated();
        }
        catch (Exception ex)
        {
            GlobalStatus = $"Schema refresh failed: {ex.Message}";
        }
    }

    public async Task OpenTableInActiveOrNewTabAsync(string? schema, string table)
    {
        if (ActiveSession is null)
            return;

        var targetTab = ActiveTab;
        if (targetTab is null || (!string.IsNullOrWhiteSpace(targetTab.SqlText) && !targetTab.IsBrowsingTable))
        {
            targetTab = new QueryTabViewModel(this, table);
            Tabs.Add(targetTab);
            ActiveTab = targetTab;
        }

        await targetTab.BrowseTableAsync(schema, table);
    }

    public void InsertSelectTop100(string? schema, string table)
    {
        var engine = ActiveProfile?.Engine ?? DatabaseEngine.Sqlite;
        var tableRef = SqlDialectHelper.QualifyTable(engine, schema, table);
        var tab = new QueryTabViewModel(this, $"SELECT {table}", $"SELECT * FROM {tableRef} LIMIT 100;");
        Tabs.Add(tab);
        ActiveTab = tab;
        NotifyTabSqlChanged(tab);
    }

    public Task OpenObjectDdlInNewTabAsync(SchemaTreeNodeViewModel? node) =>
        OpenObjectDdlInNewTabAsync(node?.ToSchemaObjectRef());

    public async Task OpenObjectDdlInNewTabAsync(SchemaObjectRef? target)
    {
        if (ActiveSession is null || target is null)
            return;

        GlobalStatus = $"Loading SQL for {target.Name}...";
        try
        {
            var ddl = await ActiveSession.GetObjectDdlAsync(target);
            var tab = new QueryTabViewModel(this, $"DDL {target.Name}", ddl);
            Tabs.Add(tab);
            ActiveTab = tab;
            NotifyTabSqlChanged(tab);
            GlobalStatus = $"Loaded SQL for {target.Name}";
        }
        catch (Exception ex)
        {
            GlobalStatus = $"Failed to load SQL for '{target.Name}': {ex.Message}";
        }
    }

    public async Task CopyObjectDdlAsync(SchemaTreeNodeViewModel? node)
    {
        if (ActiveSession is null || CopyTextToClipboardAsync is null || node?.ToSchemaObjectRef() is not { } target)
            return;

        GlobalStatus = $"Loading SQL for {target.Name}...";
        try
        {
            var ddl = await ActiveSession.GetObjectDdlAsync(target);
            await CopyTextToClipboardAsync(ddl);
            GlobalStatus = $"Copied SQL for '{target.Name}' to clipboard";
        }
        catch (Exception ex)
        {
            GlobalStatus = $"Failed to copy SQL for '{target.Name}': {ex.Message}";
        }
    }

    public void LoadHistoryEntry(QueryHistoryEntry? entry)
    {
        if (entry is null)
            return;

        var tab = new QueryTabViewModel(this, "History Query", entry.Sql);
        Tabs.Add(tab);
        ActiveTab = tab;
        NotifyTabSqlChanged(tab);
    }

    internal IReadOnlyList<QueryHistoryEntry> GetAllHistorySnapshot()
    {
        EnsureHistoryLoaded();
        return _allHistory;
    }

    private void EnsureHistoryLoaded()
    {
        if (_historyLoaded)
            return;

        _allHistory.AddRange(_storage.LoadHistory());
        _historyLoaded = true;
    }

    public void RecordHistory(string sql, QueryResult result)
    {
        if (ActiveProfile is null)
            return;

        EnsureHistoryLoaded();

        var entry = new QueryHistoryEntry
        {
            ConnectionId = ActiveProfile.Id,
            ConnectionName = ActiveProfile.Name,
            Engine = ActiveProfile.Engine,
            Sql = sql,
            ExecutedAtUtc = DateTimeOffset.UtcNow,
            DurationMs = result.Elapsed.TotalMilliseconds,
            RowCount = result.Columns.Count > 0 ? result.Rows.Count : result.RowsAffected,
            Succeeded = result.IsSuccess,
            ErrorMessage = result.ErrorMessage
        };

        _allHistory.Insert(0, entry);
        if (_allHistory.Count > 1000)
            _allHistory.RemoveRange(1000, _allHistory.Count - 1000);

        if (ShowHistoryDrawer)
            RebuildFilteredHistory();
        _storage.SaveHistory(_allHistory);
    }

    private void RebuildFilteredHistory()
    {
        FilteredHistory.Clear();
        if (!ShowHistoryDrawer)
            return;

        EnsureHistoryLoaded();
        var filter = (HistoryFilter ?? string.Empty).Trim();
        foreach (var item in _allHistory)
        {
            if (string.IsNullOrEmpty(filter)
                || item.Sql.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || item.ConnectionName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                FilteredHistory.Add(item);
            }
        }
    }

    private bool IsSchemaDatabaseListMode() =>
        HasActiveConnection && SupportsDatabaseSwitching && !HasActiveDatabase && AvailableDatabases.Count > 0;

    private void CancelPendingSchemaFilter()
    {
        if (_schemaFilterCts is null)
            return;

        _schemaFilterCts.Cancel();
        _schemaFilterCts.Dispose();
        _schemaFilterCts = null;
    }

    private void ScheduleSchemaTreeUpdate()
    {
        CancelPendingSchemaFilter();

        bool dbListMode = IsSchemaDatabaseListMode();
        if (!dbListMode && (_schemaSearchIndex is null || CurrentSchema is null))
        {
            SchemaTree.Clear();
            return;
        }

        var filter = (SchemaFilter ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(filter))
        {
            ApplySchemaFilterImmediate();
            return;
        }

        _schemaFilterCts = new CancellationTokenSource();
        var token = _schemaFilterCts.Token;
        var capturedIndex = _schemaSearchIndex;
        _ = DebouncedRebuildSchemaTreeAsync(filter, capturedIndex, token);
    }

    private void ApplySchemaFilterImmediate()
    {
        CancelPendingSchemaFilter();

        var filter = (SchemaFilter ?? string.Empty).Trim();
        if (IsSchemaDatabaseListMode())
        {
            SchemaTree.ReplaceAll(BuildDatabaseListRows(filter));
            return;
        }

        var index = _schemaSearchIndex;
        if (index is null)
        {
            SchemaTree.Clear();
            return;
        }

        SchemaTree.ReplaceAll(BuildFlattenedSchemaRows(index, filter));
    }

    private async Task DebouncedRebuildSchemaTreeAsync(
        string filter,
        SchemaSearchIndex? index,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(SchemaFilterDebounceMs, ct);
            if (ct.IsCancellationRequested)
                return;

            if (IsSchemaDatabaseListMode())
            {
                SchemaTree.ReplaceAll(BuildDatabaseListRows(filter));
                return;
            }

            if (index is null || !ReferenceEquals(index, _schemaSearchIndex))
                return;

            bool runOffThread = index.TotalTableCount >= OffThreadSearchTableThreshold
                || index.TotalColumnCount >= OffThreadSearchColumnThreshold;

            var rows = runOffThread
                ? await Task.Run(() => BuildFlattenedSchemaRows(index, filter), ct)
                : BuildFlattenedSchemaRows(index, filter);

            if (!ct.IsCancellationRequested && ReferenceEquals(index, _schemaSearchIndex))
                SchemaTree.ReplaceAll(rows);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private List<SchemaTreeNodeViewModel> BuildDatabaseListRows(string filter)
    {
        bool hasFilter = !string.IsNullOrEmpty(filter);
        var rows = new List<SchemaTreeNodeViewModel>(AvailableDatabases.Count);

        foreach (var db in AvailableDatabases)
        {
            if (hasFilter && !db.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            rows.Add(new SchemaTreeNodeViewModel
            {
                Title = db,
                Subtitle = "Double-click to connect",
                IconGlyph = "🗄",
                Kind = SchemaNodeKind.Database,
                SchemaName = db,
                Depth = 0
            });
        }

        return rows;
    }

    private static List<SchemaTreeNodeViewModel> BuildFlattenedSchemaRows(
        SchemaSearchIndex index,
        string filter)
    {
        var result = index.Search(filter);
        var rows = new List<SchemaTreeNodeViewModel>(result.TotalMatchedObjects + (result.Groups.Count * 4));

        for (int g = 0; g < result.Groups.Count; g++)
        {
            var group = result.Groups[g];
            var schema = group.Schema;
            var matches = group.Matches;

            var schemaNode = new SchemaTreeNodeViewModel
            {
                Title = schema.Name,
                Subtitle = result.IsFiltered
                    ? $"{group.TotalMatchCount} of {schema.TotalObjectCount} objects"
                    : schema.ObjectsSubtitle,
                IconGlyph = "📁",
                Kind = SchemaNodeKind.Schema,
                SchemaName = schema.Name,
                Depth = 0,
                IsExpanded = true
            };

            List<TableSearchMatch>? tableMatches = null;
            List<TableSearchMatch>? viewMatches = null;
            for (int m = 0; m < matches.Count; m++)
            {
                var match = matches[m];
                if (match.Table.IsView)
                {
                    viewMatches ??= new List<TableSearchMatch>(matches.Count);
                    viewMatches.Add(match);
                }
                else
                {
                    tableMatches ??= new List<TableSearchMatch>(matches.Count);
                    tableMatches.Add(match);
                }
            }

            var categoryFolders = new List<SchemaTreeNodeViewModel>(7);

            if (tableMatches is { Count: > 0 })
            {
                var tablesFolder = new SchemaTreeNodeViewModel
                {
                    Title = $"Tables ({tableMatches.Count})",
                    IconGlyph = "▦",
                    Kind = SchemaNodeKind.Folder,
                    SchemaName = schema.Name,
                    Depth = 1,
                    Parent = schemaNode,
                    IsExpanded = true
                };
                tablesFolder.SetChildren(BuildTableOrViewNodes(tableMatches, schema.Name, tablesFolder, result, filter));
                categoryFolders.Add(tablesFolder);
            }

            if (viewMatches is { Count: > 0 })
            {
                var viewsFolder = new SchemaTreeNodeViewModel
                {
                    Title = $"Views ({viewMatches.Count})",
                    IconGlyph = "👁",
                    Kind = SchemaNodeKind.Folder,
                    SchemaName = schema.Name,
                    Depth = 1,
                    Parent = schemaNode,
                    IsExpanded = result.IsFiltered
                };
                viewsFolder.SetChildren(BuildTableOrViewNodes(viewMatches, schema.Name, viewsFolder, result, filter));
                categoryFolders.Add(viewsFolder);
            }

            if (group.ProcedureMatches.Count > 0)
            {
                categoryFolders.Add(BuildObjectCategoryFolder(
                    "Procedures",
                    "⚙",
                    SchemaNodeKind.Procedure,
                    group.ProcedureMatches,
                    schema.Name,
                    schemaNode,
                    result.IsFiltered));
            }

            if (group.FunctionMatches.Count > 0)
            {
                categoryFolders.Add(BuildObjectCategoryFolder(
                    "Functions",
                    "ƒ",
                    SchemaNodeKind.Function,
                    group.FunctionMatches,
                    schema.Name,
                    schemaNode,
                    result.IsFiltered));
            }

            if (group.TriggerMatches.Count > 0)
            {
                categoryFolders.Add(BuildObjectCategoryFolder(
                    "Triggers",
                    "⚡",
                    SchemaNodeKind.Trigger,
                    group.TriggerMatches,
                    schema.Name,
                    schemaNode,
                    result.IsFiltered));
            }

            if (group.SequenceMatches.Count > 0)
            {
                categoryFolders.Add(BuildObjectCategoryFolder(
                    "Sequences",
                    "#",
                    SchemaNodeKind.Sequence,
                    group.SequenceMatches,
                    schema.Name,
                    schemaNode,
                    result.IsFiltered));
            }

            if (group.EventMatches.Count > 0)
            {
                categoryFolders.Add(BuildObjectCategoryFolder(
                    "Events",
                    "🕒",
                    SchemaNodeKind.Event,
                    group.EventMatches,
                    schema.Name,
                    schemaNode,
                    result.IsFiltered));
            }

            schemaNode.SetChildren(categoryFolders);
            rows.Add(schemaNode);
            AppendVisibleDescendants(schemaNode, rows);
        }

        return rows;
    }

    private static List<SchemaTreeNodeViewModel> BuildTableOrViewNodes(
        List<TableSearchMatch> matches,
        string schemaName,
        SchemaTreeNodeViewModel parentFolder,
        SchemaSearchResult result,
        string filter)
    {
        var nodes = new List<SchemaTreeNodeViewModel>(matches.Count);
        for (int m = 0; m < matches.Count; m++)
        {
            var match = matches[m];
            var tbl = match.Table;
            bool hasMatchingCols = match.MatchingColumns.Count > 0;
            bool autoExpand = result.IsFiltered
                && hasMatchingCols
                && (!match.MatchedByTableName
                    || filter.Length >= 2
                    || result.TotalMatchedTables <= AutoExpandMaxMatchedTables);

            var tblNode = new SchemaTreeNodeViewModel
            {
                Title = tbl.Name,
                Subtitle = tbl.Subtitle,
                IconGlyph = tbl.IconGlyph,
                Kind = tbl.IsView ? SchemaNodeKind.View : SchemaNodeKind.Table,
                SchemaName = schemaName,
                TableName = tbl.Name,
                ObjectName = tbl.Name,
                IsMaterializedView = tbl.Table.IsMaterializedView,
                Depth = parentFolder.Depth + 1,
                Parent = parentFolder,
                IsExpanded = autoExpand
            };

            if (tbl.HasDetails)
            {
                if (autoExpand)
                {
                    tblNode.SetChildren(BuildTableDetailFolders(tbl, tblNode, match.MatchingColumns, expandColumns: true));
                }
                else
                {
                    var capturedTable = tbl;
                    var capturedTableNode = tblNode;
                    tblNode.SetLazyChildren(() => BuildTableDetailFolders(capturedTable, capturedTableNode, matchingColumns: null, expandColumns: false));
                }
            }

            nodes.Add(tblNode);
        }

        return nodes;
    }

    private static SchemaTreeNodeViewModel BuildObjectCategoryFolder(
        string title,
        string glyph,
        SchemaNodeKind itemKind,
        IReadOnlyList<ObjectSearchMatch> matches,
        string schemaName,
        SchemaTreeNodeViewModel schemaNode,
        bool isFiltered)
    {
        var folder = new SchemaTreeNodeViewModel
        {
            Title = $"{title} ({matches.Count})",
            IconGlyph = glyph,
            Kind = SchemaNodeKind.Folder,
            SchemaName = schemaName,
            Depth = 1,
            Parent = schemaNode,
            IsExpanded = isFiltered
        };

        var children = new List<SchemaTreeNodeViewModel>(matches.Count);
        for (int i = 0; i < matches.Count; i++)
        {
            var obj = matches[i].Object;
            children.Add(new SchemaTreeNodeViewModel
            {
                Title = obj.Name,
                Subtitle = obj.Subtitle,
                IconGlyph = obj.IconGlyph,
                Kind = itemKind,
                SchemaName = obj.SchemaName,
                TableName = obj.ParentTableName,
                ObjectName = obj.Name,
                SpecificIdentifier = obj.SpecificIdentifier,
                Depth = folder.Depth + 1,
                Parent = folder
            });
        }

        folder.SetChildren(children);
        return folder;
    }

    private static void AppendVisibleDescendants(
        SchemaTreeNodeViewModel node,
        List<SchemaTreeNodeViewModel> target)
    {
        if (!node.IsExpanded)
            return;

        var children = node.Children;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            target.Add(child);
            if (child.IsExpanded && child.Children.Count > 0)
                AppendVisibleDescendants(child, target);
        }
    }

    public void ToggleSchemaNodeExpand(SchemaTreeNodeViewModel node) =>
        SetSchemaNodeExpanded(node, !node.IsExpanded);

    public void SetSchemaNodeExpanded(SchemaTreeNodeViewModel node, bool expand)
    {
        if (!node.HasChildren || node.IsExpanded == expand)
            return;

        int index = SchemaTree.IndexOf(node);
        if (index < 0)
            return;

        if (expand)
        {
            node.MaterializeChildren();
            node.IsExpanded = true;
            var descendants = new List<SchemaTreeNodeViewModel>(node.Children.Count);
            AppendVisibleDescendants(node, descendants);
            SchemaTree.InsertRange(index + 1, descendants);
        }
        else
        {
            node.IsExpanded = false;
            int removeStart = index + 1;
            int removeEnd = removeStart;
            int nodeDepth = node.Depth;
            while (removeEnd < SchemaTree.Count && SchemaTree[removeEnd].Depth > nodeDepth)
                removeEnd++;

            int count = removeEnd - removeStart;
            if (count > 0)
                SchemaTree.RemoveRange(removeStart, count);
        }
    }

    private static IReadOnlyList<SchemaTreeNodeViewModel> BuildTableDetailFolders(
        IndexedTable indexedTable,
        SchemaTreeNodeViewModel tableNode,
        IReadOnlyList<IndexedColumn>? matchingColumns,
        bool expandColumns)
    {
        var tbl = indexedTable.Table;
        var folders = new List<SchemaTreeNodeViewModel>(3);

        bool showOnlyMatchingCols = matchingColumns is { Count: > 0 };
        int colCount = showOnlyMatchingCols ? matchingColumns!.Count : indexedTable.Columns.Length;
        var colNodes = new List<SchemaTreeNodeViewModel>(colCount);

        int folderDepth = tableNode.Depth + 1;
        int leafDepth = tableNode.Depth + 2;

        var colsFolder = new SchemaTreeNodeViewModel
        {
            Title = showOnlyMatchingCols
                ? $"Columns ({matchingColumns!.Count}/{indexedTable.Columns.Length})"
                : $"Columns ({indexedTable.Columns.Length})",
            IconGlyph = "▤",
            Kind = SchemaNodeKind.Folder,
            Depth = folderDepth,
            Parent = tableNode,
            IsExpanded = expandColumns
        };

        if (showOnlyMatchingCols)
        {
            for (int i = 0; i < matchingColumns!.Count; i++)
            {
                var col = matchingColumns[i];
                colNodes.Add(new SchemaTreeNodeViewModel
                {
                    Title = col.Name,
                    Subtitle = col.Subtitle,
                    IconGlyph = col.IconGlyph,
                    Kind = SchemaNodeKind.Column,
                    SchemaName = indexedTable.SchemaName,
                    TableName = indexedTable.Name,
                    Depth = leafDepth,
                    Parent = colsFolder
                });
            }
        }
        else
        {
            for (int i = 0; i < indexedTable.Columns.Length; i++)
            {
                var col = indexedTable.Columns[i];
                colNodes.Add(new SchemaTreeNodeViewModel
                {
                    Title = col.Name,
                    Subtitle = col.Subtitle,
                    IconGlyph = col.IconGlyph,
                    Kind = SchemaNodeKind.Column,
                    SchemaName = indexedTable.SchemaName,
                    TableName = indexedTable.Name,
                    Depth = leafDepth,
                    Parent = colsFolder
                });
            }
        }

        colsFolder.SetChildren(colNodes);
        folders.Add(colsFolder);

        if (tbl.Indexes.Count > 0)
        {
            var idxFolder = new SchemaTreeNodeViewModel
            {
                Title = $"Indexes ({tbl.Indexes.Count})",
                IconGlyph = "⚡",
                Kind = SchemaNodeKind.Folder,
                Depth = folderDepth,
                Parent = tableNode
            };

            var capturedIndexes = tbl.Indexes;
            var capturedIdxFolder = idxFolder;
            idxFolder.SetLazyChildren(() =>
            {
                var idxNodes = new List<SchemaTreeNodeViewModel>(capturedIndexes.Count);
                for (int i = 0; i < capturedIndexes.Count; i++)
                {
                    var idx = capturedIndexes[i];
                    idxNodes.Add(new SchemaTreeNodeViewModel
                    {
                        Title = idx.Name,
                        Subtitle = $"{(idx.IsUnique ? "UNIQUE " : "")}({string.Join(", ", idx.Columns)})",
                        IconGlyph = "•",
                        Kind = SchemaNodeKind.Index,
                        Depth = leafDepth,
                        Parent = capturedIdxFolder
                    });
                }

                return idxNodes;
            });

            folders.Add(idxFolder);
        }

        if (tbl.ForeignKeys.Count > 0)
        {
            var fkFolder = new SchemaTreeNodeViewModel
            {
                Title = $"Foreign Keys ({tbl.ForeignKeys.Count})",
                IconGlyph = "🔗",
                Kind = SchemaNodeKind.Folder,
                Depth = folderDepth,
                Parent = tableNode
            };

            var capturedFks = tbl.ForeignKeys;
            var capturedFkFolder = fkFolder;
            fkFolder.SetLazyChildren(() =>
            {
                var fkNodes = new List<SchemaTreeNodeViewModel>(capturedFks.Count);
                for (int i = 0; i < capturedFks.Count; i++)
                {
                    var fk = capturedFks[i];
                    fkNodes.Add(new SchemaTreeNodeViewModel
                    {
                        Title = fk.Column,
                        Subtitle = $"→ {fk.ReferencedTable}.{fk.ReferencedColumn}",
                        IconGlyph = "↗",
                        Kind = SchemaNodeKind.ForeignKey,
                        Depth = leafDepth,
                        Parent = capturedFkFolder
                    });
                }

                return fkNodes;
            });

            folders.Add(fkFolder);
        }

        return folders;
    }

    private void RebuildFilteredDatabases()
    {
        FilteredDatabases.Clear();
        var filter = (DatabaseFilter ?? string.Empty).Trim();
        foreach (var db in AvailableDatabases)
        {
            if (string.IsNullOrEmpty(filter) || db.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                var isSelected = !string.IsNullOrWhiteSpace(ActiveDatabase)
                    && db.Equals(ActiveDatabase, StringComparison.OrdinalIgnoreCase);
                FilteredDatabases.Add(new DatabaseOptionViewModel(db, isSelected));
            }
        }

        OnPropertyChanged(nameof(HasAvailableDatabases));
        OnPropertyChanged(nameof(HasFilteredDatabases));
    }

    private void RefreshConnectionOrderState()
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            var item = Connections[i];
            item.CanMoveUp = i > 0;
            item.CanMoveDown = i < Connections.Count - 1;
        }
    }

    private void RefreshConnectionGroupsAndTree()
    {
        var groupNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ConnectionGroups.Count; i++)
        {
            var groupVm = ConnectionGroups[i];
            groupNames[groupVm.Id] = groupVm.Name;
            var (connected, total) = ConnectionGrouping.CountGroupConnections(
                groupVm.Id,
                Connections.Select(c => c.Profile),
                ActiveProfile?.Id);
            // Also reflect live IsConnected flags when ActiveProfile hasn't been swapped yet
            if (ActiveProfile is null)
            {
                connected = Connections.Count(c =>
                    c.IsConnected && string.Equals(c.Profile.GroupId, groupVm.Id, StringComparison.OrdinalIgnoreCase));
            }
            groupVm.ConnectedCount = connected;
            groupVm.TotalCount = total;
            groupVm.CanMoveUp = i > 0;
            groupVm.CanMoveDown = i < ConnectionGroups.Count - 1;
        }

        foreach (var conn in Connections)
        {
            conn.GroupName = !string.IsNullOrWhiteSpace(conn.Profile.GroupId)
                && groupNames.TryGetValue(conn.Profile.GroupId, out var gName)
                ? gName
                : null;
        }

        RebuildConnectionTree();
        RebuildFilteredQuickConnections();
    }

    private void RebuildConnectionTree()
    {
        var prevSelectedConn = SelectedConnection;
        var prevSelectedGroup = SelectedConnectionTreeRow?.Group;

        var rows = new List<ConnectionTreeRowViewModel>(ConnectionGroups.Count + Connections.Count);

        for (int i = 0; i < ConnectionGroups.Count; i++)
        {
            var groupVm = ConnectionGroups[i];
            rows.Add(ConnectionTreeRowViewModel.FromGroup(groupVm));

            if (!groupVm.IsExpanded)
                continue;

            for (int j = 0; j < Connections.Count; j++)
            {
                var conn = Connections[j];
                if (string.Equals(conn.Profile.GroupId, groupVm.Id, StringComparison.OrdinalIgnoreCase))
                    rows.Add(ConnectionTreeRowViewModel.FromConnection(conn));
            }
        }

        for (int j = 0; j < Connections.Count; j++)
        {
            var conn = Connections[j];
            if (string.IsNullOrWhiteSpace(conn.Profile.GroupId))
                rows.Add(ConnectionTreeRowViewModel.FromConnection(conn));
        }

        _isSyncingConnectionSelection = true;
        try
        {
            ConnectionTree.ReplaceAll(rows);
            if (prevSelectedConn is not null)
            {
                SelectedConnectionTreeRow = rows.FirstOrDefault(
                    r => r.Connection is not null && ReferenceEquals(r.Connection, prevSelectedConn));
            }
            else if (prevSelectedGroup is not null)
            {
                SelectedConnectionTreeRow = rows.FirstOrDefault(
                    r => r.Group is not null && ReferenceEquals(r.Group, prevSelectedGroup));
            }
            else
            {
                SelectedConnectionTreeRow = null;
            }
        }
        finally
        {
            _isSyncingConnectionSelection = false;
        }
    }

    private void RebuildFilteredQuickConnections()
    {
        FilteredQuickConnectionRows.Clear();
        var filter = (ConnectionQuickFilter ?? string.Empty).Trim();

        bool Matches(ConnectionItemViewModel item) =>
            string.IsNullOrEmpty(filter)
            || item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || item.Endpoint.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || item.EngineBadge.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(item.GroupName)
                && item.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase));

        if (ConnectionGroups.Count == 0)
        {
            foreach (var item in Connections)
            {
                if (Matches(item))
                    FilteredQuickConnectionRows.Add(new QuickConnectionRowViewModel { Connection = item });
            }
        }
        else
        {
            bool hasGroupSection = false;
            foreach (var group in ConnectionGroups)
            {
                var matchingInGroup = Connections
                    .Where(c => string.Equals(c.Profile.GroupId, group.Id, StringComparison.OrdinalIgnoreCase) && Matches(c))
                    .ToList();

                if (matchingInGroup.Count == 0)
                    continue;

                hasGroupSection = true;
                FilteredQuickConnectionRows.Add(new QuickConnectionRowViewModel { Group = group });
                foreach (var item in matchingInGroup)
                {
                    FilteredQuickConnectionRows.Add(new QuickConnectionRowViewModel
                    {
                        Connection = item,
                        IsIndented = true
                    });
                }
            }

            var matchingUngrouped = Connections
                .Where(c => string.IsNullOrWhiteSpace(c.Profile.GroupId) && Matches(c))
                .ToList();

            if (matchingUngrouped.Count > 0)
            {
                if (hasGroupSection)
                    FilteredQuickConnectionRows.Add(new QuickConnectionRowViewModel { SectionLabel = "UNGROUPED" });

                foreach (var item in matchingUngrouped)
                    FilteredQuickConnectionRows.Add(new QuickConnectionRowViewModel { Connection = item });
            }
        }

        OnPropertyChanged(nameof(HasFilteredQuickConnections));
    }

    private void NotifyConnectionMetadataChanged()
    {
        OnPropertyChanged(nameof(HasActiveConnection));
        OnPropertyChanged(nameof(SupportsDatabaseSwitching));
        OnPropertyChanged(nameof(HasActiveDatabase));
        OnPropertyChanged(nameof(IsDatabasePromptState));
        OnPropertyChanged(nameof(QuickConnectionLabel));
        OnPropertyChanged(nameof(QuickDatabaseLabel));
        OnPropertyChanged(nameof(ActiveEffectiveEngine));
        OnPropertyChanged(nameof(IsActiveMariaDb));
        OnPropertyChanged(nameof(IsActiveMySql));
        OnPropertyChanged(nameof(IsActivePostgres));
        OnPropertyChanged(nameof(IsActiveSqlite));
        OnPropertyChanged(nameof(IsModeReadOnly));
        OnPropertyChanged(nameof(IsModeReadWrite));
        OnPropertyChanged(nameof(IsModeFull));
        OnPropertyChanged(nameof(QuickAccessModeLabel));
        OnPropertyChanged(nameof(ActiveConnectionTitle));
        OnPropertyChanged(nameof(ActiveEnvironmentBadge));
        OnPropertyChanged(nameof(ActiveAccessModeBadge));
        OnPropertyChanged(nameof(EnvironmentBannerBrush));
        NotifyTopBarChromeChanged();
        foreach (var t in Tabs)
            t.NotifyAccessModeUpdated();
    }

    private void PersistConnections()
    {
        _storage.SaveConnections([.. Connections.Select(c => c.Profile)]);
    }

    private void PersistConnectionGroups()
    {
        _storage.SaveConnectionGroups([.. ConnectionGroups.Select(g => g.Group)]);
    }

    private void SyncCollapsedGroupIdsIntoSession()
    {
        _workspaceSession.CollapsedConnectionGroupIds = ConnectionGroups
            .Where(g => !g.IsExpanded)
            .Select(g => g.Id)
            .ToList();
    }

    public string? ResolveScriptFullPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        try
        {
            return _scriptStore.ResolveFullPath(EffectiveScriptsDirectory, relativePath);
        }
        catch
        {
            return null;
        }
    }

    public string GetCurrentScopeDirectoryFullPath()
    {
        var scopeDir = _scriptStore.GetScopeRelativeDirectory(_workspaceSession, _activeWorkspaceScope, ActiveProfile);
        return _scriptStore.ResolveFullPath(EffectiveScriptsDirectory, scopeDir);
    }

    public void NotifyTabSqlChanged(QueryTabViewModel tab)
    {
        if (_isLoadingState || _isSwitchingWorkspace)
            return;

        tab.IsFileDirty = true;
        ScheduleDebouncedAutoSave();
    }

    public void FlushDirtyTabs()
    {
        CancelPendingAutoSave();

        var scopeDir = _scriptStore.GetScopeRelativeDirectory(_workspaceSession, _activeWorkspaceScope, ActiveProfile);
        var reserved = new HashSet<string>(
            Tabs.Where(t => !string.IsNullOrWhiteSpace(t.RelativeFilePath))
                .Select(t => ScriptFileStore.NormalizeRelativePath(t.RelativeFilePath!)),
            StringComparer.OrdinalIgnoreCase);

        bool metadataChanged = false;
        foreach (var tab in Tabs)
        {
            if (!tab.IsFileDirty)
                continue;

            if (string.IsNullOrWhiteSpace(tab.RelativeFilePath))
            {
                if (string.IsNullOrWhiteSpace(tab.SqlText))
                {
                    tab.IsFileDirty = false;
                    continue;
                }

                tab.RelativeFilePath = _scriptStore.AllocateUniqueRelativePath(
                    EffectiveScriptsDirectory,
                    scopeDir,
                    tab.Title,
                    reserved);
                metadataChanged = true;
            }

            _scriptStore.WriteScript(EffectiveScriptsDirectory, tab.RelativeFilePath!, tab.SqlText);
            tab.IsFileDirty = false;
            tab.NotifyFilePathChanged();
        }

        if (metadataChanged)
        {
            SnapshotCurrentScopeIntoSession();
            _storage.SaveSession(_workspaceSession);
        }
    }

    public void RenameTab(QueryTabViewModel tab, string? newTitle)
    {
        var trimmed = (newTitle ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return;

        tab.Title = trimmed;

        var reserved = new HashSet<string>(
            Tabs.Where(t => !ReferenceEquals(t, tab) && !string.IsNullOrWhiteSpace(t.RelativeFilePath))
                .Select(t => ScriptFileStore.NormalizeRelativePath(t.RelativeFilePath!)),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(tab.RelativeFilePath))
        {
            if (tab.IsFileDirty)
                _scriptStore.WriteScript(EffectiveScriptsDirectory, tab.RelativeFilePath, tab.SqlText);

            tab.RelativeFilePath = _scriptStore.RenameScript(
                EffectiveScriptsDirectory,
                tab.RelativeFilePath,
                trimmed,
                reserved);
        }
        else
        {
            var scopeDir = _scriptStore.GetScopeRelativeDirectory(_workspaceSession, _activeWorkspaceScope, ActiveProfile);
            tab.RelativeFilePath = _scriptStore.AllocateUniqueRelativePath(
                EffectiveScriptsDirectory,
                scopeDir,
                trimmed,
                reserved);
            _scriptStore.WriteScript(EffectiveScriptsDirectory, tab.RelativeFilePath, tab.SqlText);
        }

        tab.IsFileDirty = false;
        tab.NotifyFilePathChanged();
        SnapshotCurrentScopeIntoSession();
        _storage.SaveSession(_workspaceSession);
    }

    public void SyncTabFileNameWithTitle(QueryTabViewModel tab)
    {
        if (string.IsNullOrWhiteSpace(tab.RelativeFilePath))
            return;

        RenameTab(tab, tab.Title);
    }

    public void RevealTabInExplorer(QueryTabViewModel tab)
    {
        if (tab.IsFileDirty)
            FlushDirtyTabs();

        var fullPath = tab.FullFilePath;
        if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
            OpenPathInExplorer?.Invoke(fullPath, true);
        else
            OpenCurrentScopeScriptsFolder();
    }

    [RelayCommand]
    public void OpenCurrentScopeScriptsFolder()
    {
        var dir = GetCurrentScopeDirectoryFullPath();
        Directory.CreateDirectory(dir);
        OpenPathInExplorer?.Invoke(dir, false);
    }

    public (bool Success, string Message) ChangeScriptsDirectory(string? newDirectory)
    {
        CancelPendingAutoSave();
        FlushDirtyTabs();
        SnapshotCurrentScopeIntoSession();

        var oldRoot = EffectiveScriptsDirectory;
        var normalizedNew = string.IsNullOrWhiteSpace(newDirectory) ? null : newDirectory.Trim();
        var targetRoot = normalizedNew ?? _storage.DefaultScriptsDirectory;

        var (success, message, _) = _scriptStore.MigrateScriptsDirectory(_workspaceSession, oldRoot, targetRoot);
        if (!success)
            return (false, message);

        ScriptsDirectory = normalizedNew;
        PersistSettings();
        _storage.SaveSession(_workspaceSession);
        return (true, message);
    }

    private void ScheduleDebouncedAutoSave()
    {
        CancelPendingAutoSave();
        _autoSaveCts = new CancellationTokenSource();
        var token = _autoSaveCts.Token;
        _ = DebouncedAutoSaveAsync(token);
    }

    private void CancelPendingAutoSave()
    {
        if (_autoSaveCts is null)
            return;

        _autoSaveCts.Cancel();
        _autoSaveCts.Dispose();
        _autoSaveCts = null;
    }

    private async Task DebouncedAutoSaveAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(AutoSaveDebounceMs, ct);
            if (!ct.IsCancellationRequested && !_isSwitchingWorkspace && !_isLoadingState)
                FlushDirtyTabs();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SwitchWorkspaceScope(DatabaseScopeKey targetScope, ConnectionProfile? profile)
    {
        if (targetScope == _activeWorkspaceScope)
        {
            if (profile is not null)
                _scriptStore.EnsureConnectionFolderName(_workspaceSession, profile);
            return;
        }

        CancelPendingAutoSave();
        FlushDirtyTabs();
        SnapshotCurrentScopeIntoSession();
        LoadWorkspaceIntoTabs(targetScope, profile);
        _storage.SaveSession(_workspaceSession);
    }

    private void LoadWorkspaceIntoTabs(DatabaseScopeKey targetScope, ConnectionProfile? profile, int? defaultRowLimitOverride = null)
    {
        _isSwitchingWorkspace = true;
        try
        {
            _activeWorkspaceScope = targetScope;
            var defaultRowLimit = defaultRowLimitOverride ?? _storage.LoadSettings().DefaultRowLimit;
            var scopeKey = targetScope.ToStorageKey();
            var scopeDir = _scriptStore.GetScopeRelativeDirectory(_workspaceSession, targetScope, profile);

            var loadedTabs = new List<QueryTabViewModel>();
            var trackedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int savedActiveIdx = 0;

            if (_workspaceSession.Workspaces.TryGetValue(scopeKey, out var workspace))
            {
                savedActiveIdx = workspace.ActiveTabIndex;
                foreach (var savedTab in workspace.Tabs)
                {
                    if (!string.IsNullOrWhiteSpace(savedTab.RelativeFilePath))
                    {
                        var normalizedPath = ScriptFileStore.NormalizeRelativePath(savedTab.RelativeFilePath);
                        if (_scriptStore.TryReadScript(EffectiveScriptsDirectory, normalizedPath, out var sql))
                        {
                            trackedPaths.Add(normalizedPath);
                            loadedTabs.Add(new QueryTabViewModel(
                                this,
                                savedTab.Title,
                                sql,
                                savedTab.Id,
                                normalizedPath)
                            {
                                BrowseSchema = savedTab.BrowseSchema,
                                BrowseTable = savedTab.BrowseTable,
                                RowLimit = savedTab.RowLimit > 0 ? savedTab.RowLimit : defaultRowLimit,
                                ResultViewMode = savedTab.ResultViewMode
                            });
                        }
                    }
                    else
                    {
                        loadedTabs.Add(new QueryTabViewModel(this, savedTab.Title, string.Empty, savedTab.Id)
                        {
                            BrowseSchema = savedTab.BrowseSchema,
                            BrowseTable = savedTab.BrowseTable,
                            RowLimit = savedTab.RowLimit > 0 ? savedTab.RowLimit : defaultRowLimit,
                            ResultViewMode = savedTab.ResultViewMode
                        });
                    }
                }
            }

            foreach (var relPath in _scriptStore.DiscoverUntrackedSqlFiles(EffectiveScriptsDirectory, scopeDir, trackedPaths))
            {
                if (_scriptStore.TryReadScript(EffectiveScriptsDirectory, relPath, out var sql))
                {
                    var title = Path.GetFileNameWithoutExtension(relPath);
                    loadedTabs.Add(new QueryTabViewModel(this, title, sql, relativeFilePath: relPath)
                    {
                        RowLimit = defaultRowLimit
                    });
                }
            }

            if (loadedTabs.Count == 0)
            {
                loadedTabs.Add(new QueryTabViewModel(this, "Query 1")
                {
                    RowLimit = defaultRowLimit
                });
            }

            foreach (var oldTab in Tabs)
                oldTab.Dispose();
            Tabs.Clear();
            foreach (var tab in loadedTabs)
                Tabs.Add(tab);

            ActiveTab = Tabs[Math.Clamp(savedActiveIdx, 0, Tabs.Count - 1)];
            _queryCounter = ComputeNextQueryCounter(Tabs);
            SnapshotCurrentScopeIntoSession();
        }
        finally
        {
            _isSwitchingWorkspace = false;
        }
    }

    private static void RequestMemoryTrim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    private void SnapshotCurrentScopeIntoSession()
    {
        _workspaceSession.ActiveConnectionId = ActiveProfile?.Id;
        _workspaceSession.LastDatabasesByConnection = new Dictionary<string, string>(_lastDatabasesByConnection, StringComparer.OrdinalIgnoreCase);
        SyncCollapsedGroupIdsIntoSession();
        _workspaceSession.Tabs.Clear();

        var scopeKey = _activeWorkspaceScope.ToStorageKey();
        _workspaceSession.Workspaces[scopeKey] = new DatabaseTabWorkspace
        {
            ConnectionId = _activeWorkspaceScope.ConnectionId,
            DatabaseName = _activeWorkspaceScope.DatabaseName,
            ActiveTabIndex = ActiveTab is null ? 0 : Math.Max(0, Tabs.IndexOf(ActiveTab)),
            Tabs = Tabs.Select(t => new SavedTabState
            {
                Id = t.Id,
                Title = t.Title,
                Sql = null,
                RelativeFilePath = t.RelativeFilePath,
                ConnectionId = _activeWorkspaceScope.ConnectionId,
                DatabaseName = _activeWorkspaceScope.DatabaseName,
                BrowseSchema = t.BrowseSchema,
                BrowseTable = t.BrowseTable,
                RowLimit = t.RowLimit,
                ResultViewMode = t.ResultViewMode
            }).ToList()
        };
    }

    private static int ComputeNextQueryCounter(IReadOnlyList<QueryTabViewModel> tabs)
    {
        int maxN = 0;
        foreach (var tab in tabs)
        {
            if (tab.Title.StartsWith("Query ", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(tab.Title[6..].Trim(), out int n)
                && n > maxN)
            {
                maxN = n;
            }
        }
        return Math.Max(maxN + 1, tabs.Count + 1);
    }
}
