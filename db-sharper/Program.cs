using Avalonia;
using DbSharper.Core.Platform;
using DbSharper.Core.Providers;
using DbSharper.Core.Storage;
using System;

namespace DbSharper;

class Program
{
    private const long MaxSkiaGpuCacheBytes = 16L * 1024 * 1024;
    internal static SingleInstanceIpcService? InstanceIpc { get; private set; }

    internal static void ReleaseSingleInstanceLock()
    {
        InstanceIpc?.Dispose();
        InstanceIpc = null;
    }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (DbSharper.Core.Ssh.SshAskPassHelper.TryHandleIfInvoked())
            return;

        DbSharper.Core.Ssh.SshAskPassHelper.SelfExecutablePath = Environment.ProcessPath;

        bool forceNewWindow = Array.Exists(
            args,
            a => string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase));

        if (!forceNewWindow)
        {
            var storageRoot = new AppStorageService().RootDirectory;
            var ipc = SingleInstanceIpcService.TryAcquirePrimary(lockDirectory: storageRoot);
            if (!ipc.IsPrimaryInstance)
            {
                var files = SqliteFileHelper.ExtractFilePathsFromArgs(args);
                if (ipc.TryForwardToPrimary(files))
                {
                    ipc.Dispose();
                    return;
                }

                ipc.Dispose();
            }
            else
            {
                InstanceIpc = ipc;
            }
        }

        try
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            InstanceIpc?.Dispose();
            InstanceIpc = null;
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        bool useLowMemoryRenderer = false;
        try
        {
            useLowMemoryRenderer = new AppStorageService().LoadSettings().UseLowMemoryRenderer;
        }
        catch
        {
            // Fall back to default GPU rendering if settings cannot be read at startup.
        }

        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = MaxSkiaGpuCacheBytes
            });

        if (OperatingSystem.IsWindows())
        {
            builder = builder.With(new Win32PlatformOptions
            {
                RenderingMode = useLowMemoryRenderer
                    ? [Win32RenderingMode.Software]
                    : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
            });
        }

#if DEBUG
        builder = builder
            .WithDeveloperTools()
            .LogToTrace();
#endif

        return builder;
    }
}
