using System.Diagnostics;

namespace DbSharper.Core.Updates;

public static class UpdateInstallerLauncher
{
    public static void LaunchInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            throw new FileNotFoundException("Downloaded installer file was not found.", installerPath);

        var workingDir = Path.GetDirectoryName(installerPath) ?? string.Empty;

        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo(installerPath)
            {
                UseShellExecute = true,
                WorkingDirectory = workingDir
            };
            Process.Start(psi);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            var psi = new ProcessStartInfo("open")
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add(installerPath);
            var proc = Process.Start(psi);
            if (proc is null)
                throw new InvalidOperationException("Failed to launch macOS installer opener.");
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            if (installerPath.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
            {
                var mode = File.GetUnixFileMode(installerPath);
                File.SetUnixFileMode(installerPath, mode | UnixFileMode.UserExecute);

                var psi = new ProcessStartInfo(installerPath)
                {
                    UseShellExecute = false,
                    WorkingDirectory = workingDir
                };
                var proc = Process.Start(psi);
                if (proc is null)
                    throw new InvalidOperationException("Failed to launch AppImage installer.");
                return;
            }
            else
            {
                var psi = new ProcessStartInfo("xdg-open")
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(installerPath);
                var proc = Process.Start(psi);
                if (proc is null)
                    throw new InvalidOperationException("Failed to launch installer via xdg-open.");
                return;
            }
        }

        throw new PlatformNotSupportedException("Launching installers is not supported on this platform.");
    }

    public static void OpenUrlInBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true
                });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                Process.Start(psi);
            }
            else if (OperatingSystem.IsLinux())
            {
                var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                Process.Start(psi);
            }
        }
        catch
        {
            // Best-effort browser launch.
        }
    }
}
