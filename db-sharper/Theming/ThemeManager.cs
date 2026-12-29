using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace DbSharper.Theming;

public static class ThemeManager
{
    public static IReadOnlyList<ThemePalette> Palettes { get; } =
    [
        new ThemePalette(
            Name: "Dark",
            BaseVariant: ThemeVariant.Dark,
            AppBg: Color.Parse("#121316"),
            SurfaceBg: Color.Parse("#191B20"),
            SidebarBg: Color.Parse("#15171B"),
            PanelHeaderBg: Color.Parse("#1F2229"),
            InputBg: Color.Parse("#101216"),
            BorderSubtle: Color.Parse("#2B2F3A"),
            TextPrimary: Color.Parse("#E6E9EF"),
            TextSecondary: Color.Parse("#949BA8"),
            Accent: Color.Parse("#3B82F6"),
            GridHeaderBg: Color.Parse("#1D2027"),
            GridAltRowBg: Color.Parse("#16181D"),
            GridSelectedBg: Color.Parse("#223452"),
            GridDirtyBg: Color.Parse("#453212"),
            GridInsertedBg: Color.Parse("#133622"),
            GridDeletedBg: Color.Parse("#3F181D"),
            GridNullFg: Color.Parse("#6F7787"),
            EditorBg: Color.Parse("#14161A"),
            EditorFg: Color.Parse("#E6E9EF"),
            EditorLineNumberFg: Color.Parse("#5E6675"),
            SqlKeyword: Color.Parse("#60A5FA"),
            SqlFunction: Color.Parse("#C084FC"),
            SqlString: Color.Parse("#34D399"),
            SqlNumber: Color.Parse("#FBBF24"),
            SqlComment: Color.Parse("#6B7280"),
            SqlIdentifier: Color.Parse("#F472B6"),
            SqlOperator: Color.Parse("#93C5FD")),

        new ThemePalette(
            Name: "Light",
            BaseVariant: ThemeVariant.Light,
            AppBg: Color.Parse("#F3F4F6"),
            SurfaceBg: Color.Parse("#FFFFFF"),
            SidebarBg: Color.Parse("#F8FAFC"),
            PanelHeaderBg: Color.Parse("#EEF2F6"),
            InputBg: Color.Parse("#FFFFFF"),
            BorderSubtle: Color.Parse("#D8DEE6"),
            TextPrimary: Color.Parse("#111827"),
            TextSecondary: Color.Parse("#4B5563"),
            Accent: Color.Parse("#2563EB"),
            GridHeaderBg: Color.Parse("#F1F5F9"),
            GridAltRowBg: Color.Parse("#F9FAFB"),
            GridSelectedBg: Color.Parse("#DBEAFE"),
            GridDirtyBg: Color.Parse("#FEF3C7"),
            GridInsertedBg: Color.Parse("#DCFCE7"),
            GridDeletedBg: Color.Parse("#FEE2E2"),
            GridNullFg: Color.Parse("#9CA3AF"),
            EditorBg: Color.Parse("#FFFFFF"),
            EditorFg: Color.Parse("#111827"),
            EditorLineNumberFg: Color.Parse("#9CA3AF"),
            SqlKeyword: Color.Parse("#1D4ED8"),
            SqlFunction: Color.Parse("#7C3AED"),
            SqlString: Color.Parse("#047857"),
            SqlNumber: Color.Parse("#B45309"),
            SqlComment: Color.Parse("#6B7280"),
            SqlIdentifier: Color.Parse("#BE185D"),
            SqlOperator: Color.Parse("#0369A1")),

        new ThemePalette(
            Name: "Tokyo Night",
            BaseVariant: ThemeVariant.Dark,
            AppBg: Color.Parse("#16161E"),
            SurfaceBg: Color.Parse("#1A1B26"),
            SidebarBg: Color.Parse("#16161E"),
            PanelHeaderBg: Color.Parse("#24283B"),
            InputBg: Color.Parse("#13141C"),
            BorderSubtle: Color.Parse("#292E42"),
            TextPrimary: Color.Parse("#C0CAF5"),
            TextSecondary: Color.Parse("#7AA2F7"),
            Accent: Color.Parse("#7AA2F7"),
            GridHeaderBg: Color.Parse("#1F2335"),
            GridAltRowBg: Color.Parse("#181924"),
            GridSelectedBg: Color.Parse("#283457"),
            GridDirtyBg: Color.Parse("#4A3B18"),
            GridInsertedBg: Color.Parse("#193B2F"),
            GridDeletedBg: Color.Parse("#47202C"),
            GridNullFg: Color.Parse("#565F89"),
            EditorBg: Color.Parse("#1A1B26"),
            EditorFg: Color.Parse("#C0CAF5"),
            EditorLineNumberFg: Color.Parse("#565F89"),
            SqlKeyword: Color.Parse("#BB9AF7"),
            SqlFunction: Color.Parse("#7DCFFF"),
            SqlString: Color.Parse("#9ECE6A"),
            SqlNumber: Color.Parse("#FF9E64"),
            SqlComment: Color.Parse("#565F89"),
            SqlIdentifier: Color.Parse("#F7768E"),
            SqlOperator: Color.Parse("#89DDFF")),

        new ThemePalette(
            Name: "Catppuccin Mocha",
            BaseVariant: ThemeVariant.Dark,
            AppBg: Color.Parse("#11111B"),
            SurfaceBg: Color.Parse("#1E1E2E"),
            SidebarBg: Color.Parse("#181825"),
            PanelHeaderBg: Color.Parse("#252538"),
            InputBg: Color.Parse("#141421"),
            BorderSubtle: Color.Parse("#313244"),
            TextPrimary: Color.Parse("#CDD6F4"),
            TextSecondary: Color.Parse("#A6ADC8"),
            Accent: Color.Parse("#89B4FA"),
            GridHeaderBg: Color.Parse("#232336"),
            GridAltRowBg: Color.Parse("#1B1B2A"),
            GridSelectedBg: Color.Parse("#2D3756"),
            GridDirtyBg: Color.Parse("#4A3C1E"),
            GridInsertedBg: Color.Parse("#1E3E2E"),
            GridDeletedBg: Color.Parse("#48222D"),
            GridNullFg: Color.Parse("#6C7086"),
            EditorBg: Color.Parse("#1E1E2E"),
            EditorFg: Color.Parse("#CDD6F4"),
            EditorLineNumberFg: Color.Parse("#6C7086"),
            SqlKeyword: Color.Parse("#CBA6F7"),
            SqlFunction: Color.Parse("#89B4FA"),
            SqlString: Color.Parse("#A6E3A1"),
            SqlNumber: Color.Parse("#FAB387"),
            SqlComment: Color.Parse("#6C7086"),
            SqlIdentifier: Color.Parse("#F38BA8"),
            SqlOperator: Color.Parse("#94E2D5")),

        new ThemePalette(
            Name: "Gruvbox Dark",
            BaseVariant: ThemeVariant.Dark,
            AppBg: Color.Parse("#1D2021"),
            SurfaceBg: Color.Parse("#282828"),
            SidebarBg: Color.Parse("#212121"),
            PanelHeaderBg: Color.Parse("#32302F"),
            InputBg: Color.Parse("#1B1B1B"),
            BorderSubtle: Color.Parse("#3C3836"),
            TextPrimary: Color.Parse("#EBDBB2"),
            TextSecondary: Color.Parse("#BDAE93"),
            Accent: Color.Parse("#FE8019"),
            GridHeaderBg: Color.Parse("#32302F"),
            GridAltRowBg: Color.Parse("#242424"),
            GridSelectedBg: Color.Parse("#3C4C42"),
            GridDirtyBg: Color.Parse("#534014"),
            GridInsertedBg: Color.Parse("#284223"),
            GridDeletedBg: Color.Parse("#4E221E"),
            GridNullFg: Color.Parse("#928374"),
            EditorBg: Color.Parse("#282828"),
            EditorFg: Color.Parse("#EBDBB2"),
            EditorLineNumberFg: Color.Parse("#7C6F64"),
            SqlKeyword: Color.Parse("#FB4934"),
            SqlFunction: Color.Parse("#FABD2F"),
            SqlString: Color.Parse("#B8BB26"),
            SqlNumber: Color.Parse("#D3869B"),
            SqlComment: Color.Parse("#928374"),
            SqlIdentifier: Color.Parse("#83A598"),
            SqlOperator: Color.Parse("#8EC07C"))
    ];

