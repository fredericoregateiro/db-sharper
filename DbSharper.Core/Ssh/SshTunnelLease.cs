using System.Diagnostics;
using DbSharper.Core.Models;

namespace DbSharper.Core.Ssh;

public sealed class SshTunnelLease : IAsyncDisposable, IDisposable
{
    private readonly Process _process;
    private readonly CancellationTokenSource _drainCts;
    private readonly Task _stdoutDrain;
    private readonly Task _stderrDrain;
    private readonly int _leaseId;
    private readonly Action<int> _onDisposed;
    private int _disposed;

    public string LocalHost => "127.0.0.1";
    public int LocalPort { get; }
    public string SshHost { get; }
    public int SshPort { get; }

    public bool IsActive
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0)
                return false;

            try
            {
                return !_process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    internal SshTunnelLease(
        Process process,
        int localPort,
        string sshHost,
        int sshPort,
        CancellationTokenSource drainCts,
        Task stdoutDrain,
        Task stderrDrain,
        int leaseId,
        Action<int> onDisposed)
    {
        _process = process;
        LocalPort = localPort;
        SshHost = sshHost;
        SshPort = sshPort;
        _drainCts = drainCts;
        _stdoutDrain = stdoutDrain;
        _stderrDrain = stderrDrain;
        _leaseId = leaseId;
        _onDisposed = onDisposed;
    }

    public ConnectionProfile CreateTunneledProfile(ConnectionProfile original) =>
        original.WithEndpoint(LocalHost, LocalPort);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _onDisposed(_leaseId);
        try { _drainCts.Cancel(); } catch { }
        TryKillProcess(_process);
        try { _process.Dispose(); } catch { }
        try { _drainCts.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _onDisposed(_leaseId);
        try { _drainCts.Cancel(); } catch { }
        TryKillProcess(_process);

        try
        {
            await Task.WhenAny(
                Task.WhenAll(_stdoutDrain, _stderrDrain),
                Task.Delay(500)).ConfigureAwait(false);
        }
        catch
        {
            // Ignore drain errors during shutdown.
        }

        try { _process.Dispose(); } catch { }
        try { _drainCts.Dispose(); } catch { }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Process may have already exited.
        }
    }
}
