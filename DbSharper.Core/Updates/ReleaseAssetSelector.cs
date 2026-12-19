using System.Globalization;
using System.Runtime.InteropServices;

namespace DbSharper.Core.Updates;

public static class ReleaseAssetSelector
{
    private static readonly string[] IgnoredExtensions =
    [
        ".sha256", ".sha512", ".md5", ".sig", ".asc",
        ".txt", ".json", ".pdb", ".blockmap", ".yml", ".yaml"
    ];

    public static UpdatePlatform GetCurrentPlatform()
    {
        if (OperatingSystem.IsWindows()) return UpdatePlatform.Windows;
        if (OperatingSystem.IsMacOS()) return UpdatePlatform.MacOS;
        if (OperatingSystem.IsLinux()) return UpdatePlatform.Linux;
        return UpdatePlatform.Unknown;
    }

    public static Architecture GetCurrentArchitecture() => RuntimeInformation.ProcessArchitecture;

    public static string GetPlatformLabel(UpdatePlatform platform, Architecture arch)
    {
        var osName = platform switch
        {
            UpdatePlatform.Windows => "Windows",
            UpdatePlatform.MacOS => "macOS",
            UpdatePlatform.Linux => "Linux",
            _ => "Unknown OS"
        };

        var archName = arch switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => arch.ToString().ToLowerInvariant()
        };

