using System.Runtime.InteropServices;
using System.Text;
using DbSharper.Core.Providers;

namespace DbSharper.Core.Platform;

public static class WindowsFileAssociationService
{
    public const string ProgId = "DbSharper.SqliteDatabase";
    public const string FriendlyAppName = "DbSharper";
    public const string ApplicationExeKeyName = "DbSharper.exe";

    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private const uint KeyRead = 0x20019;
    private const uint KeyWrite = 0x20006;
    private const uint RegSz = 1;
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMoreData = 234;
    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegCreateKeyExW(
        nint hKey,
        string lpSubKey,
        uint reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        nint lpSecurityAttributes,
        out nint phkResult,
        out uint lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(
        nint hKey,
        string lpSubKey,
        uint ulOptions,
        uint samDesired,
        out nint phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegSetValueExW(
        nint hKey,
        string? lpValueName,
        uint reserved,
        uint dwType,
        string lpData,
        uint cbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(
        nint hKey,
        string? lpValueName,
        nint lpReserved,
        out uint lpType,
        [Out] byte[]? lpData,
        ref uint lpcbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegDeleteValueW(
        nint hKey,
        string? lpValueName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegDeleteTreeW(
        nint hKey,
        string? lpSubKey);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegCloseKey(nint hKey);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    public static string BuildOpenCommand(string executablePath) =>
        $"\"{executablePath}\" \"%1\"";

    public static string BuildIconValue(string executablePath) =>
        $"\"{executablePath}\",0";

    public static (string? ExecutablePath, string? WarningMessage) ResolveExecutablePath(
        string? processPath = null,
        string? baseDirectory = null)
    {
        var effectiveProcessPath = processPath ?? Environment.ProcessPath;
        var effectiveBaseDir = baseDirectory ?? AppContext.BaseDirectory;

        if (!string.IsNullOrWhiteSpace(effectiveProcessPath))
        {
            var exeName = Path.GetFileName(effectiveProcessPath);
            if (!exeName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                && !exeName.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                && File.Exists(effectiveProcessPath))
            {
                return (effectiveProcessPath, null);
            }
        }

        if (!string.IsNullOrWhiteSpace(effectiveBaseDir))
        {
            var candidate = Path.Combine(effectiveBaseDir, ApplicationExeKeyName);
            if (File.Exists(candidate))
                return (candidate, null);
        }

        if (!string.IsNullOrWhiteSpace(effectiveProcessPath) &&
            (Path.GetFileName(effectiveProcessPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
             || Path.GetFileName(effectiveProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)))
        {
            return (null, "File association registration requires the compiled DbSharper.exe executable (currently running under dotnet.exe).");
        }

        return (null, "Unable to locate DbSharper.exe.");
    }

    public static bool IsRegistered(string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        string? targetExe = executablePath;
        if (string.IsNullOrWhiteSpace(targetExe))
            (targetExe, _) = ResolveExecutablePath();

        var commandValue = ReadRegistryString($@"Software\Classes\{ProgId}\shell\open\command", null);
        if (string.IsNullOrWhiteSpace(commandValue))
            return false;

        if (!string.IsNullOrWhiteSpace(targetExe))
        {
            if (!commandValue.Equals(BuildOpenCommand(targetExe), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        else if (!commandValue.Contains(ApplicationExeKeyName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var ext in SqliteFileHelper.ExplorerRegistrationExtensions)
        {
            if (HasRegistryValue($@"Software\Classes\{ext}\OpenWithProgids", ProgId))
                return true;
        }

        return false;
    }

    public static (bool Success, string Message) Register(string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows File Explorer integration is only supported on Windows.");

        string? targetExe = executablePath;
        if (string.IsNullOrWhiteSpace(targetExe))
        {
            var (resolved, warning) = ResolveExecutablePath();
            if (string.IsNullOrWhiteSpace(resolved))
                return (false, warning ?? "Unable to locate DbSharper.exe.");
            targetExe = resolved;
        }

        try
        {
            var openCommand = BuildOpenCommand(targetExe);
            var iconValue = BuildIconValue(targetExe);

            WriteRegistryString($@"Software\Classes\{ProgId}", null, "SQLite Database");
            WriteRegistryString($@"Software\Classes\{ProgId}\DefaultIcon", null, iconValue);
            WriteRegistryString($@"Software\Classes\{ProgId}\shell\open\command", null, openCommand);

            WriteRegistryString($@"Software\Classes\Applications\{ApplicationExeKeyName}", "FriendlyAppName", FriendlyAppName);
            WriteRegistryString($@"Software\Classes\Applications\{ApplicationExeKeyName}\DefaultIcon", null, iconValue);
            WriteRegistryString($@"Software\Classes\Applications\{ApplicationExeKeyName}\shell\open\command", null, openCommand);

            foreach (var ext in SqliteFileHelper.ExplorerRegistrationExtensions)
            {
                WriteRegistryString($@"Software\Classes\Applications\{ApplicationExeKeyName}\SupportedTypes", ext, string.Empty);
                WriteRegistryString($@"Software\Classes\{ext}\OpenWithProgids", ProgId, string.Empty);

                var currentDefault = ReadRegistryString($@"Software\Classes\{ext}", null);
                if (string.IsNullOrWhiteSpace(currentDefault))
                    WriteRegistryString($@"Software\Classes\{ext}", null, ProgId);
            }

            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
            return (true, "Registered DbSharper in Windows File Explorer for .sqlite, .sqlite3, .db, and .db3 files.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to register Windows file associations: {ex.Message}");
        }
    }

    public static (bool Success, string Message) Unregister()
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows File Explorer integration is only supported on Windows.");

        try
        {
            DeleteRegistryTree($@"Software\Classes\{ProgId}");
            DeleteRegistryTree($@"Software\Classes\Applications\{ApplicationExeKeyName}");

            foreach (var ext in SqliteFileHelper.ExplorerRegistrationExtensions)
            {
                DeleteRegistryValue($@"Software\Classes\{ext}\OpenWithProgids", ProgId);

                var currentDefault = ReadRegistryString($@"Software\Classes\{ext}", null);
                if (string.Equals(currentDefault, ProgId, StringComparison.OrdinalIgnoreCase))
                    DeleteRegistryValue($@"Software\Classes\{ext}", null);
            }

            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
            return (true, "Removed DbSharper file associations from Windows File Explorer.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to unregister Windows file associations: {ex.Message}");
        }
    }

    private static void WriteRegistryString(string subKey, string? valueName, string value)
    {
        int rc = RegCreateKeyExW(HkeyCurrentUser, subKey, 0, null, 0, KeyWrite, 0, out var hKey, out _);
        if (rc != ErrorSuccess)
            throw new InvalidOperationException($"RegCreateKeyExW failed for '{subKey}' (error {rc}).");

        try
        {
            uint cbData = (uint)((value.Length + 1) * sizeof(char));
            rc = RegSetValueExW(hKey, valueName, 0, RegSz, value, cbData);
            if (rc != ErrorSuccess)
                throw new InvalidOperationException($"RegSetValueExW failed for '{subKey}' (error {rc}).");
        }
        finally
        {
            _ = RegCloseKey(hKey);
        }
    }

    private static string? ReadRegistryString(string subKey, string? valueName)
    {
        int rc = RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyRead, out var hKey);
        if (rc != ErrorSuccess)
            return null;

        try
        {
            uint size = 0;
            rc = RegQueryValueExW(hKey, valueName, 0, out _, null, ref size);
            if (rc != ErrorSuccess && rc != ErrorMoreData)
                return null;

            if (size == 0)
                return string.Empty;

            var buffer = new byte[size];
            rc = RegQueryValueExW(hKey, valueName, 0, out var type, buffer, ref size);
            if (rc != ErrorSuccess || type != RegSz)
                return null;

            return Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        }
        finally
        {
            _ = RegCloseKey(hKey);
        }
    }

    private static bool HasRegistryValue(string subKey, string valueName)
    {
        int rc = RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyRead, out var hKey);
        if (rc != ErrorSuccess)
            return false;

        try
        {
            uint size = 0;
            rc = RegQueryValueExW(hKey, valueName, 0, out _, null, ref size);
            return rc == ErrorSuccess || rc == ErrorMoreData;
        }
        finally
        {
            _ = RegCloseKey(hKey);
        }
    }

    private static void DeleteRegistryValue(string subKey, string? valueName)
    {
        int rc = RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyWrite, out var hKey);
        if (rc == ErrorFileNotFound || rc != ErrorSuccess)
            return;

        try
        {
            _ = RegDeleteValueW(hKey, valueName);
        }
        finally
        {
            _ = RegCloseKey(hKey);
        }
    }

    private static void DeleteRegistryTree(string subKey)
    {
        int rc = RegDeleteTreeW(HkeyCurrentUser, subKey);
        if (rc != ErrorSuccess && rc != ErrorFileNotFound)
            throw new InvalidOperationException($"RegDeleteTreeW failed for '{subKey}' (error {rc}).");
    }
}
