using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;
using DbSharper.Core.Transfer;

namespace DbSharper.ViewModels;

public partial class RestoreBackupDialogViewModel : ObservableObject
{
    private readonly AppStorageService _storage;
    private readonly DatabaseTransferService _transferService = new();
    private readonly CliToolsConfig _cliTools;
    private readonly Dictionary<string, ConnectionSecrets> _secretsCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _runCts;

    public Func<string, bool, bool, string, Task<CredentialsPromptResult?>>? PromptCredentialsAsync { get; set; }
    public Func<string, Task<string?>>? PickOpenFileAsync { get; set; }
    public Func<string, string, string, Task<bool>>? ConfirmDestructiveSqlAsync { get; set; }

    public ObservableCollection<ConnectionItemViewModel> AvailableConnections { get; } = [];
    public ObservableCollection<string> ExistingDatabases { get; } = [];

    public IReadOnlyList<TargetDatabaseModeOption> TargetModeOptions { get; } =
    [
        new("Create New Database", TargetDatabaseMode.CreateNew),
        new("Use Existing Database", TargetDatabaseMode.UseExisting),
        new("Drop & Recreate Database", TargetDatabaseMode.DropAndRecreate)
    ];

    public IReadOnlyList<TransferMethodOption> MethodOptions { get; } =
    [
        new("Auto (Prefer CLI if available)", TransferMethod.Auto),
        new("Native CLI Tool (pg_restore / psql / mysql)", TransferMethod.NativeCli),
        new("Built-in C# Engine", TransferMethod.BuiltIn)
    ];

    [ObservableProperty]
    public partial string InputFilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BackupFormat DetectedFormat { get; set; } = BackupFormat.SqlPlain;

    [ObservableProperty]
    public partial string DetectedFormatLabel { get; set; } = "No file selected";

    [ObservableProperty]
    public partial ConnectionItemViewModel? SelectedConnection { get; set; }

    [ObservableProperty]
    public partial TargetDatabaseModeOption SelectedTargetModeOption { get; set; }

    [ObservableProperty]
    public partial string TargetDatabaseName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TransferMethodOption SelectedMethodOption { get; set; }

