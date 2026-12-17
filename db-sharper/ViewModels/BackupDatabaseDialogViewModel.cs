using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;
using DbSharper.Core.Transfer;

namespace DbSharper.ViewModels;

public partial class BackupDatabaseDialogViewModel : ObservableObject
{
    private readonly AppStorageService _storage;
    private readonly DatabaseTransferService _transferService = new();
    private readonly CliToolsConfig _cliTools;
    private readonly string _defaultBackupDir;
    private readonly Dictionary<string, string?> _passwordCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SelectableTableViewModel> _allTables = [];
    private CancellationTokenSource? _runCts;
    private bool _suppressAutoPathUpdate;

    public Func<string, Task<string?>>? PromptPasswordAsync { get; set; }
    public Func<string, string, string, Task<string?>>? PickSaveFileAsync { get; set; }
    public Action<string, bool>? OpenPathInExplorer { get; set; }

    public ObservableCollection<ConnectionItemViewModel> AvailableConnections { get; } = [];
    public ObservableCollection<string> AvailableDatabases { get; } = [];
    public ObservableCollection<BackupFormatOption> FormatOptions { get; } = [];
    public ObservableCollection<SelectableTableViewModel> FilteredTables { get; } = [];

    public IReadOnlyList<TransferScopeOption> ScopeOptions { get; } =
    [
        new("Schema & Data", TransferScope.SchemaAndData),
        new("Schema Only (DDL)", TransferScope.SchemaOnly),
        new("Data Only (INSERT)", TransferScope.DataOnly)
    ];

    public IReadOnlyList<TransferMethodOption> MethodOptions { get; } =
    [
        new("Auto (Prefer CLI if available)", TransferMethod.Auto),
        new("Native CLI Tool (pg_dump / mysqldump)", TransferMethod.NativeCli),
        new("Built-in C# Engine", TransferMethod.BuiltIn)
    ];

    [ObservableProperty]
    public partial ConnectionItemViewModel? SelectedConnection { get; set; }

    [ObservableProperty]
    public partial string SelectedDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BackupFormatOption? SelectedFormatOption { get; set; }

    [ObservableProperty]
    public partial TransferScopeOption SelectedScopeOption { get; set; }

    [ObservableProperty]
    public partial TransferMethodOption SelectedMethodOption { get; set; }

    [ObservableProperty]
    public partial string OutputFilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EntireDatabase { get; set; } = true;

