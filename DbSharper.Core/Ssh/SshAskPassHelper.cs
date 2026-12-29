using System.IO.Pipes;
using System.Text;

namespace DbSharper.Core.Ssh;

public static class SshAskPassHelper
{
    public const string AskPassPipeEnvVar = "DBSHARPER_SSH_ASKPASS_PIPE";
    public const string AskPassSecretEnvVar = "DBSHARPER_SSH_ASKPASS_SECRET";

    public static string? SelfExecutablePath { get; set; }

    public static bool TryHandleIfInvoked()
    {
        var pipeName = Environment.GetEnvironmentVariable(AskPassPipeEnvVar);
        if (string.IsNullOrWhiteSpace(pipeName))
            return false;

        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In);
            pipe.Connect(3000);
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            var secret = reader.ReadToEnd();
            using var stdout = Console.OpenStandardOutput();
            var bytes = Encoding.UTF8.GetBytes(secret + "\n");
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }
        catch
        {
            Environment.ExitCode = 1;
        }

        return true;
    }

    internal sealed class AskPassSession : IAsyncDisposable, IDisposable
    {
        private readonly string _secret;
        private readonly CancellationTokenSource? _cts;
        private readonly Task? _serverTask;
        private readonly string? _tempDir;
        private int _disposed;

        public IReadOnlyDictionary<string, string> EnvironmentVariables { get; }

        public AskPassSession(string secret)
        {
            _secret = secret;

            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SSH_ASKPASS_REQUIRE"] = "force",
                ["DISPLAY"] = "dbsharper:0"
            };

            if (!string.IsNullOrWhiteSpace(SelfExecutablePath) && File.Exists(SelfExecutablePath))
            {
                var pipeName = $"dbsharper-askpass-{Guid.NewGuid():N}";
                _cts = new CancellationTokenSource();
                _serverTask = ServePipeAsync(pipeName, _secret, _cts.Token);

                env["SSH_ASKPASS"] = SelfExecutablePath;
                env[AskPassPipeEnvVar] = pipeName;
            }
            else
            {
                _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_askpass_{Guid.NewGuid():N}");
                Directory.CreateDirectory(_tempDir);

                if (OperatingSystem.IsWindows())
                {
                    var scriptPath = Path.Combine(_tempDir, "askpass.cmd");
                    File.WriteAllText(
                        scriptPath,
                        $"@echo off\r\npowershell -NoProfile -NonInteractive -Command \"[Console]::WriteLine($env:{AskPassSecretEnvVar})\"\r\n",
                        Encoding.ASCII);
                    env["SSH_ASKPASS"] = scriptPath;
                    env[AskPassSecretEnvVar] = _secret;
                }
                else
                {
                    var scriptPath = Path.Combine(_tempDir, "askpass.sh");
                    File.WriteAllText(
                        scriptPath,
                        $"#!/bin/sh\nprintf '%s\\n' \"${AskPassSecretEnvVar}\"\n",
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    try
                    {
                        File.SetUnixFileMode(
                            scriptPath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    }
                    catch
                    {
                        // Best effort on filesystems that do not support Unix modes.
                    }
                    env["SSH_ASKPASS"] = scriptPath;
                    env[AskPassSecretEnvVar] = _secret;
                }
            }

            EnvironmentVariables = env;
        }

        private static async Task ServePipeAsync(string pipeName, string secret, CancellationToken ct)
        {
            var payload = Encoding.UTF8.GetBytes(secret);
            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.Out,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    await server.WriteAsync(payload, ct).ConfigureAwait(false);
                    await server.FlushAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _cts?.Cancel(); } catch { }
            try { _cts?.Dispose(); } catch { }
            CleanupTempDir();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _cts?.Cancel(); } catch { }
            if (_serverTask is not null)
            {
                try { await _serverTask.ConfigureAwait(false); } catch { }
            }
            try { _cts?.Dispose(); } catch { }
            CleanupTempDir();
        }

        private void CleanupTempDir()
        {
            if (_tempDir is null)
                return;

            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best effort cleanup of temporary askpass script.
            }
        }
    }
}