    public static ThemePalette CurrentPalette { get; private set; } = Palettes[0];

    public static event Action<ThemePalette>? ThemeChanged;

    public static void ApplyTheme(string? name)
    {
        var palette = Palettes.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? Palettes[0];
        CurrentPalette = palette;

        var app = Application.Current;
        if (app is not null)
        {
            app.RequestedThemeVariant = palette.BaseVariant;
            var res = app.Resources;
            SetBrush(res, "AppBgBrush", palette.AppBg);
            SetBrush(res, "SurfaceBgBrush", palette.SurfaceBg);
            SetBrush(res, "SidebarBgBrush", palette.SidebarBg);
            SetBrush(res, "PanelHeaderBgBrush", palette.PanelHeaderBg);
            SetBrush(res, "InputBgBrush", palette.InputBg);
            SetBrush(res, "BorderSubtleBrush", palette.BorderSubtle);
            SetBrush(res, "TextPrimaryBrush", palette.TextPrimary);
            SetBrush(res, "TextSecondaryBrush", palette.TextSecondary);
            SetBrush(res, "AccentBrush", palette.Accent);
            SetBrush(res, "GridHeaderBgBrush", palette.GridHeaderBg);
            SetBrush(res, "GridAltRowBrush", palette.GridAltRowBg);
            SetBrush(res, "GridSelectedBgBrush", palette.GridSelectedBg);
            SetBrush(res, "ConnectionActiveBgBrush",
                palette.BaseVariant == ThemeVariant.Light
                    ? Color.Parse("#14000000")
                    : Color.Parse("#16FFFFFF"));
            SetBrush(res, "GridDirtyBgBrush", palette.GridDirtyBg);
            SetBrush(res, "GridInsertedBgBrush", palette.GridInsertedBg);
            SetBrush(res, "GridDeletedBgBrush", palette.GridDeletedBg);
            SetBrush(res, "GridNullFgBrush", palette.GridNullFg);
            SetBrush(res, "EditorBgBrush", palette.EditorBg);
            SetBrush(res, "EditorFgBrush", palette.EditorFg);

            bool isLight = palette.BaseVariant == ThemeVariant.Light;
            bool isGruvbox = palette.Name.Equals("Gruvbox Dark", StringComparison.OrdinalIgnoreCase);

            var highlight = isGruvbox ? Color.Parse("#83A598") : palette.Accent;
            var paletteSurface = isGruvbox
                ? Color.Parse("#2B2927")
                : palette.SurfaceBg;
            var paletteBorder = isGruvbox
                ? Color.Parse("#4A4540")
                : isLight
                    ? Color.Parse("#CBD5E1")
                    : Color.FromRgb(
                        (byte)Math.Min(255, palette.BorderSubtle.R + 18),
                        (byte)Math.Min(255, palette.BorderSubtle.G + 18),
                        (byte)Math.Min(255, palette.BorderSubtle.B + 18));
            var paletteDivider = isGruvbox ? Color.Parse("#3D3935") : palette.BorderSubtle;
            var statusConnected = isGruvbox
                ? Color.Parse("#B8BB26")
                : isLight
                    ? Color.Parse("#16A34A")
                    : palette.SqlString;

            SetBrush(res, "PaletteScrimBrush", isLight ? Color.Parse("#660F172A") : Color.Parse("#A8000000"));
            SetBrush(res, "PaletteSurfaceBrush", paletteSurface);
            SetBrush(res, "PaletteBorderBrush", paletteBorder);
            SetBrush(res, "PaletteDividerBrush", paletteDivider);
            SetBrush(res, "PaletteScopeActiveBgBrush", Color.FromArgb(isLight ? (byte)0x1F : (byte)0x26, highlight.R, highlight.G, highlight.B));
            SetBrush(res, "PaletteScopeActiveBorderBrush", Color.FromArgb(0x88, highlight.R, highlight.G, highlight.B));
            SetBrush(res, "PaletteScopeActiveFgBrush", highlight);
            SetBrush(res, "PaletteRowHoverBrush", isLight ? Color.Parse("#0A000000") : Color.Parse("#0DFFFFFF"));
            SetBrush(res, "PaletteRowSelectedBrush", isLight ? Color.Parse("#14000000") : Color.Parse("#18FFFFFF"));
            SetBrush(res, "PaletteSelectionBarBrush", highlight);
            SetBrush(res, "PaletteIconBoxBgBrush", isLight ? Color.Parse("#0A000000") : Color.Parse("#12FFFFFF"));
            SetBrush(res, "PaletteIconBoxBorderBrush", isLight ? Color.Parse("#1C000000") : Color.Parse("#22FFFFFF"));
            SetBrush(res, "PaletteKeycapBgBrush", isLight ? Color.Parse("#0A000000") : Color.Parse("#10FFFFFF"));
            SetBrush(res, "PaletteKeycapBorderBrush", isLight ? Color.Parse("#26000000") : Color.Parse("#28FFFFFF"));
            SetBrush(res, "PaletteStatusConnectedBrush", statusConnected);
            SetBrush(res, "PaletteStatusIdleBrush", isLight ? Color.Parse("#9CA3AF") : Color.Parse("#7C7A76"));
        }

        ThemeChanged?.Invoke(palette);
    }

    private static void SetBrush(Avalonia.Controls.IResourceDictionary res, string key, Color color)
    {
        res[key] = new SolidColorBrush(color);
    }
}
