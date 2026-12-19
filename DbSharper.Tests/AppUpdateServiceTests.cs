using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;
using DbSharper.Core.Updates;
using Xunit;

namespace DbSharper.Tests;

public sealed class AppUpdateServiceTests
{
    [Theory]
    [InlineData("v1.0.2", 1, 0, 2, 0, null)]
    [InlineData("V2.3.4", 2, 3, 4, 0, null)]
    [InlineData("1.0.4", 1, 0, 4, 0, null)]
    [InlineData("1.0.4.0", 1, 0, 4, 0, null)]
    [InlineData("1.0.4+b4abdd82bca85b6eaa0865549e87a07a168bda6d", 1, 0, 4, 0, null)]
    [InlineData("v1.1.0-beta.1", 1, 1, 0, 0, "beta.1")]
    [InlineData("1.2-rc.2+sha123", 1, 2, 0, 0, "rc.2")]
    public void AppVersion_TryParse_ValidInputs(
        string input,
        int major,
        int minor,
        int patch,
        int revision,
        string? preRelease)
    {
        Assert.True(AppVersion.TryParse(input, out var version));
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(revision, version.Revision);
        Assert.Equal(preRelease, version.PreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("v1.0.x")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-beta..1")]
    public void AppVersion_TryParse_InvalidInputs(string? input)
    {
        Assert.False(AppVersion.TryParse(input, out _));
    }

    [Fact]
    public void AppVersion_Comparison_FollowsSemVerPrecedence()
    {
        Assert.True(AppVersion.Parse("1.0.2") < AppVersion.Parse("1.0.4"));
        Assert.True(AppVersion.Parse("1.10.0") > AppVersion.Parse("1.2.0"));
        Assert.Equal(0, AppVersion.Parse("1.0.4").CompareTo(AppVersion.Parse("1.0.4.0")));
        Assert.True(AppVersion.Parse("1.0.5-alpha.1") < AppVersion.Parse("1.0.5-beta.1"));
        Assert.True(AppVersion.Parse("1.0.5-beta.1") < AppVersion.Parse("1.0.5-beta.2"));
        Assert.True(AppVersion.Parse("1.0.5-beta.2") < AppVersion.Parse("1.0.5-beta.10"));
        Assert.True(AppVersion.Parse("1.0.5-beta.10") < AppVersion.Parse("1.0.5"));
    }

    [Fact]
    public void ReleaseAssetSelector_WindowsX64_PrefersExeAndIgnoresSidecars()
    {
        var assets = new[]
        {
            Asset("DbSharper.x64.1.0.5.exe.sha256", 90),
            Asset("DbSharper.arm64.1.0.5.exe", 23_000_000),
            Asset("DbSharper.x64.1.0.5.exe", 24_000_000),
            Asset("DbSharper.arm64.1.0.5.dmg", 25_000_000),
            Asset("DbSharper.x64.1.0.5.AppImage", 26_000_000)
        };

        var selected = ReleaseAssetSelector.SelectBestAsset(assets, UpdatePlatform.Windows, Architecture.X64);
        Assert.NotNull(selected);
        Assert.Equal("DbSharper.x64.1.0.5.exe", selected!.Name);
    }

    [Fact]
    public void ReleaseAssetSelector_WindowsArm64_PrefersArm64ThenFallsBackToX64()
    {
        var withArm = new[]
        {
            Asset("DbSharper.x64.1.0.5.exe", 24_000_000),
            Asset("DbSharper.arm64.1.0.5.exe", 23_000_000)
        };
        Assert.Equal(
            "DbSharper.arm64.1.0.5.exe",
            ReleaseAssetSelector.SelectBestAsset(withArm, UpdatePlatform.Windows, Architecture.Arm64)?.Name);

        var x64Only = new[]
        {
            Asset("DbSharper.x64.1.0.5.exe", 24_000_000)
        };
        Assert.Equal(
            "DbSharper.x64.1.0.5.exe",
            ReleaseAssetSelector.SelectBestAsset(x64Only, UpdatePlatform.Windows, Architecture.Arm64)?.Name);
    }

    [Fact]
    public void ReleaseAssetSelector_MacOS_SelectsMatchingArchitectureOrUniversal()
    {
        var assets = new[]
        {
            Asset("DbSharper.x64.1.0.5.exe", 24_000_000),
            Asset("DbSharper.arm64.1.0.5.dmg", 25_000_000),
            Asset("DbSharper.universal.1.0.5.dmg", 42_000_000),
            Asset("DbSharper.x64.1.0.5.pkg", 28_000_000)
        };

        Assert.Equal(
            "DbSharper.arm64.1.0.5.dmg",
            ReleaseAssetSelector.SelectBestAsset(assets, UpdatePlatform.MacOS, Architecture.Arm64)?.Name);

        Assert.Equal(
            "DbSharper.universal.1.0.5.dmg",
            ReleaseAssetSelector.SelectBestAsset(assets, UpdatePlatform.MacOS, Architecture.X64)?.Name);
    }

    [Fact]
    public void ReleaseAssetSelector_Linux_PrefersAppImageThenDistroPackage()
    {
        var withAppImage = new[]
        {
            Asset("DbSharper.amd64.1.0.5.deb", 22_000_000),
            Asset("DbSharper.x86_64.1.0.5.rpm", 22_000_000),
            Asset("DbSharper.x64.1.0.5.AppImage", 30_000_000)
        };
        Assert.Equal(
            "DbSharper.x64.1.0.5.AppImage",
            ReleaseAssetSelector.SelectBestAsset(withAppImage, UpdatePlatform.Linux, Architecture.X64, isDebianFamily: true, isRpmFamily: false)?.Name);

        var packagesOnly = new[]
        {
            Asset("DbSharper.amd64.1.0.5.deb", 22_000_000),
            Asset("DbSharper.x86_64.1.0.5.rpm", 22_000_000)
        };
        Assert.Equal(
            "DbSharper.amd64.1.0.5.deb",
            ReleaseAssetSelector.SelectBestAsset(packagesOnly, UpdatePlatform.Linux, Architecture.X64, isDebianFamily: true, isRpmFamily: false)?.Name);
        Assert.Equal(
            "DbSharper.x86_64.1.0.5.rpm",
            ReleaseAssetSelector.SelectBestAsset(packagesOnly, UpdatePlatform.Linux, Architecture.X64, isDebianFamily: false, isRpmFamily: true)?.Name);
    }

    [Fact]
    public void ReleaseAssetSelector_ReturnsNull_WhenNoPlatformMatch()
    {
        var assets = new[]
        {
            Asset("DbSharper.arm64.1.0.5.dmg", 25_000_000),
            Asset("checksums.txt", 128)
        };

        Assert.Null(ReleaseAssetSelector.SelectBestAsset(assets, UpdatePlatform.Windows, Architecture.X64));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ReturnsUpdateAvailable_AndSendsRequiredHeaders()
    {
        HttpRequestMessage? capturedRequest = null;
        const string json = """
        {
          "tag_name": "v1.0.5",
          "name": "DbSharper 1.0.5",
          "body": "- Added auto-updater",
          "html_url": "https://github.com/fredericoregateiro/db-sharper/releases/tag/v1.0.5",
          "published_at": "2026-12-19T12:00:00Z",
          "prerelease": false,
          "draft": false,
          "assets": [
            {
              "name": "DbSharper.x64.1.0.5.exe",
              "size": 23758144,
              "browser_download_url": "https://github.com/fredericoregateiro/db-sharper/releases/download/v1.0.5/DbSharper.x64.1.0.5.exe",
              "content_type": "application/octet-stream",
              "digest": "sha256:abcdef0123456789"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedRequest = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var client = new HttpClient(handler);
        var service = new GitHubUpdateService(client);

        var result = await service.CheckForUpdatesAsync(
            new AppVersion(1, 0, 4),
            UpdatePlatform.Windows,
            Architecture.X64);

        Assert.NotNull(capturedRequest);
        Assert.NotEmpty(capturedRequest!.Headers.UserAgent);
        Assert.Contains(capturedRequest.Headers.Accept, a => a.MediaType == "application/vnd.github+json");
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("v1.0.5", result.LatestRelease?.TagName);
        Assert.Equal("DbSharper 1.0.5", result.LatestRelease?.Title);
        Assert.Equal("- Added auto-updater", result.LatestRelease?.ReleaseNotes);
        Assert.Equal("DbSharper.x64.1.0.5.exe", result.RecommendedAsset?.Name);
        Assert.Equal("abcdef0123456789", result.RecommendedAsset?.Sha256Digest);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ReturnsUpToDate_WhenCurrentIsNewerOrEqual()
    {
        const string json = """
        {
          "tag_name": "v1.0.2",
          "name": "First release",
          "body": "",
          "html_url": "https://github.com/fredericoregateiro/db-sharper/releases/tag/v1.0.2",
          "prerelease": false,
          "draft": false,
          "assets": []
        }
        """;

        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        using var client = new HttpClient(handler);
        var service = new GitHubUpdateService(client);

        var result = await service.CheckForUpdatesAsync(new AppVersion(1, 0, 4));
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.False(result.IsUpdateAvailable);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesNotFoundAndRateLimit()
    {
        using var notFoundHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var notFoundClient = new HttpClient(notFoundHandler);
        var notFoundResult = await new GitHubUpdateService(notFoundClient).CheckForUpdatesAsync(new AppVersion(1, 0, 4));
        Assert.Equal(UpdateCheckStatus.NoReleasesFound, notFoundResult.Status);

        using var rateHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
        using var rateClient = new HttpClient(rateHandler);
        var rateResult = await new GitHubUpdateService(rateClient).CheckForUpdatesAsync(new AppVersion(1, 0, 4));
        Assert.Equal(UpdateCheckStatus.Error, rateResult.Status);
        Assert.Contains("rate limit", rateResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAssetAsync_ReportsProgress_VerifiesSha256_AndMovesAtomically()
    {
        var tempDir = CreateTempDir();
        try
        {
            var payload = new byte[200_000];
            RandomNumberGenerator.Fill(payload);
            var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));

            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                var content = new ChunkedContent(payload, chunkSize: 32_768);
                content.Headers.ContentLength = payload.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            });

            using var client = new HttpClient(handler);
            var service = new GitHubUpdateService(client, tempDir);
            var release = new AppUpdateRelease(
                "v1.0.5",
                new AppVersion(1, 0, 5),
                "Release 1.0.5",
                "Notes",
                GitHubUpdateService.ReleasesPageUrl,
                DateTimeOffset.UtcNow,
                false,
                []);
            var asset = new ReleaseAssetInfo(
                "DbSharper.x64.1.0.5.exe",
                payload.Length,
                "https://github.com/fredericoregateiro/db-sharper/releases/download/v1.0.5/DbSharper.x64.1.0.5.exe",
                "application/octet-stream",
                expectedHash);

            var reports = new List<UpdateDownloadProgress>();
            var progress = new SynchronousProgress<UpdateDownloadProgress>(reports.Add);

            var result = await service.DownloadAssetAsync(release, asset, progress);

            Assert.True(result.DigestVerified);
            Assert.Equal(expectedHash, result.Sha256Hex);
            Assert.Equal(payload.Length, result.BytesDownloaded);
            Assert.True(File.Exists(result.FilePath));
            Assert.False(File.Exists(result.FilePath + ".part"));
            Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath));
            Assert.NotEmpty(reports);
            Assert.Equal(100.0, reports[^1].Percentage);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task DownloadAssetAsync_InvalidSha256_ThrowsAndDeletesPartFile()
    {
        var tempDir = CreateTempDir();
        try
        {
            var payload = Encoding.UTF8.GetBytes("corrupted-installer-payload");

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                }));

            using var client = new HttpClient(handler);
            var service = new GitHubUpdateService(client, tempDir);
            var release = new AppUpdateRelease("v1.0.5", new AppVersion(1, 0, 5), "1.0.5", "", GitHubUpdateService.ReleasesPageUrl, null, false, []);
            var asset = new ReleaseAssetInfo(
                "DbSharper.x64.1.0.5.exe",
                payload.Length,
                "https://github.com/fredericoregateiro/db-sharper/releases/download/v1.0.5/DbSharper.x64.1.0.5.exe",
                null,
                "0000000000000000000000000000000000000000000000000000000000000000");

            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAssetAsync(release, asset));

            var expectedPath = Path.Combine(tempDir, "v1.0.5", "DbSharper.x64.1.0.5.exe");
            Assert.False(File.Exists(expectedPath));
            Assert.False(File.Exists(expectedPath + ".part"));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task DownloadAssetAsync_Cancelled_ThrowsAndDeletesPartFile()
    {
        var tempDir = CreateTempDir();
        try
        {
            using var cts = new CancellationTokenSource();
            var payload = new byte[256_000];
            RandomNumberGenerator.Fill(payload);

            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                var content = new ChunkedContent(payload, chunkSize: 16_384, onChunk: i =>
                {
                    if (i == 2)
                        cts.Cancel();
                });
                content.Headers.ContentLength = payload.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            });

            using var client = new HttpClient(handler);
            var service = new GitHubUpdateService(client, tempDir);
            var release = new AppUpdateRelease("v1.0.5", new AppVersion(1, 0, 5), "1.0.5", "", GitHubUpdateService.ReleasesPageUrl, null, false, []);
            var asset = new ReleaseAssetInfo(
                "DbSharper.x64.1.0.5.exe",
                payload.Length,
                "https://github.com/fredericoregateiro/db-sharper/releases/download/v1.0.5/DbSharper.x64.1.0.5.exe",
                null,
                null);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadAssetAsync(release, asset, ct: cts.Token));

            var expectedPath = Path.Combine(tempDir, "v1.0.5", "DbSharper.x64.1.0.5.exe");
            Assert.False(File.Exists(expectedPath));
            Assert.False(File.Exists(expectedPath + ".part"));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void AppSettings_UpdateFields_RoundTripAndNormalize()
    {
        var tempDir = CreateTempDir();
        try
        {
            var storage = new AppStorageService(tempDir);
            var settings = new AppSettings
            {
                CheckForUpdatesOnStartup = false,
                SkippedUpdateVersion = "  v1.0.5  "
            }.Normalize();

            storage.SaveSettings(settings);
            var loaded = storage.LoadSettings();

            Assert.False(loaded.CheckForUpdatesOnStartup);
            Assert.Equal("v1.0.5", loaded.SkippedUpdateVersion);

            loaded.SkippedUpdateVersion = "   ";
            loaded.Normalize();
            Assert.Null(loaded.SkippedUpdateVersion);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static ReleaseAssetInfo Asset(string name, long size) =>
        new(name, size, $"https://github.com/fredericoregateiro/db-sharper/releases/download/v1.0.5/{name}", null, null);

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "db-sharper-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class ChunkedContent(byte[] data, int chunkSize, Action<int>? onChunk = null) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            int offset = 0;
            int chunkIdx = 0;
            while (offset < data.Length)
            {
                onChunk?.Invoke(chunkIdx++);
                var count = Math.Min(chunkSize, data.Length - offset);
                await stream.WriteAsync(data.AsMemory(offset, count));
                offset += count;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = data.Length;
            return true;
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
