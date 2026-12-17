using Avalonia.Media;
using DbSharper.Core.Models;

namespace DbSharper.Theming;

public static class FontHelper
{
    public const string EditorFallbackStack = "Cascadia Code, Consolas, JetBrains Mono, monospace";
    public const string GridFallbackStack = "Cascadia Code, Consolas, Segoe UI, monospace";

    public static IReadOnlyList<string> RecommendedFonts { get; } =
    [
        "Cascadia Code",
        "Consolas",
        "JetBrains Mono",
        "Fira Code",
        "Courier New",
        "Segoe UI"
    ];

    public static IReadOnlyList<string> GetAvailableFontNames(params string?[] ensureIncluded)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var font in FontManager.Current.SystemFonts)
            {
                if (!string.IsNullOrWhiteSpace(font.Name))
                    names.Add(font.Name.Trim());
            }
        }
        catch
        {
            // Ignore if font subsystem is not yet initialized (e.g. design-time or headless)
        }

        names.Add(AppSettings.DefaultEditorFontFamily);
        names.Add(AppSettings.DefaultJsonEditorFontFamily);
        names.Add(AppSettings.DefaultResultGridFontFamily);

        foreach (var item in ensureIncluded)
        {
            if (!string.IsNullOrWhiteSpace(item))
                names.Add(item.Trim());
        }

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static FontFamily BuildFontFamily(string? fontName, string fallbackStack = GridFallbackStack)
    {
        if (string.IsNullOrWhiteSpace(fontName))
            return new FontFamily(fallbackStack);

        var trimmed = fontName.Trim();
        return trimmed.Contains(',')
            ? new FontFamily(trimmed)
            : new FontFamily($"{trimmed}, {fallbackStack}");
    }
}