    [ObservableProperty]
    public partial bool StopOnError { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingDatabases { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Choose a backup file and target database.";

    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EffectiveMethodHint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? BlockingError { get; set; }

    [ObservableProperty]
    public partial string? SafetyWarning { get; set; }

    [ObservableProperty]
    public partial bool RestoreSucceeded { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public string? TargetConnectionId => SelectedConnection?.Id;
    public bool HasFile => !string.IsNullOrWhiteSpace(InputFilePath) && File.Exists(InputFilePath);
    public bool IsServerEngine => SelectedConnection is not null && SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite;
    public bool HasExistingDatabases => ExistingDatabases.Count > 0;
    public bool HasBlockingError => !string.IsNullOrWhiteSpace(BlockingError);
    public bool HasSafetyWarning => !string.IsNullOrWhiteSpace(SafetyWarning);
    public bool HasLogText => !string.IsNullOrWhiteSpace(LogText);

    public bool CanStartRestore =>
        !IsRunning
        && HasFile
        && SelectedConnection is not null
        && (SelectedConnection.Profile.Engine == DatabaseEngine.Sqlite || !string.IsNullOrWhiteSpace(TargetDatabaseName))
        && string.IsNullOrWhiteSpace(BlockingError);

    public RestoreBackupDialogViewModel(
        AppStorageService storage,
        IEnumerable<ConnectionItemViewModel> connections,
        CliToolsConfig cliTools,
        ConnectionItemViewModel? preselectedConnection = null,
        string? preselectedDatabase = null)
    {
        _storage = storage;
        _cliTools = cliTools;
        SelectedTargetModeOption = TargetModeOptions[0];
        SelectedMethodOption = MethodOptions[0];

        foreach (var c in connections)
            AvailableConnections.Add(c);

        var initial = preselectedConnection ?? AvailableConnections.FirstOrDefault(c => c.IsConnected) ?? AvailableConnections.FirstOrDefault();
        if (initial is not null)
        {
            SelectedConnection = initial;
            if (!string.IsNullOrWhiteSpace(preselectedDatabase))
                TargetDatabaseName = preselectedDatabase;
        }
    }

    partial void OnInputFilePathChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && File.Exists(value))
        {
            DetectedFormat = BackupFileHelper.DetectFormat(value);
            var sizeStr = TransferUiFormatting.FormatBytes(new FileInfo(value).Length);
            DetectedFormatLabel = $"{FormatDisplayName(DetectedFormat)} • {sizeStr}";
        }
        else
        {
            DetectedFormat = BackupFormat.SqlPlain;
            DetectedFormatLabel = string.IsNullOrWhiteSpace(value) ? "No file selected" : "File not found";
        }

        OnPropertyChanged(nameof(HasFile));
        ValidateAndRefreshHints();
    }

    partial void OnSelectedConnectionChanged(ConnectionItemViewModel? value)
    {
        OnPropertyChanged(nameof(IsServerEngine));
        ExistingDatabases.Clear();
        OnPropertyChanged(nameof(HasExistingDatabases));

        if (value is not null)
        {
            if (value.Profile.Engine == DatabaseEngine.Sqlite)
            {
                TargetDatabaseName = Path.GetFileName(value.Profile.FilePath);
            }
            else
            {
                TargetDatabaseName = value.Profile.Database;
                _ = LoadExistingDatabasesAsync();
            }
        }

        ValidateAndRefreshHints();
    }

    partial void OnSelectedTargetModeOptionChanged(TargetDatabaseModeOption value) => ValidateAndRefreshHints();
    partial void OnSelectedMethodOptionChanged(TransferMethodOption value) => ValidateAndRefreshHints();
    partial void OnTargetDatabaseNameChanged(string value) => ValidateAndRefreshHints();
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStartRestore));
    partial void OnBlockingErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasBlockingError));
        OnPropertyChanged(nameof(CanStartRestore));
    }
    partial void OnSafetyWarningChanged(string? value) => OnPropertyChanged(nameof(HasSafetyWarning));
    partial void OnLogTextChanged(string value) => OnPropertyChanged(nameof(HasLogText));

    [RelayCommand]
    private async Task BrowseInputFileAsync()
    {
        if (PickOpenFileAsync is null)
            return;

        var chosen = await PickOpenFileAsync("Select Backup File to Restore");
        if (!string.IsNullOrWhiteSpace(chosen))
            InputFilePath = chosen;
    }

    [RelayCommand]
    private async Task RefreshDatabasesAsync()
    {
        if (SelectedConnection is not null && SelectedConnection.Profile.Engine != DatabaseEngine.Sqlite)
            await LoadExistingDatabasesAsync();
    }

    [RelayCommand]
    private async Task StartRestoreAsync()
    {
        if (!CanStartRestore || SelectedConnection is null)
            return;

        bool needsConfirm = SelectedConnection.Profile.Environment == EnvironmentKind.Production
            || SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate;

        if (needsConfirm && ConfirmDestructiveSqlAsync is not null)
        {
            var reason = SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate
                ? $"This will DROP and recreate database '{TargetDatabaseName}' on '{SelectedConnection.Name}' before restoring '{Path.GetFileName(InputFilePath)}'."
                : $"You are restoring a backup into a {SelectedConnection.EnvironmentLabel} connection ('{SelectedConnection.Name}').";

            var preview = SelectedConnection.Profile.Engine == DatabaseEngine.Sqlite
                ? $"-- Restore {Path.GetFileName(InputFilePath)}\n-- Target file: {SelectedConnection.Profile.FilePath}\n-- Mode: {SelectedTargetModeOption.Mode}"
                : $"-- Restore {Path.GetFileName(InputFilePath)}\n-- Target server: {SelectedConnection.Profile.Host}:{SelectedConnection.Profile.Port}\n-- Target database: {TargetDatabaseName}\n-- Mode: {SelectedTargetModeOption.Mode}";

            var confirmed = await ConfirmDestructiveSqlAsync(SelectedConnection.EnvironmentLabel, reason, preview);
            if (!confirmed)
                return;
        }

        var secrets = await ResolveSecretsAsync(SelectedConnection);
        if (secrets is null)
            return;

        IsRunning = true;
        RestoreSucceeded = false;
        HasError = false;
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        LogText = string.Empty;
        StatusText = "Starting restore...";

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

        var request = new DatabaseRestoreRequest
        {
            TargetProfile = SelectedConnection.Profile,
            TargetPassword = secrets.DatabasePassword,
            TargetSecrets = secrets,
            TargetDatabaseName = TargetDatabaseName,
            InputFilePath = InputFilePath,
            FormatOverride = DetectedFormat,
            Method = SelectedMethodOption.Method,
            TargetMode = SelectedTargetModeOption.Mode,
            StopOnError = StopOnError,
            CliTools = _cliTools
        };

        var result = await Task.Run(() => _transferService.RestoreAsync(request, progress, _runCts.Token));

        IsRunning = false;
        IsProgressIndeterminate = false;

        if (result.Succeeded)
        {
            RestoreSucceeded = true;
            ProgressPercent = 100;
            StatusText = $"Restore completed in {result.Elapsed.TotalSeconds:F1}s via {result.EngineUsed}.";
            foreach (var w in result.Warnings)
                logSb.AppendLine($"WARNING: {w}");
            LogText = logSb.ToString();
        }
        else
        {
            HasError = true;
            StatusText = result.WasCancelled ? "Restore cancelled." : $"Restore failed: {result.ErrorMessage}";
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                logSb.AppendLine($"ERROR: {result.ErrorMessage}");
                LogText = logSb.ToString();
            }
        }
    }

    [RelayCommand]
    private void CancelRestore() => _runCts?.Cancel();

    private void ValidateAndRefreshHints()
    {
        if (SelectedConnection is null)
        {
            EffectiveMethodHint = string.Empty;
            BlockingError = "Select a target connection.";
            SafetyWarning = null;
            OnPropertyChanged(nameof(CanStartRestore));
            return;
        }

        if (SelectedConnection.Profile.AccessMode == AccessMode.ReadOnly)
        {
            BlockingError = $"Target connection '{SelectedConnection.Name}' is in Read-Only mode. Change access mode before restoring.";
            EffectiveMethodHint = string.Empty;
            SafetyWarning = null;
            OnPropertyChanged(nameof(CanStartRestore));
            return;
        }

        if (HasFile)
        {
            var res = _transferService.ResolveRestoreMethod(
                SelectedConnection.Profile.Engine,
                DetectedFormat,
                SelectedMethodOption.Method,
                _cliTools);
            EffectiveMethodHint = res.Description;
            BlockingError = res.MissingToolError;
        }
        else
        {
            EffectiveMethodHint = string.Empty;
            BlockingError = null;
        }

        if (SelectedConnection.Profile.Environment == EnvironmentKind.Production)
            SafetyWarning = "Target is a PRODUCTION connection. Double-check the target database and mode before restoring.";
        else if (SelectedTargetModeOption.Mode == TargetDatabaseMode.DropAndRecreate)
            SafetyWarning = "Drop & Recreate will permanently delete the existing target database before restoring.";
        else
            SafetyWarning = null;

        OnPropertyChanged(nameof(CanStartRestore));
    }

    private async Task LoadExistingDatabasesAsync()
    {
        if (SelectedConnection is null)
            return;

        IsLoadingDatabases = true;
        try
        {
            var secrets = await ResolveSecretsAsync(SelectedConnection);
            if (secrets is null)
                return;

            var dbs = await _transferService.ListDatabasesAsync(SelectedConnection.Profile, secrets);
            ExistingDatabases.Clear();
            foreach (var db in dbs)
                ExistingDatabases.Add(db);
            OnPropertyChanged(nameof(HasExistingDatabases));
        }
        catch (Exception ex)
        {
            StatusText = $"Could not list target databases: {ex.Message}";
        }
        finally
        {
            IsLoadingDatabases = false;
        }
    }

    private async Task<ConnectionSecrets?> ResolveSecretsAsync(ConnectionItemViewModel conn)
    {
        if (conn.Profile.Engine == DatabaseEngine.Sqlite)
            return ConnectionSecrets.Empty;

        if (!conn.Profile.RequiresPasswordPromptOnConnect)
            return _storage.DecryptSecrets(conn.Profile, _cliTools.SshPath);

        if (_secretsCache.TryGetValue(conn.Id, out var cached))
            return cached;

        var resolved = await ConnectionSecretsResolver.ResolveAsync(
            _storage,
            conn.Profile,
            conn.Name,
            _cliTools.SshPath,
            PromptCredentialsAsync);

        if (resolved is not null)
            _secretsCache[conn.Id] = resolved;

        return resolved;
    }

    private static string FormatDisplayName(BackupFormat format) => format switch
    {
        BackupFormat.SqlPlain => "Plain SQL Script (.sql)",
        BackupFormat.SqlGzip => "GZip Compressed SQL (.sql.gz)",
        BackupFormat.PostgresCustom => "PostgreSQL Custom Archive (.dump)",
        BackupFormat.SqliteBinary => "SQLite Binary Database (.sqlite)",
        _ => format.ToString()
    };
}