    [ObservableProperty]
    public partial string TableFilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeDropStatements { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeCreateDatabase { get; set; }

    [ObservableProperty]
    public partial bool WrapInTransaction { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingMetadata { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Configure backup options and click Start Backup.";

    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool BackupSucceeded { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string EffectiveMethodHint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? MissingToolWarning { get; set; }

    public bool HasSelectedConnection => SelectedConnection is not null;
    public bool IsServerEngine => SelectedConnection is not null && SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite;
    public bool IsSqlFormat => SelectedFormatOption?.Format is BackupFormat.SqlPlain or BackupFormat.SqlGzip;
    public bool ShowTableChecklist => !EntireDatabase;
    public bool HasMissingToolWarning => !string.IsNullOrWhiteSpace(MissingToolWarning);
    public bool HasLogText => !string.IsNullOrWhiteSpace(LogText);
    public string SelectedTablesSummary => EntireDatabase
        ? "All tables and objects"
        : $"{_allTables.Count(t => t.IsSelected)} of {_allTables.Count} tables selected";

    public bool CanStartBackup =>
        !IsRunning
        && SelectedConnection is not null
        && (SelectedConnection.Profile.Engine == DatabaseEngine.Sqlite || !string.IsNullOrWhiteSpace(SelectedDatabase))
        && !string.IsNullOrWhiteSpace(OutputFilePath)
        && SelectedFormatOption is not null
        && string.IsNullOrWhiteSpace(MissingToolWarning)
        && (EntireDatabase || _allTables.Any(t => t.IsSelected));

    public BackupDatabaseDialogViewModel(
        AppStorageService storage,
        IEnumerable<ConnectionItemViewModel> connections,
        CliToolsConfig cliTools,
        string defaultBackupDir,
        ConnectionItemViewModel? preselectedConnection = null,
        string? preselectedDatabase = null)
    {
        _storage = storage;
        _cliTools = cliTools;
        _defaultBackupDir = defaultBackupDir;
        SelectedScopeOption = ScopeOptions[0];
        SelectedMethodOption = MethodOptions[0];

        foreach (var c in connections)
            AvailableConnections.Add(c);

        var initial = preselectedConnection ?? AvailableConnections.FirstOrDefault(c => c.IsConnected) ?? AvailableConnections.FirstOrDefault();
        if (initial is not null)
        {
            _pendingPreselectedDb = preselectedDatabase;
            SelectedConnection = initial;
        }
    }

    private string? _pendingPreselectedDb;

    partial void OnSelectedConnectionChanged(ConnectionItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedConnection));
        OnPropertyChanged(nameof(IsServerEngine));
        RebuildFormatOptions();
        AvailableDatabases.Clear();
        _allTables.Clear();
        FilteredTables.Clear();

        if (value is not null)
        {
            if (value.Profile.Engine == DatabaseEngine.Sqlite)
            {
                var dbLabel = Path.GetFileName(value.Profile.FilePath);
                SelectedDatabase = string.IsNullOrWhiteSpace(dbLabel) ? "sqlite" : dbLabel;
                AvailableDatabases.Add(SelectedDatabase);
                UpdateSuggestedOutputFileName();
                _ = LoadTablesAsync();
            }
            else
            {
                SelectedDatabase = value.Profile.Database;
                UpdateSuggestedOutputFileName();
                _ = LoadDatabasesForConnectionAsync();
            }
        }

        RefreshEffectiveMethod();
        OnPropertyChanged(nameof(CanStartBackup));
    }

    partial void OnSelectedDatabaseChanged(string value)
    {
        UpdateSuggestedOutputFileName();
        OnPropertyChanged(nameof(CanStartBackup));
        if (SelectedConnection is not null && !string.IsNullOrWhiteSpace(value) && SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite)
            _ = LoadTablesAsync();
    }

    partial void OnSelectedFormatOptionChanged(BackupFormatOption? value)
    {
        OnPropertyChanged(nameof(IsSqlFormat));
        UpdateSuggestedOutputFileName();
        RefreshEffectiveMethod();
        OnPropertyChanged(nameof(CanStartBackup));
    }

    partial void OnSelectedMethodOptionChanged(TransferMethodOption value)
    {
        RefreshEffectiveMethod();
        OnPropertyChanged(nameof(CanStartBackup));
    }

    partial void OnOutputFilePathChanged(string value) => OnPropertyChanged(nameof(CanStartBackup));

    partial void OnEntireDatabaseChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowTableChecklist));
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartBackup));
        if (!value && _allTables.Count == 0 && SelectedConnection is not null)
            _ = LoadTablesAsync();
    }

    partial void OnTableFilterTextChanged(string value) => RebuildFilteredTables();
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStartBackup));
    partial void OnMissingToolWarningChanged(string? value)
    {
        OnPropertyChanged(nameof(HasMissingToolWarning));
        OnPropertyChanged(nameof(CanStartBackup));
    }
    partial void OnLogTextChanged(string value) => OnPropertyChanged(nameof(HasLogText));

    [RelayCommand]
    private async Task RefreshDatabasesAsync()
    {
        if (SelectedConnection is not null)
            await LoadDatabasesForConnectionAsync();
    }

    [RelayCommand]
    private async Task BrowseOutputFileAsync()
    {
        if (PickSaveFileAsync is null || SelectedFormatOption is null)
            return;

        var format = SelectedFormatOption.Format;
        var ext = BackupFileHelper.GetDefaultExtension(format).TrimStart('.');
        var defaultName = string.IsNullOrWhiteSpace(OutputFilePath)
            ? BackupFileHelper.BuildDefaultBackupFileName(SelectedDatabase, format)
            : Path.GetFileName(OutputFilePath);

        var chosen = await PickSaveFileAsync("Save Database Backup", defaultName, ext);
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            _suppressAutoPathUpdate = true;
            OutputFilePath = chosen;
            _suppressAutoPathUpdate = false;
        }
    }

    [RelayCommand]
    private void SelectAllTables()
    {
        foreach (var t in FilteredTables)
            t.IsSelected = true;
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartBackup));
    }

    [RelayCommand]
    private void ClearAllTables()
    {
        foreach (var t in FilteredTables)
            t.IsSelected = false;
        OnPropertyChanged(nameof(SelectedTablesSummary));
        OnPropertyChanged(nameof(CanStartBackup));
    }

    [RelayCommand]
    private async Task StartBackupAsync()
    {
        if (!CanStartBackup || SelectedConnection is null || SelectedFormatOption is null)
            return;

        var password = await ResolvePasswordAsync(SelectedConnection);
        if (SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite && SelectedConnection.Profile.PromptForPassword && password is null)
            return;

        IsRunning = true;
        BackupSucceeded = false;
        HasError = false;
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        LogText = string.Empty;
        StatusText = "Starting backup...";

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
            : _allTables.Where(t => t.IsSelected).Select(t => t.ToTableRef()).ToList();

        var request = new DatabaseBackupRequest
        {
            SourceProfile = SelectedConnection.Profile,
            SourcePassword = password,
            DatabaseName = SelectedDatabase,
            OutputFilePath = OutputFilePath,
            Format = SelectedFormatOption.Format,
            Method = SelectedMethodOption.Method,
            Scope = SelectedScopeOption.Scope,
            SelectedTables = selectedTables,
            IncludeDropStatements = IncludeDropStatements,
            IncludeCreateDatabase = IncludeCreateDatabase,
            WrapInTransaction = WrapInTransaction,
            CliTools = _cliTools
        };

        var result = await Task.Run(() => _transferService.BackupAsync(request, progress, _runCts.Token));

        IsRunning = false;
        IsProgressIndeterminate = false;

        if (result.Succeeded)
        {
            BackupSucceeded = true;
            ProgressPercent = 100;
            var sizeStr = result.OutputBytes.HasValue ? $" ({TransferUiFormatting.FormatBytes(result.OutputBytes.Value)})" : string.Empty;
            StatusText = $"Backup completed in {result.Elapsed.TotalSeconds:F1}s{sizeStr} via {result.EngineUsed}.";
            foreach (var w in result.Warnings)
                logSb.AppendLine($"WARNING: {w}");
            LogText = logSb.ToString();
        }
        else
        {
            HasError = true;
            StatusText = result.WasCancelled ? "Backup cancelled." : $"Backup failed: {result.ErrorMessage}";
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                logSb.AppendLine($"ERROR: {result.ErrorMessage}");
                LogText = logSb.ToString();
            }
        }
    }

    [RelayCommand]
    private void CancelBackup() => _runCts?.Cancel();

    [RelayCommand]
    private void RevealOutputInExplorer()
    {
        if (!string.IsNullOrWhiteSpace(OutputFilePath))
            OpenPathInExplorer?.Invoke(OutputFilePath, true);
    }

    private void RebuildFormatOptions()
    {
        FormatOptions.Clear();
        if (SelectedConnection is null)
            return;

        if (SelectedConnection.Profile.Engine == DatabaseEngine.Sqlite)
        {
            FormatOptions.Add(new("SQLite Binary Snapshot (.sqlite)", BackupFormat.SqliteBinary));
            FormatOptions.Add(new("SQL Script Compressed (.sql.gz)", BackupFormat.SqlGzip));
            FormatOptions.Add(new("SQL Script Plain (.sql)", BackupFormat.SqlPlain));
        }
        else if (SelectedConnection.Profile.Engine == DatabaseEngine.PostgreSql)
        {
            FormatOptions.Add(new("SQL Script Compressed (.sql.gz)", BackupFormat.SqlGzip));
            FormatOptions.Add(new("SQL Script Plain (.sql)", BackupFormat.SqlPlain));
            FormatOptions.Add(new("PostgreSQL Custom Archive (.dump)", BackupFormat.PostgresCustom));
        }
        else
        {
            FormatOptions.Add(new("SQL Script Compressed (.sql.gz)", BackupFormat.SqlGzip));
            FormatOptions.Add(new("SQL Script Plain (.sql)", BackupFormat.SqlPlain));
        }

        SelectedFormatOption = FormatOptions[0];
    }

    private void RefreshEffectiveMethod()
    {
        if (SelectedConnection is null || SelectedFormatOption is null)
        {
            EffectiveMethodHint = string.Empty;
            MissingToolWarning = null;
            return;
        }

        var res = _transferService.ResolveBackupMethod(
            SelectedConnection.Profile.Engine,
            SelectedFormatOption.Format,
            SelectedMethodOption.Method,
            _cliTools);
        EffectiveMethodHint = res.Description;
        MissingToolWarning = res.MissingToolError;
    }

    private void UpdateSuggestedOutputFileName()
    {
        if (_suppressAutoPathUpdate || SelectedFormatOption is null)
            return;

        var fileName = BackupFileHelper.BuildDefaultBackupFileName(SelectedDatabase, SelectedFormatOption.Format);
        var dir = !string.IsNullOrWhiteSpace(OutputFilePath)
            ? Path.GetDirectoryName(OutputFilePath)
            : _defaultBackupDir;

        if (string.IsNullOrWhiteSpace(dir))
            dir = _defaultBackupDir;

        OutputFilePath = Path.Combine(dir, fileName);
    }

    private async Task LoadDatabasesForConnectionAsync()
    {
        if (SelectedConnection is null)
            return;

        IsLoadingMetadata = true;
        try
        {
            var password = await ResolvePasswordAsync(SelectedConnection);
            if (SelectedConnection.Profile.PromptForPassword && password is null)
                return;

            var desired = !string.IsNullOrWhiteSpace(_pendingPreselectedDb)
                ? _pendingPreselectedDb
                : (!string.IsNullOrWhiteSpace(SelectedDatabase) ? SelectedDatabase : SelectedConnection.Profile.Database);
            _pendingPreselectedDb = null;

            var dbs = await _transferService.ListDatabasesAsync(SelectedConnection.Profile, password);
            AvailableDatabases.Clear();
            foreach (var db in dbs)
                AvailableDatabases.Add(db);

            if (!string.IsNullOrWhiteSpace(desired) && AvailableDatabases.Contains(desired, StringComparer.OrdinalIgnoreCase))
                SelectedDatabase = AvailableDatabases.First(d => d.Equals(desired, StringComparison.OrdinalIgnoreCase));
            else if (AvailableDatabases.Count > 0)
                SelectedDatabase = AvailableDatabases[0];
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load databases: {ex.Message}";
        }
        finally
        {
            IsLoadingMetadata = false;
        }
    }

    private async Task LoadTablesAsync()
    {
        if (SelectedConnection is null)
            return;

        IsLoadingMetadata = true;
        try
        {
            var password = await ResolvePasswordAsync(SelectedConnection);
            if (SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite && SelectedConnection.Profile.PromptForPassword && password is null)
                return;

            var tables = await _transferService.ListTablesAsync(SelectedConnection.Profile, password, SelectedDatabase);
            _allTables.Clear();
            foreach (var t in tables)
            {
                var item = new SelectableTableViewModel(t, isSelected: true);
                item.PropertyChanged += (_, _) =>
                {
                    OnPropertyChanged(nameof(SelectedTablesSummary));
                    OnPropertyChanged(nameof(CanStartBackup));
                };
                _allTables.Add(item);
            }
            RebuildFilteredTables();
            OnPropertyChanged(nameof(SelectedTablesSummary));
            OnPropertyChanged(nameof(CanStartBackup));
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load tables: {ex.Message}";
        }
        finally
        {
            IsLoadingMetadata = false;
        }
    }

    private void RebuildFilteredTables()
    {
        FilteredTables.Clear();
        var filter = (TableFilterText ?? string.Empty).Trim();
        foreach (var t in _allTables)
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
