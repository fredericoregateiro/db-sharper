using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DbSharper.Core.Models;
using DbSharper.Core.Transfer;

namespace DbSharper.Core.Ssh;

public static class SshTunnelManager
{
    private const int MaxStartupStderrLines = 200;
    private const int MaxBindRetries = 2;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<int, WeakReference<SshTunnelLease>> ActiveLeases = new();
    private static int _nextLeaseId;

    static SshTunnelManager()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var entry in ActiveLeases.ToArray())
            {
                if (ActiveLeases.TryRemove(entry.Key, out var weak) && weak.TryGetTarget(out var lease))
                {
                    try { lease.Dispose(); } catch { }
                }
            }
        };
    }

    internal static string ExpandTildePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim();
        if (trimmed == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (trimmed.StartsWith("~/", StringComparison.Ordinal)
            || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var remainder = trimmed[2..].Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            return Path.Combine(home, remainder);
        }

        return trimmed;
    }

    internal static void ValidateConfig(ConnectionProfile profile, SshTunnelConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Host))
            throw new InvalidOperationException("SSH host is required.");

        if (config.Port < 0 || config.Port > 65535)
            throw new InvalidOperationException($"SSH port must be between 1 and 65535 (got {config.Port}).");

        if (config.AuthMethod is SshAuthMethod.Password or SshAuthMethod.PrivateKey
            && string.IsNullOrWhiteSpace(config.Username))
        {
            throw new InvalidOperationException("SSH username is required for password and private key authentication.");
        }

        if (config.AuthMethod == SshAuthMethod.PrivateKey)
        {
            if (string.IsNullOrWhiteSpace(config.PrivateKeyPath))
                throw new InvalidOperationException("SSH private key file path is required.");

            var expanded = ExpandTildePath(config.PrivateKeyPath);
            if (!File.Exists(expanded))
                throw new FileNotFoundException($"SSH private key file was not found: '{expanded}'.", expanded);
        }
    }

    internal static ProcessStartInfo BuildSshStartInfo(
        string sshPath,
        ConnectionProfile profile,
        SshTunnelConfig config,
        int localPort,
        IReadOnlyDictionary<string, string>? askPassEnv = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = sshPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-N");
        psi.ArgumentList.Add("-T");
        psi.ArgumentList.Add("-v");

        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("ExitOnForwardFailure=yes");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("ServerAliveInterval=30");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("ServerAliveCountMax=3");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("ConnectTimeout=15");
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("NumberOfPasswordPrompts=1");

        var strictHostKey = config.HostKeyPolicy switch
        {
            SshHostKeyPolicy.Strict => "yes",
            SshHostKeyPolicy.Disabled => "no",
            _ => "accept-new"
        };
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add($"StrictHostKeyChecking={strictHostKey}");

        switch (config.AuthMethod)
        {
            case SshAuthMethod.AgentOrConfig:
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("BatchMode=yes");
                break;

            case SshAuthMethod.PrivateKey:
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("IdentitiesOnly=yes");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(ExpandTildePath(config.PrivateKeyPath));
                if (askPassEnv is null)
                {
                    psi.ArgumentList.Add("-o");
                    psi.ArgumentList.Add("BatchMode=yes");
                }
                break;

            case SshAuthMethod.Password:
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("PreferredAuthentications=password,keyboard-interactive");
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("PubkeyAuthentication=no");
                break;
        }

        if (config.Port > 0)
        {
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(config.Port.ToString());
        }
        else if (config.AuthMethod != SshAuthMethod.AgentOrConfig)
        {
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("22");
        }

        var remoteHost = string.IsNullOrWhiteSpace(profile.Host) ? "127.0.0.1" : profile.Host.Trim();
        if (remoteHost.Contains(':') && !(remoteHost.StartsWith('[') && remoteHost.EndsWith(']')))
            remoteHost = $"[{remoteHost}]";

        var remotePort = profile.Port > 0
            ? profile.Port
            : (profile.Engine == DatabaseEngine.PostgreSql ? 5432 : 3306);

        psi.ArgumentList.Add("-L");
        psi.ArgumentList.Add($"127.0.0.1:{localPort}:{remoteHost}:{remotePort}");

        if (!string.IsNullOrWhiteSpace(config.Username))
        {
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add(config.Username.Trim());
        }

        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(config.Host.Trim());

        if (askPassEnv is not null)
        {
            foreach (var kv in askPassEnv)
                psi.Environment[kv.Key] = kv.Value;
        }

        return psi;
    }

    internal static string ExtractUserFriendlyError(IReadOnlyList<string> stderrLines, int exitCode)
    {
        var nonEmpty = stderrLines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var meaningful = nonEmpty
            .Where(l =>
                !l.StartsWith("debug1:", StringComparison.OrdinalIgnoreCase)
                && !l.StartsWith("debug2:", StringComparison.OrdinalIgnoreCase)
                && !l.StartsWith("debug3:", StringComparison.OrdinalIgnoreCase)
                && !l.StartsWith("OpenSSH_", StringComparison.OrdinalIgnoreCase)
                && !l.StartsWith("Pseudo-terminal", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (meaningful.Count > 0)
            return string.Join(Environment.NewLine, meaningful);

        if (nonEmpty.Count > 0)
            return string.Join(Environment.NewLine, nonEmpty.TakeLast(3));

        return $"ssh exited with code {exitCode}.";
    }

    public static async Task<SshTunnelLease?> OpenIfEnabledAsync(
        ConnectionProfile profile,
        ConnectionSecrets? secrets,
        CancellationToken ct = default)
    {
        if (!profile.UsesSshTunnel)
            return null;

        var config = profile.SshTunnel!;
        ValidateConfig(profile, config);

        var sshPath = ResolveSshExecutable(secrets?.SshExecutablePath);

        string? askPassSecret = config.AuthMethod switch
        {
            SshAuthMethod.Password => !string.IsNullOrEmpty(secrets?.SshPassword)
                ? secrets.SshPassword
                : throw new InvalidOperationException("SSH password is required."),
            SshAuthMethod.PrivateKey => !string.IsNullOrEmpty(secrets?.SshPassphrase)
                ? secrets.SshPassphrase
                : null,
            _ => null
        };

        for (int attempt = 0; attempt <= MaxBindRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            int localPort = ReserveFreeLoopbackPort();
            SshAskPassHelper.AskPassSession? askPassSession = askPassSecret is not null
                ? new SshAskPassHelper.AskPassSession(askPassSecret)
                : null;

            Process? proc = null;
            CancellationTokenSource? drainCts = null;
            try
            {
                var psi = BuildSshStartInfo(sshPath, profile, config, localPort, askPassSession?.EnvironmentVariables);
                proc = new Process { StartInfo = psi };
                if (!proc.Start())
                    throw new InvalidOperationException($"Failed to start SSH client '{sshPath}'.");

                try { proc.StandardInput.Close(); } catch { }

                drainCts = new CancellationTokenSource();
                var stderrLines = new List<string>();
                var stderrLock = new object();
                var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var stdoutDrain = DrainStdoutAsync(proc.StandardOutput.BaseStream, drainCts.Token);
                var stderrDrain = MonitorStderrAsync(proc.StandardError, stderrLines, stderrLock, readyTcs, drainCts.Token);

                using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                startupCts.CancelAfter(StartupTimeout);

                bool ready = false;
                try
                {
                    var exitTask = proc.WaitForExitAsync(startupCts.Token);
                    var completed = await Task.WhenAny(readyTcs.Task, exitTask).ConfigureAwait(false);
                    if (completed == readyTcs.Task)
                    {
                        ready = await readyTcs.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        await exitTask.ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    TryKillProcess(proc);
                    drainCts.Cancel();
                    throw new TimeoutException($"SSH tunnel to '{config.Host}' timed out after {StartupTimeout.TotalSeconds:0}s.");
                }

                if (ready && !proc.HasExited)
                {
                    if (askPassSession is not null)
                    {
                        await askPassSession.DisposeAsync().ConfigureAwait(false);
                        askPassSession = null;
                    }

                    int leaseId = Interlocked.Increment(ref _nextLeaseId);
                    var lease = new SshTunnelLease(
                        proc,
                        localPort,
                        config.Host.Trim(),
                        config.EffectivePort,
                        drainCts,
                        stdoutDrain,
                        stderrDrain,
                        leaseId,
                        id => ActiveLeases.TryRemove(id, out _));

                    ActiveLeases[leaseId] = new WeakReference<SshTunnelLease>(lease);
                    proc = null;
                    drainCts = null;
                    return lease;
                }

                TryKillProcess(proc);
                try { await Task.WhenAny(stderrDrain, Task.Delay(500)).ConfigureAwait(false); } catch { }

                List<string> snapshot;
                lock (stderrLock)
                    snapshot = [.. stderrLines];

                int exitCode = proc.HasExited ? proc.ExitCode : -1;
                var errorMessage = ExtractUserFriendlyError(snapshot, exitCode);

                bool isPortInUse = attempt < MaxBindRetries
                    && (errorMessage.Contains("Address already in use", StringComparison.OrdinalIgnoreCase)
                        || errorMessage.Contains("cannot listen to port", StringComparison.OrdinalIgnoreCase));

                if (isPortInUse)
                    continue;

                throw new InvalidOperationException($"SSH tunnel failed: {errorMessage}");
            }
            finally
            {
                if (askPassSession is not null)
                    await askPassSession.DisposeAsync().ConfigureAwait(false);

                if (drainCts is not null)
                {
                    try { drainCts.Cancel(); } catch { }
                    try { drainCts.Dispose(); } catch { }
                }

                if (proc is not null)
                {
                    TryKillProcess(proc);
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        throw new InvalidOperationException("Failed to allocate a local port for the SSH tunnel.");
    }

    private static string ResolveSshExecutable(string? customSshPath)
    {
        if (!string.IsNullOrWhiteSpace(customSshPath))
        {
            var trimmed = customSshPath.Trim();
            if (!File.Exists(trimmed))
                throw new FileNotFoundException($"Configured OpenSSH executable was not found: '{trimmed}'.", trimmed);
            return trimmed;
        }

        var detected = CliToolLocator.DetectTool(CliToolLocator.SshKey);
        if (!detected.IsAvailable || string.IsNullOrWhiteSpace(detected.ResolvedPath))
            throw new InvalidOperationException("OpenSSH client ('ssh') was not found on this system. Install OpenSSH or configure its path in Settings → Backup & CLI Tools.");

        return detected.ResolvedPath;
    }

    private static int ReserveFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task DrainStdoutAsync(Stream stdout, CancellationToken ct)
    {
        var buffer = new byte[1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await stdout.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                    break;
            }
        }
        catch
        {
            // Stream closed or cancelled.
        }
    }

    private static async Task MonitorStderrAsync(
        StreamReader stderr,
        List<string> startupLines,
        object linesLock,
        TaskCompletionSource<bool> readyTcs,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await stderr.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (!readyTcs.Task.IsCompleted)
                {
                    lock (linesLock)
                    {
                        if (startupLines.Count < MaxStartupStderrLines)
                            startupLines.Add(line);
                    }

                    if (line.Contains("Local forwarding listening on", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Entering interactive session.", StringComparison.OrdinalIgnoreCase))
                    {
                        readyTcs.TrySetResult(true);
                    }
                }
            }
        }
        catch
        {
            // Stream closed or cancelled.
        }
        finally
        {
            readyTcs.TrySetResult(false);
        }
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
