using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DbSharper.Core.Updates;

public sealed class GitHubUpdateService
{
    public const string RepositoryOwner = "fredericoregateiro";
    public const string RepositoryName = "db-sharper";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/fredericoregateiro/db-sharper/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/fredericoregateiro/db-sharper/releases";

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);
    private const int DownloadBufferSize = 65536;
    private const double ProgressReportIntervalMs = 80.0;
    private const string Sha256Prefix = "sha256:";

    private readonly HttpClient _httpClient;
    private readonly string _downloadRootDirectory;

    public GitHubUpdateService(HttpClient? httpClient = null, string? downloadRootDirectory = null)
    {
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        _downloadRootDirectory = string.IsNullOrWhiteSpace(downloadRootDirectory)
            ? Path.Combine(Path.GetTempPath(), "DbSharper", "Updates")
            : downloadRootDirectory;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        AppVersion currentVersion,
        UpdatePlatform? platformOverride = null,
        Architecture? archOverride = null,
        CancellationToken ct = default)
    {
        var platform = platformOverride ?? ReleaseAssetSelector.GetCurrentPlatform();
        var arch = archOverride ?? ReleaseAssetSelector.GetCurrentArchitecture();
        var platformLabel = ReleaseAssetSelector.GetPlatformLabel(platform, arch);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ApiTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd($"DbSharper/{currentVersion}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoReleasesFound,
                    currentVersion,
                    LatestRelease: null,
                    RecommendedAsset: null,
                    platformLabel,
                    "No published releases were found on GitHub.");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    LatestRelease: null,
                    RecommendedAsset: null,
                    platformLabel,
                    "GitHub API rate limit reached. Please try again later or open the releases page manually.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    LatestRelease: null,
                    RecommendedAsset: null,
                    platformLabel,
                    $"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            var dto = await JsonSerializer.DeserializeAsync(stream, UpdateJsonContext.Default.GitHubReleaseDto, timeoutCts.Token)
                .ConfigureAwait(false);

            if (dto is null || dto.Draft || string.IsNullOrWhiteSpace(dto.TagName))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoReleasesFound,
                    currentVersion,
                    LatestRelease: null,
                    RecommendedAsset: null,
                    platformLabel,
                    "No valid published release was returned by GitHub.");
            }

            if (!AppVersion.TryParse(dto.TagName, out var latestVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    LatestRelease: null,
                    RecommendedAsset: null,
                    platformLabel,
                    $"Could not parse release tag '{dto.TagName}'.");
            }

            var assets = MapAssets(dto.Assets);
            var title = string.IsNullOrWhiteSpace(dto.Name) ? dto.TagName : dto.Name.Trim();
            var htmlUrl = !string.IsNullOrWhiteSpace(dto.HtmlUrl) ? dto.HtmlUrl : ReleasesPageUrl;

            var release = new AppUpdateRelease(
                dto.TagName.Trim(),
                latestVersion,
                title,
                dto.Body ?? string.Empty,
                htmlUrl,
                dto.PublishedAt,
                dto.PreRelease,
                assets);

            if (latestVersion > currentVersion)
            {
                var recommended = ReleaseAssetSelector.SelectBestAsset(assets, platform, arch);
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpdateAvailable,
                    currentVersion,
                    release,
                    recommended,
                    platformLabel,
                    ErrorMessage: null);
            }

            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                currentVersion,
                release,
                RecommendedAsset: null,
                platformLabel,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                LatestRelease: null,
                RecommendedAsset: null,
                platformLabel,
                "Update check timed out while contacting GitHub.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                LatestRelease: null,
                RecommendedAsset: null,
                platformLabel,
                $"Could not reach GitHub: {ex.Message}");
        }
        catch (JsonException ex)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                LatestRelease: null,
                RecommendedAsset: null,
                platformLabel,
                $"Failed to parse release metadata from GitHub: {ex.Message}");
        }
    }

    public async Task<UpdateDownloadResult> DownloadAssetAsync(
        AppUpdateRelease release,
        ReleaseAssetInfo asset,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var downloadUri)
            || !string.Equals(downloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Installer download URL must use HTTPS.");
        }

        var safeFileName = Path.GetFileName(asset.Name);
        if (string.IsNullOrWhiteSpace(safeFileName))
            throw new InvalidOperationException("Installer asset has an invalid file name.");

        var safeTag = SanitizePathSegment(release.TagName);
        CleanupStaleDownloads(safeTag);

        var targetDir = Path.Combine(_downloadRootDirectory, safeTag);
        Directory.CreateDirectory(targetDir);

        var finalPath = Path.Combine(targetDir, safeFileName);
        var partPath = finalPath + ".part";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            request.Headers.UserAgent.ParseAdd($"DbSharper/{release.Version}");

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength
                ?? (asset.SizeBytes > 0 ? asset.SizeBytes : null);

            long bytesDownloaded = 0;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var sourceStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(
                partPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                DownloadBufferSize,
                useAsync: true))
            {
                var buffer = new byte[DownloadBufferSize];
                var stopwatch = Stopwatch.StartNew();
                double lastReportMs = -ProgressReportIntervalMs;
                long lastReportBytes = 0;
                double smoothedSpeed = 0;

                progress?.Report(new UpdateDownloadProgress(
                    0,
                    totalBytes,
                    totalBytes is > 0 ? 0 : null,
                    0,
                    null));

                while (true)
                {
                    var read = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);
                    bytesDownloaded += read;

                    var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;
                    if (elapsedMs - lastReportMs >= ProgressReportIntervalMs)
                    {
                        var deltaMs = Math.Max(1.0, elapsedMs - lastReportMs);
                        var instantSpeed = (bytesDownloaded - lastReportBytes) / (deltaMs / 1000.0);
                        smoothedSpeed = smoothedSpeed <= 0
                            ? instantSpeed
                            : (smoothedSpeed * 0.7) + (instantSpeed * 0.3);

                        lastReportMs = elapsedMs;
                        lastReportBytes = bytesDownloaded;

                        double? pct = totalBytes is > 0
                            ? Math.Clamp(bytesDownloaded * 100.0 / totalBytes.Value, 0, 100)
                            : null;

                        TimeSpan? eta = totalBytes is > 0 && smoothedSpeed > 1
                            ? TimeSpan.FromSeconds(Math.Max(0, (totalBytes.Value - bytesDownloaded) / smoothedSpeed))
                            : null;

                        progress?.Report(new UpdateDownloadProgress(
                            bytesDownloaded,
                            totalBytes,
                            pct,
                            smoothedSpeed,
                            eta));
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);

                var finalElapsedSec = Math.Max(0.001, stopwatch.Elapsed.TotalSeconds);
                var avgSpeed = bytesDownloaded / finalElapsedSec;
                progress?.Report(new UpdateDownloadProgress(
                    bytesDownloaded,
                    totalBytes ?? bytesDownloaded,
                    100.0,
                    avgSpeed,
                    TimeSpan.Zero));
            }

            if (totalBytes is > 0 && bytesDownloaded != totalBytes.Value)
            {
                throw new IOException(
                    $"Downloaded file size mismatch. Expected {totalBytes.Value} bytes but received {bytesDownloaded} bytes.");
            }

            var sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
            var digestVerified = false;

            if (!string.IsNullOrWhiteSpace(asset.Sha256Digest))
            {
                if (!string.Equals(sha256Hex, asset.Sha256Digest, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Downloaded installer failed SHA-256 verification.");
                }
                digestVerified = true;
            }

            File.Move(partPath, finalPath, overwrite: true);
            return new UpdateDownloadResult(finalPath, bytesDownloaded, sha256Hex, digestVerified);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    private static List<ReleaseAssetInfo> MapAssets(List<GitHubReleaseAssetDto>? dtos)
    {
        if (dtos is null || dtos.Count == 0)
            return [];

        var result = new List<ReleaseAssetInfo>(dtos.Count);
        foreach (var dto in dtos)
        {
            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.BrowserDownloadUrl))
                continue;

            string? sha256 = null;
            if (!string.IsNullOrWhiteSpace(dto.Digest)
                && dto.Digest.StartsWith(Sha256Prefix, StringComparison.OrdinalIgnoreCase))
            {
                sha256 = dto.Digest[Sha256Prefix.Length..].Trim();
            }

            result.Add(new ReleaseAssetInfo(
                dto.Name.Trim(),
                dto.Size,
                dto.BrowserDownloadUrl.Trim(),
                dto.ContentType,
                string.IsNullOrEmpty(sha256) ? null : sha256));
        }

        return result;
    }

    private void CleanupStaleDownloads(string keepTagFolder)
    {
        try
        {
            if (!Directory.Exists(_downloadRootDirectory))
                return;

            foreach (var dir in Directory.EnumerateDirectories(_downloadRootDirectory))
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, keepTagFolder, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Ignore locked or in-use files from a previous update attempt.
                }
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static string SanitizePathSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var result = new string(chars);
        return string.IsNullOrWhiteSpace(result) ? "latest" : result;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
