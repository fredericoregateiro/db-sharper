using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace DbSharper.Core.Platform;

public sealed record SingleInstanceMessage(IReadOnlyList<string> FilePaths, bool ActivateWindow);

public sealed class SingleInstanceIpcService : IDisposable
{
    private const int MaxLinesPerConnection = 64;
    private readonly string _pipeName;
    private readonly Mutex? _mutex;
    private readonly FileStream? _lockFileStream;
    private readonly string? _lockFilePath;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    private SingleInstanceIpcService(
        string pipeName,
        bool isPrimaryInstance,
        Mutex? mutex = null,
        FileStream? lockFileStream = null,
        string? lockFilePath = null)
    {
        _pipeName = pipeName;
        IsPrimaryInstance = isPrimaryInstance;
        _mutex = mutex;
        _lockFileStream = lockFileStream;
        _lockFilePath = lockFilePath;
    }

    public static string BuildDefaultPipeName(string? storageRoot = null)
    {
        var effectiveRoot = string.IsNullOrWhiteSpace(storageRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "db-sharper")
            : storageRoot;
        var identity = $"{Environment.UserName}|{effectiveRoot}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        var shortHex = Convert.ToHexString(hash.AsSpan(0, 8));
        return $"DbSharper.IPC.{shortHex}";
    }

    public static SingleInstanceIpcService TryAcquirePrimary(string? customPipeName = null, string? lockDirectory = null)
    {
        var pipeName = string.IsNullOrWhiteSpace(customPipeName)
            ? BuildDefaultPipeName(lockDirectory)
            : customPipeName.Trim();

        if (OperatingSystem.IsWindows())
        {
            var mutex = new Mutex(initiallyOwned: true, name: $@"Local\{pipeName}", out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return new SingleInstanceIpcService(pipeName, isPrimaryInstance: false);
            }

            return new SingleInstanceIpcService(pipeName, isPrimaryInstance: true, mutex: mutex);
        }

        var dir = string.IsNullOrWhiteSpace(lockDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "db-sharper")
            : lockDirectory;
        Directory.CreateDirectory(dir);
        var lockPath = Path.Combine(dir, $".{pipeName}.lock");

        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new SingleInstanceIpcService(pipeName, isPrimaryInstance: true, lockFileStream: stream, lockFilePath: lockPath);
        }
        catch (IOException)
        {
            return new SingleInstanceIpcService(pipeName, isPrimaryInstance: false);
        }
    }

    public bool TryForwardToPrimary(IReadOnlyList<string> filePaths, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);

            using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: false);
            if (filePaths.Count > 0)
            {
                foreach (var path in filePaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    var sanitized = path.Replace("\r", string.Empty).Replace("\n", string.Empty);
                    writer.WriteLine($"OPEN\t{sanitized}");
                }
            }

            writer.WriteLine("ACTIVATE");
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }
    }

    public void StartListening(Action<SingleInstanceMessage> onMessage)
    {
        if (!IsPrimaryInstance)
            throw new InvalidOperationException("Cannot start IPC listener on a secondary instance.");

        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(onMessage, ct), ct);
    }

    private async Task ListenLoopAsync(Action<SingleInstanceMessage> onMessage, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var filePaths = new List<string>();
                bool activate = false;

                for (int i = 0; i < MaxLinesPerConnection; i++)
                {
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null)
                        break;

                    if (line.StartsWith("OPEN\t", StringComparison.Ordinal))
                    {
                        var path = line[5..].Trim();
                        if (!string.IsNullOrWhiteSpace(path))
                            filePaths.Add(path);
                    }
                    else if (string.Equals(line, "ACTIVATE", StringComparison.Ordinal))
                    {
                        activate = true;
                    }
                }

                if (activate || filePaths.Count > 0)
                {
                    try
                    {
                        onMessage(new SingleInstanceMessage(filePaths, activate || filePaths.Count > 0));
                    }
                    catch
                    {
                        // Never allow subscriber exceptions to tear down the IPC listener.
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
                // Transient broken pipe or client disconnect; continue listening.
            }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _cts?.Dispose();
        _cts = null;

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            _mutex.Dispose();
        }

        if (_lockFileStream is not null)
        {
            _lockFileStream.Dispose();
            if (!string.IsNullOrWhiteSpace(_lockFilePath))
            {
                try
                {
                    File.Delete(_lockFilePath);
                }
                catch
                {
                    // Best-effort lock file cleanup.
                }
            }
        }
    }
}
