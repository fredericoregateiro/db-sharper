using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Updates;

namespace DbSharper.ViewModels;

public partial class UpdateDialogViewModel : ObservableObject, IDisposable
{
    private readonly UpdateCheckResult _checkResult;
    private readonly AppUpdateRelease _release;
    private readonly ReleaseAssetInfo? _asset;
    private readonly GitHubUpdateService _updateService;
    private readonly Action<string>? _onSkipVersion;
    private readonly Action<string>? _onRevealInFolder;
    private readonly Action? _onShutdownForUpdate;
    private CancellationTokenSource? _downloadCts;
    private bool _disposed;

    public string CurrentVersionText { get; }
    public string NewVersionText { get; }
    public string ReleaseTitle { get; }
    public string PublishedDateText { get; }
    public bool HasPublishedDate => !string.IsNullOrWhiteSpace(PublishedDateText);
    public string ReleaseNotes { get; }
    public string ReleaseUrl { get; }

    public string PlatformLabel { get; }
    public bool HasCompatibleAsset => _asset is not null;
    public string InstallerFileName { get; }
    public string InstallerSizeText { get; }
    public string InstallerWarningText { get; }

    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    [ObservableProperty]
    public partial bool IsLaunchingInstaller { get; set; }

    [ObservableProperty]
    public partial bool HasStartedDownload { get; set; }

    [ObservableProperty]
    public partial bool IsDownloadIndeterminate { get; set; }

    [ObservableProperty]
    public partial double DownloadProgressPercent { get; set; }