        return $"{osName} ({archName})";
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0)
            return "—";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIdx = 0;

        while (value >= 1024 && unitIdx < units.Length - 1)
        {
            value /= 1024;
            unitIdx++;
        }

        return unitIdx switch
        {
            0 => string.Format(CultureInfo.InvariantCulture, "{0:0} {1}", value, units[unitIdx]),
            1 => string.Format(CultureInfo.InvariantCulture, "{0:0} {1}", value, units[unitIdx]),
            2 => string.Format(CultureInfo.InvariantCulture, "{0:0.0} {1}", value, units[unitIdx]),
            _ => string.Format(CultureInfo.InvariantCulture, "{0:0.00} {1}", value, units[unitIdx])
        };
    }

    public static ReleaseAssetInfo? SelectBestAsset(
        IReadOnlyList<ReleaseAssetInfo> assets,
        UpdatePlatform platform,
        Architecture arch,
        bool? isDebianFamily = null,
        bool? isRpmFamily = null)
    {
        if (assets.Count == 0 || platform == UpdatePlatform.Unknown)
            return null;

        ReleaseAssetInfo? best = null;
        int bestScore = int.MinValue;

        var debian = isDebianFamily ?? (OperatingSystem.IsLinux() && File.Exists("/etc/debian_version"));
        var rpm = isRpmFamily ?? (OperatingSystem.IsLinux()
            && (File.Exists("/etc/redhat-release") || File.Exists("/etc/fedora-release")));

        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Name) || string.IsNullOrWhiteSpace(asset.DownloadUrl))
                continue;

            var score = ScoreAsset(asset.Name, platform, arch, debian, rpm);
            if (score > bestScore)
            {
                bestScore = score;
                best = asset;
            }
        }

        return best;
    }

    private static int ScoreAsset(
        string fileName,
        UpdatePlatform platform,
        Architecture arch,
        bool isDebianFamily,
        bool isRpmFamily)
    {
        var lower = fileName.ToLowerInvariant();

        foreach (var ext in IgnoredExtensions)
        {
            if (lower.EndsWith(ext, StringComparison.Ordinal))
                return int.MinValue;
        }

        var tokens = Tokenize(lower);

        return platform switch
        {
            UpdatePlatform.Windows => ScoreWindows(lower, tokens, arch),
            UpdatePlatform.MacOS => ScoreMacOS(lower, tokens, arch),
            UpdatePlatform.Linux => ScoreLinux(lower, tokens, arch, isDebianFamily, isRpmFamily),
            _ => int.MinValue
        };
    }

    private static int ScoreWindows(string lower, HashSet<string> tokens, Architecture arch)
    {
        if (lower.EndsWith(".dmg", StringComparison.Ordinal)
            || lower.EndsWith(".pkg", StringComparison.Ordinal)
            || lower.EndsWith(".appimage", StringComparison.Ordinal)
            || lower.EndsWith(".deb", StringComparison.Ordinal)
            || lower.EndsWith(".rpm", StringComparison.Ordinal)
            || HasAnyToken(tokens, "macos", "osx", "darwin", "linux"))
        {
            return int.MinValue;
        }

        int extScore;
        if (lower.EndsWith(".exe", StringComparison.Ordinal))
            extScore = 400;
        else if (lower.EndsWith(".msi", StringComparison.Ordinal))
            extScore = 350;
        else if (lower.EndsWith(".msix", StringComparison.Ordinal))
            extScore = 300;
        else if (lower.EndsWith(".zip", StringComparison.Ordinal) && HasAnyToken(tokens, "win", "windows", "win64", "win32"))
            extScore = 100;
        else
            return int.MinValue;

        var archScore = ScoreWindowsArch(tokens, arch);
        return archScore == int.MinValue ? int.MinValue : extScore + archScore;
    }

    private static int ScoreWindowsArch(HashSet<string> tokens, Architecture arch)
    {
        bool isX64 = HasAnyToken(tokens, "x64", "amd64", "x86_64", "win64");
        bool isArm64 = HasAnyToken(tokens, "arm64", "aarch64");
        bool isX86 = HasAnyToken(tokens, "x86", "win32", "ia32");
        bool isNeutral = !isX64 && !isArm64 && !isX86;

        return arch switch
        {
            Architecture.X64 => isX64 ? 100 : isNeutral ? 40 : isX86 ? 10 : int.MinValue,
            Architecture.Arm64 => isArm64 ? 100 : isNeutral ? 40 : isX64 ? 20 : int.MinValue,
            Architecture.X86 => isX86 ? 100 : isNeutral ? 40 : int.MinValue,
            _ => isNeutral ? 40 : int.MinValue
        };
    }

    private static int ScoreMacOS(string lower, HashSet<string> tokens, Architecture arch)
    {
        if (lower.EndsWith(".exe", StringComparison.Ordinal)
            || lower.EndsWith(".msi", StringComparison.Ordinal)
            || lower.EndsWith(".msix", StringComparison.Ordinal)
            || lower.EndsWith(".deb", StringComparison.Ordinal)
            || lower.EndsWith(".rpm", StringComparison.Ordinal)
            || lower.EndsWith(".appimage", StringComparison.Ordinal)
            || HasAnyToken(tokens, "win", "windows", "win64", "win32", "linux"))
        {
            return int.MinValue;
        }

        int extScore;
        if (lower.EndsWith(".dmg", StringComparison.Ordinal))
            extScore = 400;
        else if (lower.EndsWith(".pkg", StringComparison.Ordinal))
            extScore = 350;
        else if ((lower.EndsWith(".zip", StringComparison.Ordinal) || lower.EndsWith(".tar.gz", StringComparison.Ordinal))
            && HasAnyToken(tokens, "mac", "macos", "osx", "darwin"))
            extScore = 100;
        else
            return int.MinValue;

        var archScore = ScoreMacOSArch(tokens, arch);
        return archScore == int.MinValue ? int.MinValue : extScore + archScore;
    }

    private static int ScoreMacOSArch(HashSet<string> tokens, Architecture arch)
    {
        bool isArm64 = HasAnyToken(tokens, "arm64", "aarch64", "apple-silicon", "m1", "m2", "m3");
        bool isX64 = HasAnyToken(tokens, "x64", "amd64", "x86_64", "intel");
        bool isUniversal = HasAnyToken(tokens, "universal");
        bool isNeutral = !isArm64 && !isX64 && !isUniversal;

        return arch switch
        {
            Architecture.Arm64 => isArm64 ? 100 : isUniversal ? 80 : isNeutral ? 40 : isX64 ? 20 : int.MinValue,
            Architecture.X64 => isX64 ? 100 : isUniversal ? 80 : isNeutral ? 40 : int.MinValue,
            _ => isUniversal ? 80 : isNeutral ? 40 : int.MinValue
        };
    }

    private static int ScoreLinux(
        string lower,
        HashSet<string> tokens,
        Architecture arch,
        bool isDebianFamily,
        bool isRpmFamily)
    {
        if (lower.EndsWith(".exe", StringComparison.Ordinal)
            || lower.EndsWith(".msi", StringComparison.Ordinal)
            || lower.EndsWith(".msix", StringComparison.Ordinal)
            || lower.EndsWith(".dmg", StringComparison.Ordinal)
            || lower.EndsWith(".pkg", StringComparison.Ordinal)
            || HasAnyToken(tokens, "win", "windows", "win64", "win32", "macos", "osx", "darwin"))
        {
            return int.MinValue;
        }

        int extScore;
        if (lower.EndsWith(".appimage", StringComparison.Ordinal))
            extScore = 400;
        else if (lower.EndsWith(".deb", StringComparison.Ordinal))
            extScore = isDebianFamily ? 380 : 300;
        else if (lower.EndsWith(".rpm", StringComparison.Ordinal))
            extScore = isRpmFamily ? 380 : 300;
        else if (lower.EndsWith(".tar.gz", StringComparison.Ordinal))
            extScore = 200;
        else
            return int.MinValue;

        var archScore = ScoreLinuxArch(tokens, arch);
        return archScore == int.MinValue ? int.MinValue : extScore + archScore;
    }

    private static int ScoreLinuxArch(HashSet<string> tokens, Architecture arch)
    {
        bool isX64 = HasAnyToken(tokens, "x64", "amd64", "x86_64");
        bool isArm64 = HasAnyToken(tokens, "arm64", "aarch64");
        bool isNeutral = !isX64 && !isArm64;

        return arch switch
        {
            Architecture.X64 => isX64 ? 100 : isNeutral ? 40 : int.MinValue,
            Architecture.Arm64 => isArm64 ? 100 : isNeutral ? 40 : int.MinValue,
            _ => isNeutral ? 40 : int.MinValue
        };
    }

    private static HashSet<string> Tokenize(string lowerFileName)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        // Handle compound tokens like x86_64 and apple-silicon before splitting
        if (lowerFileName.Contains("x86_64", StringComparison.Ordinal))
            tokens.Add("x86_64");
        if (lowerFileName.Contains("apple-silicon", StringComparison.Ordinal))
            tokens.Add("apple-silicon");

        foreach (var part in lowerFileName.Split(['.', '-', '_', ' ', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            tokens.Add(part);
        }

        return tokens;
    }

    private static bool HasAnyToken(HashSet<string> tokens, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            if (tokens.Contains(c))
                return true;
        }
        return false;
    }
}
