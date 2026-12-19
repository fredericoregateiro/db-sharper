using System.Text.Json.Serialization;

namespace DbSharper.Core.Updates;

public enum UpdatePlatform
{
    Windows,
    MacOS,
    Linux,
    Unknown
}

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoReleasesFound,
    Error
}

public sealed record ReleaseAssetInfo(
    string Name,
    long SizeBytes,
    string DownloadUrl,
    string? ContentType,
    string? Sha256Digest);

public sealed record AppUpdateRelease(
    string TagName,
    AppVersion Version,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    bool IsPreRelease,
    IReadOnlyList<ReleaseAssetInfo> Assets);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    AppVersion CurrentVersion,
    AppUpdateRelease? LatestRelease,
    ReleaseAssetInfo? RecommendedAsset,
    string PlatformLabel,
    string? ErrorMessage)
{
    public bool IsUpdateAvailable =>
        Status == UpdateCheckStatus.UpdateAvailable && LatestRelease is not null;
}

public readonly record struct UpdateDownloadProgress(
    long BytesDownloaded,
    long? TotalBytes,
    double? Percentage,
    double BytesPerSecond,
    TimeSpan? EstimatedRemaining);

public sealed record UpdateDownloadResult(
    string FilePath,
    long BytesDownloaded,
    string Sha256Hex,
    bool DigestVerified);

internal sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("prerelease")]
    public bool PreRelease { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAssetDto>? Assets { get; set; }
}

internal sealed class GitHubReleaseAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    [JsonPropertyName("content_type")]
    public string? ContentType { get; set; }

    [JsonPropertyName("digest")]
    public string? Digest { get; set; }
}