    [ObservableProperty]
    public partial string DownloadStatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DownloadSizeProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DownloadSpeedEtaText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DownloadedFilePath { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool CanDownloadAndInstall => HasCompatibleAsset && !IsDownloading && !IsLaunchingInstaller;
    public bool CanCancelDownload => IsDownloading;
    public bool CanSkipOrDefer => !IsDownloading && !IsLaunchingInstaller;
    public bool CanRevealDownloadedFile => !string.IsNullOrWhiteSpace(DownloadedFilePath) && File.Exists(DownloadedFilePath);
    public string PrimaryActionText => HasError ? "Retry Download" : "Download & Install";

    public event Action? RequestClose;

    public UpdateDialogViewModel(
        UpdateCheckResult checkResult,
        GitHubUpdateService updateService,
        Action<string>? onSkipVersion = null,
        Action<string>? onRevealInFolder = null,
        Action? onShutdownForUpdate = null)
    {
        _checkResult = checkResult;
        _release = checkResult.LatestRelease
            ?? throw new ArgumentException("UpdateCheckResult must contain a LatestRelease.", nameof(checkResult));
        _asset = checkResult.RecommendedAsset;
        _updateService = updateService;
        _onSkipVersion = onSkipVersion;
        _onRevealInFolder = onRevealInFolder;
        _onShutdownForUpdate = onShutdownForUpdate;

        CurrentVersionText = checkResult.CurrentVersion.ToDisplayString();
        NewVersionText = _release.Version.ToDisplayString();
        ReleaseTitle = string.IsNullOrWhiteSpace(_release.Title) ? _release.TagName : _release.Title;
        PublishedDateText = _release.PublishedAt.HasValue
            ? $"Published {_release.PublishedAt.Value.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}"
            : string.Empty;
        ReleaseNotes = string.IsNullOrWhiteSpace(_release.ReleaseNotes)
            ? "No release notes were provided for this version."
            : _release.ReleaseNotes.Trim();
        ReleaseUrl = string.IsNullOrWhiteSpace(_release.HtmlUrl)
            ? GitHubUpdateService.ReleasesPageUrl
            : _release.HtmlUrl;

        PlatformLabel = checkResult.PlatformLabel;
        InstallerFileName = _asset?.Name ?? "No compatible installer found";
        InstallerSizeText = _asset is not null && _asset.SizeBytes > 0
            ? ReleaseAssetSelector.FormatFileSize(_asset.SizeBytes)
            : "—";
        InstallerWarningText = _asset is null
            ? $"No installer package matching {PlatformLabel} was found in release {_release.TagName}. You can open the release page on GitHub to download a build manually."
            : string.Empty;
    }

    partial void OnIsDownloadingChanged(bool value) => NotifyActionStates();
    partial void OnIsLaunchingInstallerChanged(bool value) => NotifyActionStates();
    partial void OnErrorMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(PrimaryActionText));
    }
    partial void OnDownloadedFilePathChanged(string? value) => OnPropertyChanged(nameof(CanRevealDownloadedFile));

    private void NotifyActionStates()
    {
        OnPropertyChanged(nameof(CanDownloadAndInstall));
        OnPropertyChanged(nameof(CanCancelDownload));
        OnPropertyChanged(nameof(CanSkipOrDefer));
    }

    [RelayCommand]
    private async Task DownloadAndInstallAsync()
    {
        if (!CanDownloadAndInstall || _asset is null)
            return;

        ErrorMessage = string.Empty;
        DownloadedFilePath = null;
        HasStartedDownload = true;
        IsDownloading = true;
        IsDownloadIndeterminate = true;
        DownloadProgressPercent = 0;
        DownloadStatusText = $"Downloading {_asset.Name}...";
        DownloadSizeProgressText = $"0 B / {InstallerSizeText}";
        DownloadSpeedEtaText = "Connecting...";

        _downloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        var progress = new Progress<UpdateDownloadProgress>(update =>
        {
            if (_disposed || cts.IsCancellationRequested)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_downloadCts, cts))
                    return;

                ApplyDownloadProgress(update);
            });
        });

        try
        {
            var result = await _updateService.DownloadAssetAsync(_release, _asset, progress, cts.Token);
            if (_disposed)
                return;

            DownloadedFilePath = result.FilePath;
            DownloadProgressPercent = 100;
            IsDownloadIndeterminate = false;
            IsDownloading = false;
            IsLaunchingInstaller = true;
            DownloadStatusText = "Launching installer and closing DbSharper...";
            DownloadSizeProgressText = $"{ReleaseAssetSelector.FormatFileSize(result.BytesDownloaded)} / {ReleaseAssetSelector.FormatFileSize(result.BytesDownloaded)} (100%)";
            DownloadSpeedEtaText = result.DigestVerified ? "SHA-256 verified" : "Download complete";

            // Let the UI paint 100% / launching state briefly before handing off.
            await Task.Delay(150);
            if (_disposed)
                return;

            UpdateInstallerLauncher.LaunchInstaller(result.FilePath);
            _onShutdownForUpdate?.Invoke();
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                IsDownloading = false;
                IsLaunchingInstaller = false;
                IsDownloadIndeterminate = false;
                DownloadStatusText = "Download cancelled.";
                DownloadSpeedEtaText = string.Empty;
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                IsDownloading = false;
                IsLaunchingInstaller = false;
                IsDownloadIndeterminate = false;
                DownloadStatusText = "Update failed.";
                DownloadSpeedEtaText = string.Empty;
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
            {
                _downloadCts.Dispose();
                _downloadCts = null;
            }
        }
    }

    private void ApplyDownloadProgress(UpdateDownloadProgress update)
    {
        if (update.Percentage.HasValue)
        {
            IsDownloadIndeterminate = false;
            DownloadProgressPercent = update.Percentage.Value;

            var totalText = update.TotalBytes.HasValue
                ? ReleaseAssetSelector.FormatFileSize(update.TotalBytes.Value)
                : InstallerSizeText;
            DownloadSizeProgressText = string.Format(
                CultureInfo.InvariantCulture,
                "{0} / {1} ({2:0.0}%)",
                ReleaseAssetSelector.FormatFileSize(update.BytesDownloaded),
                totalText,
                update.Percentage.Value);
        }
        else
        {
            IsDownloadIndeterminate = true;
            DownloadSizeProgressText = ReleaseAssetSelector.FormatFileSize(update.BytesDownloaded);
        }

        if (update.BytesPerSecond > 1)
        {
            var speedText = $"{ReleaseAssetSelector.FormatFileSize((long)update.BytesPerSecond)}/s";
            if (update.EstimatedRemaining is { } eta && eta.TotalSeconds >= 1)
            {
                DownloadSpeedEtaText = $"{speedText} · ~{FormatEta(eta)} remaining";
            }
            else
            {
                DownloadSpeedEtaText = speedText;
            }
        }
    }

    private static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalHours >= 1)
            return $"{(int)eta.TotalHours}h {eta.Minutes}m";
        if (eta.TotalMinutes >= 1)
            return $"{(int)eta.TotalMinutes}m {eta.Seconds}s";
        return $"{Math.Max(1, (int)Math.Ceiling(eta.TotalSeconds))}s";
    }

    [RelayCommand]
    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    private void SkipVersion()
    {
        if (!CanSkipOrDefer)
            return;

        _onSkipVersion?.Invoke(_release.TagName);
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        UpdateInstallerLauncher.OpenUrlInBrowser(ReleaseUrl);
    }

    [RelayCommand]
    private void ShowDownloadedInstaller()
    {
        if (CanRevealDownloadedFile && !string.IsNullOrWhiteSpace(DownloadedFilePath))
            _onRevealInFolder?.Invoke(DownloadedFilePath);
    }

    [RelayCommand]
    private void Close()
    {
        _downloadCts?.Cancel();
        RequestClose?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _downloadCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race on dispose.
        }
        _downloadCts?.Dispose();
        _downloadCts = null;
    }
}
