using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;
using DbSharper.Core.Transfer;

namespace DbSharper.ViewModels;

public partial class CopyDatabaseDialogViewModel : ObservableObject
{
    private readonly AppStorageService _storage;
    private readonly DatabaseTransferService _transferService = new();
    private readonly CliToolsConfig _cliTools;
    private readonly List<ConnectionItemViewModel> _allConnections;
    private readonly Dictionary<string, string?> _passwordCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SelectableTableViewModel> _allSourceTables = [];
    private CancellationTokenSource? _runCts;

    public Func<string, Task<string?>>? PromptPasswordAsync { get; set; }
    public Func<string, string, string, Task<bool>>? ConfirmDestructiveSqlAsync { get; set; }

    public ObservableCollection<ConnectionItemViewModel> SourceConnections { get; } = [];
    public ObservableCollection<ConnectionItemViewModel> CompatibleTargetConnections { get; } = [];
    public ObservableCollection<string> SourceDatabases { get; } = [];
    public ObservableCollection<string> TargetExistingDatabases { get; } = [];
    public ObservableCollection<SelectableTableViewModel> FilteredTables { get; } = [];

    public IReadOnlyList<TransferScopeOption> ScopeOptions { get; } =
    [
        new("Schema & Data", TransferScope.SchemaAndData),
        new("Schema Only (DDL)", TransferScope.SchemaOnly),
        new("Data Only (Rows)", TransferScope.DataOnly)
    ];

    public IReadOnlyList<TargetDatabaseModeOption> TargetModeOptions { get; } =
    [
        new("Create New Database", TargetDatabaseMode.CreateNew),
        new("Use Existing Database", TargetDatabaseMode.UseExisting),
        new("Drop & Recreate Database", TargetDatabaseMode.DropAndRecreate)
    ];

    public IReadOnlyList<TransferMethodOption> MethodOptions { get; } =
    [
        new("Auto (Prefer CLI pipe if available)", TransferMethod.Auto),
        new("Native CLI Pipe (pg_dump/mysqldump)", TransferMethod.NativeCli),
        new("Built-in C# Streaming", TransferMethod.BuiltIn)
    ];

    [ObservableProperty]
    public partial ConnectionItemViewModel? SourceConnection { get; set; }

    [ObservableProperty]
    public partial string SourceDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ConnectionItemViewModel? TargetConnection { get; set; }

    [ObservableProperty]
    public partial string TargetDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TargetDatabaseModeOption SelectedTargetModeOption { get; set; }

    [ObservableProperty]
    public partial TransferScopeOption SelectedScopeOption { get; set; }

    [ObservableProperty]
    public partial TransferMethodOption SelectedMethodOption { get; set; }

    [ObservableProperty]
    public partial bool EntireDatabase { get; set; } = true;

