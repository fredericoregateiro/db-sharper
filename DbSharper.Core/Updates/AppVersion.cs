using System.Globalization;
using System.Reflection;

namespace DbSharper.Core.Updates;

public readonly record struct AppVersion(
    int Major,
    int Minor,
    int Patch,
    int Revision = 0,
    string? PreRelease = null) : IComparable<AppVersion>
{
    public static bool TryParse(string? raw, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var span = raw.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            span = span[1..];

        // Strip build metadata (+...)
        var plusIdx = span.IndexOf('+');
        if (plusIdx >= 0)
            span = span[..plusIdx];

        // Split optional pre-release suffix (-...)
        string? preRelease = null;
        var dashIdx = span.IndexOf('-');
        if (dashIdx >= 0)
        {
            var preSpan = span[(dashIdx + 1)..];
            if (preSpan.IsEmpty)
                return false;

            preRelease = preSpan.ToString();
            var preParts = preRelease.Split('.');
            foreach (var part in preParts)
            {
                if (string.IsNullOrEmpty(part))
                    return false;
            }

            span = span[..dashIdx];
        }

        if (span.IsEmpty)
            return false;

        var parts = span.ToString().Split('.');
        if (parts.Length is < 2 or > 4)
            return false;

        var nums = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i])
                || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i])
                || nums[i] < 0)
            {
                return false;
            }
        }

        version = new AppVersion(nums[0], nums[1], nums[2], nums[3], preRelease);
        return true;
    }

    public static AppVersion Parse(string raw)
    {
        if (TryParse(raw, out var version))
            return version;

        throw new FormatException($"Invalid version string: '{raw}'.");
    }

    public int CompareTo(AppVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        cmp = Revision.CompareTo(other.Revision);
        if (cmp != 0) return cmp;

        return ComparePreRelease(PreRelease, other.PreRelease);
    }

    private static int ComparePreRelease(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrEmpty(left);
        var rightEmpty = string.IsNullOrEmpty(right);

        if (leftEmpty && rightEmpty) return 0;
        if (leftEmpty) return 1;  // Release > pre-release
        if (rightEmpty) return -1;

        var leftParts = left!.Split('.');
        var rightParts = right!.Split('.');
        var minLen = Math.Min(leftParts.Length, rightParts.Length);

        for (int i = 0; i < minLen; i++)
        {
            var lp = leftParts[i];
            var rp = rightParts[i];
            if (string.Equals(lp, rp, StringComparison.Ordinal))
                continue;

            var leftIsNum = int.TryParse(lp, NumberStyles.None, CultureInfo.InvariantCulture, out var ln);
            var rightIsNum = int.TryParse(rp, NumberStyles.None, CultureInfo.InvariantCulture, out var rn);

            if (leftIsNum && rightIsNum)
            {
                var ncmp = ln.CompareTo(rn);
                if (ncmp != 0) return ncmp;
            }
            else if (leftIsNum)
            {
                return -1; // Numeric identifiers have lower precedence than non-numeric
            }
            else if (rightIsNum)
            {
                return 1;
            }
            else
            {
                var scmp = string.CompareOrdinal(lp, rp);
                if (scmp != 0) return scmp;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    public override string ToString()
    {
        var core = Revision > 0
            ? $"{Major}.{Minor}.{Patch}.{Revision}"
            : $"{Major}.{Minor}.{Patch}";
        return string.IsNullOrEmpty(PreRelease) ? core : $"{core}-{PreRelease}";
    }

    public string ToDisplayString() => $"v{this}";
}

public static class AppVersionHelper
{
    public static AppVersion GetCurrentVersion(Assembly? assembly = null)
    {
        var target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionHelper).Assembly;

        var infoVersion = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (AppVersion.TryParse(infoVersion, out var parsed))
            return parsed;

        var asmVersion = target.GetName().Version;
        if (asmVersion is not null)
        {
            return new AppVersion(
                Math.Max(0, asmVersion.Major),
                Math.Max(0, asmVersion.Minor),
                Math.Max(0, asmVersion.Build),
                Math.Max(0, asmVersion.Revision));
        }

        return new AppVersion(1, 0, 0);
    }
}
