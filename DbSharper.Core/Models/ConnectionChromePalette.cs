using System.Globalization;

namespace DbSharper.Core.Models;

public readonly record struct RgbColor(byte R, byte G, byte B);

public sealed record ConnectionChromePalette(
    RgbColor Background,
    RgbColor Border,
    RgbColor Foreground,
    RgbColor SecondaryForeground)
{
    private static readonly RgbColor DefaultAccent = new(0x3B, 0x82, 0xF6);
    private static readonly RgbColor LightForeground = new(248, 250, 252);
    private static readonly RgbColor LightSecondaryForeground = new(216, 224, 234);
    private static readonly RgbColor DarkForeground = new(17, 24, 39);
    private static readonly RgbColor DarkSecondaryForeground = new(55, 65, 81);

    public static bool TryParseHex(string? hex, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
            return false;

        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
            span = span[1..];

        if (span.Length == 8)
            span = span[2..];

        if (span.Length != 6)
            return false;

        if (!byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        color = new RgbColor(r, g, b);
        return true;
    }

    public static ConnectionChromePalette FromAccentHex(string? hex, bool isLightTheme)
    {
        if (!TryParseHex(hex, out var accent))
            accent = DefaultAccent;

        RgbToHsl(accent, out var h, out var s, out _);

        var targetS = s > 0.08 ? Math.Clamp(s, 0.45, 0.78) : s;
        var targetL = isLightTheme ? 0.27 : 0.23;

        var background = HslToRgb(h, targetS, targetL);

        // High-luminance hues (yellow/green) can exceed safe contrast bounds at fixed HSL lightness;
        // darken slightly until both primary and secondary foregrounds clear WCAG AA (4.5:1).
        while (targetL > 0.12 && GetContrastRatio(background, LightSecondaryForeground) < 4.6)
        {
            targetL -= 0.02;
            background = HslToRgb(h, targetS, targetL);
        }

        var border = HslToRgb(h, Math.Min(1.0, targetS + 0.06), Math.Min(0.45, targetL + 0.11));

        var lightContrast = GetContrastRatio(background, LightForeground);
        var darkContrast = GetContrastRatio(background, DarkForeground);

        var useLightFg = lightContrast >= darkContrast;
        var foreground = useLightFg ? LightForeground : DarkForeground;
        var secondaryForeground = useLightFg ? LightSecondaryForeground : DarkSecondaryForeground;

        return new ConnectionChromePalette(background, border, foreground, secondaryForeground);
    }

    public static double GetRelativeLuminance(RgbColor color)
    {
        static double Linearize(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.03928
                ? srgb / 12.92
                : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R)
             + 0.7152 * Linearize(color.G)
             + 0.0722 * Linearize(color.B);
    }

    public static double GetContrastRatio(RgbColor a, RgbColor b)
    {
        var lumA = GetRelativeLuminance(a);
        var lumB = GetRelativeLuminance(b);
        var lighter = Math.Max(lumA, lumB);
        var darker = Math.Min(lumA, lumB);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static void RgbToHsl(RgbColor color, out double h, out double s, out double l)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        l = (max + min) / 2.0;

        if (delta < 1e-6)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / delta) + 2.0;
        else
            h = ((r - g) / delta) + 4.0;

        h /= 6.0;
    }

    private static RgbColor HslToRgb(double h, double s, double l)
    {
        if (s <= 1e-6)
        {
            var v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return new RgbColor(v, v, v);
        }

        static double HueToRgb(double p, double q, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }

        var q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        var p = 2.0 * l - q;

        var r = HueToRgb(p, q, h + 1.0 / 3.0);
        var g = HueToRgb(p, q, h);
        var b = HueToRgb(p, q, h - 1.0 / 3.0);

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }
}