    [ObservableProperty]
    public partial string TableFilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeDropTableStatements { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingSourceMetadata { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingTargetDatabases { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Select source and target servers to copy a database.";

    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EffectiveMethodHint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? BlockingError { get; set; }

    [ObservableProperty]
    public partial string? SafetyWarning { get; set; }

    [ObservableProperty]
    public partial bool CopySucceeded { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public string? TargetConnectionId => TargetConnection?.Id;
    public bool IsSourceServerEngine => SourceConnection is not null && SourceConnection.Profile.Engine != DatabaseEngine.Sqlite;
    public bool IsTargetServerEngine => TargetConnection is not null && TargetConnection.Profile.Engine != DatabaseEngine.Sqlite;
    public bool ShowTableChecklist => !EntireDatabase;
    public bool HasBlockingError => !string.IsNullOrWhiteSpace(BlockingError);
    public bool HasSafetyWarning => !string.IsNullOrWhiteSpace(SafetyWarning);
    public bool HasLogText => !string.IsNullOrWhiteSpace(LogText);
    public string SelectedTablesSummary => EntireDatabase
        ? "All tables and objects"
        : $"{_allSourceTables.Count(t => t.IsSelected)} of {_allSourceTables.Count} tables selected";

    public bool CanStartCopy =>
        !IsRunning
        && SourceConnection is not null
        && TargetConnection is not null
        && string.IsNullOrWhiteSpace(BlockingError)
        && (EntireDatabase || _allSourceTables.Any(t => t.IsSelected));

    public CopyDatabaseDialogViewModel(
        AppStorageService storage,
        IEnumerable<ConnectionItemViewModel> connections,
        CliToolsConfig cliTools,
        ConnectionItemViewModel? preselectedSourceConnection = null,
        string? preselectedSourceDatabase = null)
    {
        _storage = storage;
        _cliTools = cliTools;
        _allConnections = connections.ToList();
        SelectedScopeOption = ScopeOptions[0];
        SelectedTargetModeOption = TargetModeOptions[0];
        SelectedMethodOption = MethodOptions[0];

        foreach (var c in _allConnections)
            SourceConnections.Add(c);

        var initial = preselectedSourceConnection ?? SourceConnections.FirstOrDefault(c => c.IsConnected) ?? SourceConnections.FirstOrDefault();
        if (initial is not null)
        {
            _pendingPreselectedSourceDb = preselectedSourceDatabase;
            SourceConnection = initial;
        }
    }

    private string? _pendingPreselectedSourceDb;

    partial void OnSourceConnectionChanged(ConnectionItemViewModel? value)
    {
        OnPropertyChanged(nameof(IsSourceServerEngine));
        SourceDatabases.Clear();
        _allSourceTables.Clear();
        FilteredTables.Clear();
        RebuildCompatibleTargets();

        if (value is not null)
        {
            if (value.Profile.Engine == DatabaseEngine.Sqlite)
            {
                var name = Path.GetFileName(value.Profile.FilePath);
                SourceDatabase = string.IsNullOrWhiteSpace(name) ? "sqlite" : name;
                SourceDatabases.Add(SourceDatabase);
                _ = LoadSourceTablesAsync();
            }
            else
            {
                SourceDatabase = value.Profile.Database;
                _ = LoadSourceDatabasesAsync();
            }
        }

        SuggestTargetDatabaseName();
        ValidateAndRefreshHints();
    }

    partial void OnSourceDatabaseChanged(string value)
    {
        SuggestTargetDatabaseName();
        ValidateAndRefreshHints();
        if (SourceConnection is not null && !string.IsNullOrWhiteSpace(value) && SourceConnection.Profile.Engine != DatabaseEngine.Sqlite)
            _ = LoadSourceTablesAsync();
    }

    partial void OnTargetConnectionChanged(ConnectionItemViewModel? value)
    {
        OnPropertyChanged(nameof(IsTargetServerEngine));
        TargetExistingDatabases.Clear();

        if (value is not null && value.Profile.Engine == DatabaseEngine.Sqlite)
        {
            TargetDatabase = Path.GetFileName(value.Profile.FilePath);
        }
        else
        {
            SuggestTargetDatabaseName();
            if (value is not null)
                _ = LoadTargetDatabasesAsync();
        }

        ValidateAndRefreshHints();
    }

    partial void OnTargetDatabaseChanged(string value) => ValidateAndRefreshHints();
    partial void OnSelectedTargetModeOptionChanged(TargetDatabaseModeOption value) => ValidateAndRefreshHints();
    partial void OnSelectedMethodOptionChanged(TransferMethodOption value) => ValidateAndRefreshHints();

    partial void OnEntireDatabaseChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowTableChecklist));
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartCopy));
        if (!value && _allSourceTables.Count == 0 && SourceConnection is not null)
            _ = LoadSourceTablesAsync();
    }

    partial void OnTableFilterTextChanged(string value) => RebuildFilteredTables();
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStartCopy));
    partial void OnBlockingErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasBlockingError));
        OnPropertyChanged(nameof(CanStartCopy));
    }
    partial void OnSafetyWarningChanged(string? value) => OnPropertyChanged(nameof(HasSafetyWarning));
    partial void OnLogTextChanged(string value) => OnPropertyChanged(nameof(HasLogText));

    [RelayCommand]
    private async Task RefreshSourceDatabasesAsync()
    {
        if (SourceConnection is not null && SourceConnection.Profile.Engine != DatabaseEngine.Sqlite)
            await LoadSourceDatabasesAsync();
    }

    [RelayCommand]
    private async Task RefreshTargetDatabasesAsync()
    {
        if (TargetConnection is not null && TargetConnection.Profile.Engine != DatabaseEngine.Sqlite)
            await LoadTargetDatabasesAsync();
    }

    [RelayCommand]
    private void SelectAllTables()
    {
        foreach (var t in FilteredTables)
            t.IsSelected = true;
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartCopy));
    }

    [RelayCommand]
    private void ClearAllTables()
    {
        foreach (var t in FilteredTables)
            t.IsSelected = false;
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartCopy));
    }

    [RelayCommand]
    private async Task StartCopyAsync()
    {
        if (!CanStartCopy || SourceConnection is null || TargetConnection is null)
            return;

        bool needsConfirm = TargetConnection.Profile.Environment == EnvironmentKind.Production
            || SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate;

        if (needsConfirm && ConfirmDestructiveSqlAsync is not null)
        {
            var reason = SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate
                ? $"This will DROP and recreate '{TargetDatabase}' on '{TargetConnection.Name}' before copying from '{SourceConnection.Name}/{SourceDatabase}'."
                : $"You are copying data into a {TargetConnection.EnvironmentLabel} connection ('{TargetConnection.Name}').";

            var preview = $"-- Source: {SourceConnection.Name} ({SourceConnection.Profile.GetDisplayEndpoint()}) / {SourceDatabase}\n" +
                          $"-- Target: {TargetConnection.Name} ({TargetConnection.Profile.GetDisplayEndpoint()}) / {TargetDatabase}\n" +
                          $"-- Mode: {SelectedTargetModeOption.Mode}\n-- Scope: {SelectedScopeOption.Label}";

            var confirmed = await ConfirmDestructiveSqlAsync(TargetConnection.EnvironmentLabel, reason, preview);
            if (!confirmed)
                return;
        }

        var srcPassword = await ResolvePasswordAsync(SourceConnection);
        if (SourceConnection.Profile.Engine != DatabaseEngine.Sqlite && SourceConnection.Profile.PromptForPassword && srcPassword is null)
            return;

        var dstPassword = SourceConnection.Id == TargetConnection.Id
            ? srcPassword
            : await ResolvePasswordAsync(TargetConnection);
        if (TargetConnection.Profile.Engine != DatabaseEngine.Sqlite && TargetConnection.Profile.PromptForPassword && dstPassword is null)
            return;

        IsRunning = true;
        CopySucceeded = false;
        HasError = false;
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        LogText = string.Empty;
        StatusText = "Starting database copy...";

        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var logSb = new StringBuilder();

        var progress = new Progress<TransferProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                StatusText = p.Detail;
                if (p.Percent.HasValue)
                {
                    IsProgressIndeterminate = false;
                    ProgressPercent = p.Percent.Value;
                }
                if (!string.IsNullOrWhiteSpace(p.LogLine))
                {
                    logSb.AppendLine(p.LogLine);
                    LogText = logSb.ToString();
                }
            });
        });

        var selectedTables = EntireDatabase
            ? null
            : _allSourceTables.Where(t => t.IsSelected).Select(t => t.ToTableRef()).ToList();

        var request = new DatabaseCopyRequest
        {
            SourceProfile = SourceConnection.Profile,
            SourcePassword = srcPassword,
            SourceDatabaseName = SourceDatabase,
            TargetProfile = TargetConnection.Profile,
            TargetPassword = dstPassword,
            TargetDatabaseName = TargetDatabase,
            Method = SelectedMethodOption.Method,
            Scope = SelectedScopeOption.Scope,
            TargetMode = SelectedTargetModeOption.Mode,
            SelectedTables = selectedTables,
            IncludeDropTableStatements = IncludeDropTableStatements,
            CliTools = _cliTools
        };

        var result = await Task.Run(() => _transferService.CopyDatabaseAsync(request, progress, _runCts.Token));

        IsRunning = false;
        IsProgressIndeterminate = false;

        if (result.Succeeded)
        {
            CopySucceeded = true;
            ProgressPercent = 100;
            StatusText = $"Copy completed in {result.Elapsed.TotalSeconds:F1}s via {result.EngineUsed}.";
            foreach (var w in result.Warnings)
                logSb.AppendLine($"WARNING: {w}");
            LogText = logSb.ToString();
        }
        else
        {
            HasError = true;
            StatusText = result.WasCancelled ? "Database copy cancelled." : $"Copy failed: {result.ErrorMessage}";
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                logSb.AppendLine($"ERROR: {result.ErrorMessage}");
                LogText = logSb.ToString();
            }
        }
    }

    [RelayCommand]
    private void CancelCopy() => _runCts?.Cancel();

    private void RebuildCompatibleTargets()
    {
        var previousTargetId = TargetConnection?.Id;
        CompatibleTargetConnections.Clear();
        if (SourceConnection is null)
            return;

        var srcEngine = SourceConnection.Profile.Engine;
        foreach (var conn in _allConnections)
        {
            bool compatible = conn.Profile.Engine == srcEngine
                || (srcEngine is DatabaseEngine.MySql or DatabaseEngine.MariaDb
                    && conn.Profile.Engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb);

            if (compatible)
                CompatibleTargetConnections.Add(conn);
        }

        TargetConnection = CompatibleTargetConnections.FirstOrDefault(c => c.Id == previousTargetId)
            ?? CompatibleTargetConnections.FirstOrDefault(c => c.Id != SourceConnection.Id)
            ?? CompatibleTargetConnections.FirstOrDefault();
    }

    private void SuggestTargetDatabaseName()
    {
        if (SourceConnection is null || TargetConnection is null)
            return;

        if (TargetConnection.Profile.Engine == DatabaseEngine.Sqlite)
        {
            TargetDatabase = Path.GetFileName(TargetConnection.Profile.FilePath);
            return;
        }

        if (string.IsNullOrWhiteSpace(SourceDatabase))
            return;

        bool sameConnection = SourceConnection.Id == TargetConnection.Id;
        if (string.IsNullOrWhiteSpace(TargetDatabase) || TargetDatabase == SourceDatabase || TargetDatabase == $"{SourceDatabase}_copy")
        {
            TargetDatabase = sameConnection ? $"{SourceDatabase}_copy" : SourceDatabase;
        }
    }

    private void ValidateAndRefreshHints()
    {
        if (SourceConnection is null || TargetConnection is null)
        {
            EffectiveMethodHint = string.Empty;
            BlockingError = SourceConnection is null
                ? "Select a source connection."
                : "No compatible target connection found. Create another connection with the same engine first.";
            SafetyWarning = null;
            OnPropertyChanged(nameof(CanStartCopy));
            return;
        }

        var compat = DatabaseTransferService.ValidateCopyCompatibility(
            SourceConnection.Profile,
            SourceDatabase,
            TargetConnection.Profile,
            TargetDatabase);

        var methodRes = _transferService.ResolveCopyMethod(
            SourceConnection.Profile.Engine,
            TargetConnection.Profile.Engine,
            SelectedMethodOption.Method,
            _cliTools);

        EffectiveMethodHint = methodRes.Description;
        BlockingError = !compat.IsValid ? compat.ErrorMessage : methodRes.MissingToolError;

        if (TargetConnection.Profile.Environment == EnvironmentKind.Production)
            SafetyWarning = "Target is a PRODUCTION connection. Verify destination database and mode before starting.";
        else if (SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate)
            SafetyWarning = "Drop & Recreate will permanently drop the target database before copying.";
        else
            SafetyWarning = compat.WarningMessage;

        OnPropertyChanged(nameof(CanStartCopy));
    }

    private async Task LoadSourceDatabasesAsync()
    {
        if (SourceConnection is null)
            return;

        IsLoadingSourceMetadata = true;
        try
        {
            var password = await ResolvePasswordAsync(SourceConnection);
            if (SourceConnection.Profile.PromptForPassword && password is null)
                return;

            var desired = !string.IsNullOrWhiteSpace(_pendingPreselectedSourceDb)
                ? _pendingPreselectedSourceDb
                : (!string.IsNullOrWhiteSpace(SourceDatabase) ? SourceDatabase : SourceConnection.Profile.Database);
            _pendingPreselectedSourceDb = null;

            var dbs = await _transferService.ListDatabasesAsync(SourceConnection.Profile, password);
            SourceDatabases.Clear();
            foreach (var db in dbs)
                SourceDatabases.Add(db);

            if (!string.IsNullOrWhiteSpace(desired) && SourceDatabases.Contains(desired, StringComparer.OrdinalIgnoreCase))
                SourceDatabase = SourceDatabases.First(d => d.Equals(desired, StringComparison.OrdinalIgnoreCase));
            else if (SourceDatabases.Count > 0)
                SourceDatabase = SourceDatabases[0];
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load source databases: {ex.Message}";
        }
        finally
        {
            IsLoadingSourceMetadata = false;
        }
    }

    private async Task LoadTargetDatabasesAsync()
    {
        if (TargetConnection is null)
            return;

        IsLoadingTargetDatabases = true;
        try
        {
            var password = await ResolvePasswordAsync(TargetConnection);
            if (TargetConnection.Profile.PromptForPassword && password is null)
                return;

            var dbs = await _transferService.ListDatabasesAsync(TargetConnection.Profile, password);
            TargetExistingDatabases.Clear();
            foreach (var db in dbs)
                TargetExistingDatabases.Add(db);
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load target databases: {ex.Message}";
        }
        finally
        {
            IsLoadingTargetDatabases = false;
        }
    }

    private async Task LoadSourceTablesAsync()
    {
        if (SourceConnection is null)
            return;

        IsLoadingSourceMetadata = true;
        try
        {
            var password = await ResolvePasswordAsync(SourceConnection);
            if (SourceConnection.Profile.Engine != DatabaseEngine.Sqlite && SourceConnection.Profile.PromptForPassword && password is null)
                return;

            var tables = await _transferService.ListTablesAsync(SourceConnection.Profile, password, SourceDatabase);
            _allSourceTables.Clear();
            foreach (var t in tables)
            {
                var item = new SelectableTableViewModel(t, isSelected: true);
                item.PropertyChanged += (_, _) =>
                {
                    OnPropertyChanged(nameof(SelectedTablesSummary));
                    OnPropertyChanged(nameof(CanStartCopy));
                };
                _allSourceTables.Add(item);
            }

            RebuildFilteredTables();
            OnPropertyChanged(nameof(SelectedTablesSummary));
            OnPropertyChanged(nameof(CanStartCopy));
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load source tables: {ex.Message}";
        }
        finally
        {
            IsLoadingSourceMetadata = false;
        }
    }

    private void RebuildFilteredTables()
    {
        FilteredTables.Clear();
        var filter = (TableFilterText ?? string.Empty).Trim();
        foreach (var t in _allSourceTables)
        {
            if (string.IsNullOrEmpty(filter) || t.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                FilteredTables.Add(t);
        }
    }

    private async Task<string?> ResolvePasswordAsync(ConnectionItemViewModel conn)
    {
        if (conn.Profile.Engine == DatabaseEngine.Sqlite)
            return null;

        if (!conn.Profile.PromptForPassword)
            return _storage.DecryptPassword(conn.Profile);

        if (_passwordCache.TryGetValue(conn.Id, out var cached))
            return cached;

        if (PromptPasswordAsync is null)
            return null;

        var entered = await PromptPasswordAsync(conn.Name);
        if (entered is not null)
            _passwordCache[conn.Id] = entered;
        return entered;
    }
}
