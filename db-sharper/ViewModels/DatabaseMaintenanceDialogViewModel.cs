using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Maintenance;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public partial class DatabaseMaintenanceDialogViewModel : ObservableObject
{
    private readonly DatabaseMaintenanceRequest _request;
    private readonly DatabaseMaintenanceService _service = new();
    private readonly Func<string, Task>? _copyTextToClipboardAsync;
    private CancellationTokenSource? _cts;

    public DatabaseMaintenanceDialogViewModel(
        DatabaseMaintenanceRequest request,
        Func<string, Task>? copyTextToClipboardAsync = null)
    {
        _request = request;
        _copyTextToClipboardAsync = copyTextToClipboardAsync;
        ExecutedSql = DatabaseMaintenanceCatalog.BuildPreviewSql(request);
        TargetDisplay = BuildTargetDisplay(request);
        StatusText = $"Ready to run {request.Operation.DisplayName}...";
    }

    public string OperationTitle => _request.Operation.DisplayName;
    public string OperationDescription => _request.Operation.Description;
    public string TargetDisplay { get; }
    public DatabaseMaintenanceResult? LastResult { get; private set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; } = true;

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial string ExecutedSql { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string OutcomeBadgeText { get; set; } = "PENDING";

    [ObservableProperty]
    public partial string ElapsedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SizeSummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial MaintenanceOutcome? Outcome { get; set; }

    public bool HasElapsed => !string.IsNullOrWhiteSpace(ElapsedText);
    public bool HasSizeSummary => !string.IsNullOrWhiteSpace(SizeSummaryText);
    public bool HasDetails => !string.IsNullOrWhiteSpace(DetailsText);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool IsHealthy => Outcome == MaintenanceOutcome.Healthy;
    public bool IsWarning => Outcome == MaintenanceOutcome.Warning;
    public bool IsIssuesOrFailed => Outcome is MaintenanceOutcome.IssuesFound or MaintenanceOutcome.Failed;
    public bool IsCancelled => Outcome == MaintenanceOutcome.Cancelled;
    public bool CanCopyDetails => !IsRunning && HasDetails;
    public bool CanRunAgain => !IsRunning;

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCopyDetails));
        OnPropertyChanged(nameof(CanRunAgain));
    }

    partial void OnElapsedTextChanged(string value) => OnPropertyChanged(nameof(HasElapsed));
    partial void OnSizeSummaryTextChanged(string value) => OnPropertyChanged(nameof(HasSizeSummary));
    partial void OnDetailsTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(CanCopyDetails));
    }
    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnOutcomeChanged(MaintenanceOutcome? value)
    {
        OnPropertyChanged(nameof(IsHealthy));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(IsIssuesOrFailed));
        OnPropertyChanged(nameof(IsCancelled));
    }

    public async Task StartAsync()
    {
        if (IsRunning)
            return;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsRunning = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        Outcome = null;
        OutcomeBadgeText = "RUNNING";
        StatusText = $"Running {_request.Operation.DisplayName}...";
        ElapsedText = string.Empty;
        SizeSummaryText = string.Empty;
        DetailsText = string.Empty;
        ErrorMessage = null;

        var progress = new Progress<MaintenanceProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsRunning)
                    return;

                IsProgressIndeterminate = p.IsIndeterminate;
                ProgressPercent = p.Percent;
                StatusText = string.IsNullOrWhiteSpace(p.Detail) ? p.Stage : $"{p.Stage}: {p.Detail}";
            });
        });

        try
        {
            var result = await _service.ExecuteAsync(_request, progress, ct);
            LastResult = result;
            Outcome = result.Outcome;
            ExecutedSql = string.IsNullOrWhiteSpace(result.ExecutedSql) ? ExecutedSql : result.ExecutedSql;
            ElapsedText = $"Elapsed: {result.Elapsed.TotalMilliseconds:0.#} ms";
            StatusText = result.Summary;
            ErrorMessage = result.ErrorMessage;
            OutcomeBadgeText = result.Outcome switch
            {
                MaintenanceOutcome.Healthy => "HEALTHY",
                MaintenanceOutcome.Warning => "WARNING",
                MaintenanceOutcome.IssuesFound => "ISSUES FOUND",
                MaintenanceOutcome.Failed => "FAILED",
                MaintenanceOutcome.Cancelled => "CANCELLED",
                _ => "DONE"
            };

            if (result.SizeBeforeBytes.HasValue && result.SizeAfterBytes.HasValue)
                SizeSummaryText = $"File size: {DatabaseMaintenanceCatalog.FormatSizeDelta(result.SizeBeforeBytes.Value, result.SizeAfterBytes.Value)}";

            DetailsText = BuildDetailsText(result);
        }
        finally
        {
            IsRunning = false;
            IsProgressIndeterminate = false;
            ProgressPercent = Outcome == MaintenanceOutcome.Healthy ? 100 : ProgressPercent;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsRunning)
            return;

        _cts?.Cancel();
        StatusText = "Cancelling...";
    }

    [RelayCommand]
    private async Task CopyDetailsAsync()
    {
        if (!CanCopyDetails || _copyTextToClipboardAsync is null)
            return;

        var sb = new StringBuilder();
        sb.AppendLine($"{OperationTitle} — {TargetDisplay}");
        sb.AppendLine($"Status: {StatusText}");
        if (HasElapsed)
            sb.AppendLine(ElapsedText);
        if (HasSizeSummary)
            sb.AppendLine(SizeSummaryText);
        if (!string.IsNullOrWhiteSpace(ExecutedSql))
        {
            sb.AppendLine("SQL:");
            sb.AppendLine(ExecutedSql);
        }
        sb.AppendLine();
        sb.AppendLine(DetailsText);

        await _copyTextToClipboardAsync(sb.ToString().TrimEnd());
        StatusText = $"{LastResult?.Summary ?? OperationTitle} (copied to clipboard)";
    }

    [RelayCommand]
    private Task RunAgainAsync() => StartAsync();

    public void RequestCancelIfRunning()
    {
        if (IsRunning)
            _cts?.Cancel();
    }

    private static string BuildDetailsText(DatabaseMaintenanceResult result)
    {
        var sb = new StringBuilder();

        if (result.LogLines.Count > 0)
        {
            foreach (var line in result.LogLines)
                sb.AppendLine(line);
        }

        if (result.Columns.Count > 0)
        {
            if (sb.Length > 0)
                sb.AppendLine();

            if (result.Rows.Count > 0)
            {
                sb.AppendLine(DatabaseMaintenanceCatalog.FormatResultTable(result.Columns, result.Rows));
            }
            else
            {
                sb.AppendLine("(0 rows returned)");
            }
        }

        if (sb.Length == 0 && !string.IsNullOrWhiteSpace(result.Summary))
            sb.AppendLine(result.Summary);

        return sb.ToString().TrimEnd();
    }

    private static string BuildTargetDisplay(DatabaseMaintenanceRequest request)
    {
        var engineLabel = (request.EffectiveEngine != default ? request.EffectiveEngine : request.Profile.Engine) switch
        {
            DatabaseEngine.Sqlite => "SQLite",
            DatabaseEngine.PostgreSql => "PostgreSQL",
            DatabaseEngine.MySql => "MySQL",
            DatabaseEngine.MariaDb => "MariaDB",
            _ => "DB"
        };

        var db = !string.IsNullOrWhiteSpace(request.DatabaseName)
            ? request.DatabaseName
            : (request.Profile.Engine == DatabaseEngine.Sqlite
                ? Path.GetFileName(request.Profile.FilePath)
                : request.Profile.Database);

        var parts = new List<string> { $"{request.Profile.Name} ({engineLabel})" };
        if (!string.IsNullOrWhiteSpace(db))
            parts.Add(db);

        if (request.Operation.Scope == MaintenanceTargetScope.Table && !string.IsNullOrWhiteSpace(request.TableName))
        {
            if (!string.IsNullOrWhiteSpace(request.SchemaName)
                && !string.Equals(request.SchemaName, db, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add($"{request.SchemaName}.{request.TableName}");
            }
            else
            {
                parts.Add(request.TableName);
            }
        }

        return string.Join("  /  ", parts);
    }
}
