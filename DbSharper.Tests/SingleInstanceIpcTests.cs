using DbSharper.Core.Platform;
using Xunit;

namespace DbSharper.Tests;

public sealed class SingleInstanceIpcTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_ipc_tests_{Guid.NewGuid():N}");

    public SingleInstanceIpcTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task PrimaryAndSecondaryInstance_ForwardsPathsWithSpacesAndUnicodeAndActivate()
    {
        var pipeName = $"DbSharper.Test.{Guid.NewGuid():N}"[..28];

        using var primary = SingleInstanceIpcService.TryAcquirePrimary(pipeName, _tempDir);
        Assert.True(primary.IsPrimaryInstance);

        using var secondary = SingleInstanceIpcService.TryAcquirePrimary(pipeName, _tempDir);
        Assert.False(secondary.IsPrimaryInstance);

        var receivedMessages = new List<SingleInstanceMessage>();
        var firstMessageTcs = new TaskCompletionSource<SingleInstanceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondMessageTcs = new TaskCompletionSource<SingleInstanceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        primary.StartListening(msg =>
        {
            lock (receivedMessages)
            {
                receivedMessages.Add(msg);
                if (receivedMessages.Count == 1)
                    firstMessageTcs.TrySetResult(msg);
                else if (receivedMessages.Count == 2)
                    secondMessageTcs.TrySetResult(msg);
            }
        });

        var unicodePath = Path.Combine(_tempDir, "base de dados café.sqlite");
        Assert.True(secondary.TryForwardToPrimary([unicodePath]));

        var first = await firstMessageTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(first.ActivateWindow);
        var receivedPath = Assert.Single(first.FilePaths);
        Assert.Equal(unicodePath, receivedPath);

        Assert.True(secondary.TryForwardToPrimary([]));
        var second = await secondMessageTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(second.ActivateWindow);
        Assert.Empty(second.FilePaths);
    }

    [Fact]
    public void Dispose_ReleasesLockAndAllowsReacquisition()
    {
        var pipeName = $"DbSharper.Test.{Guid.NewGuid():N}"[..28];

        var first = SingleInstanceIpcService.TryAcquirePrimary(pipeName, _tempDir);
        Assert.True(first.IsPrimaryInstance);
        first.Dispose();

        using var second = SingleInstanceIpcService.TryAcquirePrimary(pipeName, _tempDir);
        Assert.True(second.IsPrimaryInstance);
    }
}
