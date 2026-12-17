using DbSharper.Core.Models;
using Xunit;

namespace DbSharper.Tests;

public sealed class ConnectionChromePaletteTests
{
    [Theory]
    [InlineData("#EF4444", false)] // Production (Dark theme)
    [InlineData("#EF4444", true)]  // Production (Light theme)
    [InlineData("#F59E0B", false)] // Staging
    [InlineData("#F59E0B", true)]
    [InlineData("#22C55E", false)] // Development
    [InlineData("#22C55E", true)]
    [InlineData("#3B82F6", false)] // Default blue
    [InlineData("#3B82F6", true)]
    [InlineData("#FFFBEB", false)] // Very light custom color
    [InlineData("#FFFBEB", true)]
    [InlineData("#09090B", false)] // Very dark near-gray custom color
    [InlineData("#09090B", true)]
    [InlineData("#FF8B5CF6", false)] // AARRGGBB format
    [InlineData("invalid", false)]
    [InlineData("", true)]
    [InlineData(null, false)]
    public void FromAccentHex_AlwaysProducesHighContrastForeground(string? hex, bool isLightTheme)
    {
        var palette = ConnectionChromePalette.FromAccentHex(hex, isLightTheme);

        var primaryContrast = ConnectionChromePalette.GetContrastRatio(palette.Background, palette.Foreground);
        var secondaryContrast = ConnectionChromePalette.GetContrastRatio(palette.Background, palette.SecondaryForeground);

        Assert.True(primaryContrast >= 4.5, $"Expected primary contrast >= 4.5 for '{hex}' (light={isLightTheme}), got {primaryContrast:F2}");
        Assert.True(secondaryContrast >= 4.5, $"Expected secondary contrast >= 4.5 for '{hex}' (light={isLightTheme}), got {secondaryContrast:F2}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FromAccentHex_PreservesDominantHueForEnvironments(bool isLightTheme)
    {
        var prod = ConnectionChromePalette.FromAccentHex("#EF4444", isLightTheme);
        Assert.True(prod.Background.R > prod.Background.G);
        Assert.True(prod.Background.R > prod.Background.B);

        var dev = ConnectionChromePalette.FromAccentHex("#22C55E", isLightTheme);
        Assert.True(dev.Background.G > dev.Background.R);
        Assert.True(dev.Background.G > dev.Background.B);

        var staging = ConnectionChromePalette.FromAccentHex("#F59E0B", isLightTheme);
        Assert.True(staging.Background.R > staging.Background.B);
        Assert.True(staging.Background.G > staging.Background.B);
    }

    [Fact]
    public void TryParseHex_SupportsSixAndEightDigitFormats()
    {
        Assert.True(ConnectionChromePalette.TryParseHex("#EF4444", out var six));
        Assert.Equal(new RgbColor(0xEF, 0x44, 0x44), six);

        Assert.True(ConnectionChromePalette.TryParseHex(" #8022C55E ", out var eight));
        Assert.Equal(new RgbColor(0x22, 0xC5, 0x5E), eight);

        Assert.False(ConnectionChromePalette.TryParseHex("#12345", out _));
        Assert.False(ConnectionChromePalette.TryParseHex("ZZZZZZ", out _));
        Assert.False(ConnectionChromePalette.TryParseHex(null, out _));
    }
}
