using Avalonia.Media;
using Avalonia.Styling;

namespace DbSharper.Theming;

public sealed record ThemePalette(
    string Name,
    ThemeVariant BaseVariant,
    Color AppBg,
    Color SurfaceBg,
    Color SidebarBg,
    Color PanelHeaderBg,
    Color InputBg,
    Color BorderSubtle,
    Color TextPrimary,
    Color TextSecondary,
    Color Accent,
    Color GridHeaderBg,
    Color GridAltRowBg,
    Color GridSelectedBg,
    Color GridDirtyBg,
    Color GridInsertedBg,
    Color GridDeletedBg,
    Color GridNullFg,
    Color EditorBg,
    Color EditorFg,
    Color EditorLineNumberFg,
    Color SqlKeyword,
    Color SqlFunction,
    Color SqlString,
    Color SqlNumber,
    Color SqlComment,
    Color SqlIdentifier,
    Color SqlOperator);
