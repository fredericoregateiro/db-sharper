using System.Text.Json.Serialization;
using DbSharper.Core.Transfer;

namespace DbSharper.Core.Models;

public sealed class WorkspaceSession
{
    public string? ActiveConnectionId { get; set; }
    public int ActiveTabIndex { get; set; }
    public List<SavedTabState> Tabs { get; set; } = [];
    public Dictionary<string, string> LastDatabasesByConnection { get; set; } = [];
    public Dictionary<string, DatabaseTabWorkspace> Workspaces { get; set; } = [];
    public Dictionary<string, string> ConnectionFolderNames { get; set; } = [];
    public List<string> CollapsedConnectionGroupIds { get; set; } = [];
}

public sealed class DatabaseTabWorkspace
{
    public string? ConnectionId { get; set; }
    public string DatabaseName { get; set; } = string.Empty;
    public int ActiveTabIndex { get; set; }
    public List<SavedTabState> Tabs { get; set; } = [];
}

public sealed class SavedTabState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Query 1";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sql { get; set; }

    public string? RelativeFilePath { get; set; }
    public string? ConnectionId { get; set; }
    public string? DatabaseName { get; set; }
    public string? BrowseSchema { get; set; }
    public string? BrowseTable { get; set; }
    public int RowLimit { get; set; } = 500;
    public ResultViewMode ResultViewMode { get; set; } = ResultViewMode.Table;
}

public sealed class AppSettings
{
    public const string DefaultThemeName = "Dark";
    public const string DefaultEditorFontFamily = "Cascadia Code";
    public const double DefaultEditorFontSize = 13.5;
    public const string DefaultJsonEditorFontFamily = "Cascadia Code";
    public const double DefaultJsonEditorFontSize = 12.5;
    public const string DefaultResultGridFontFamily = "Cascadia Code";
    public const double DefaultResultGridFontSize = 12.5;
    public const string DefaultCsvSeparator = ",";
    public const CsvEncoding DefaultCsvEncoding = CsvEncoding.Utf8;
    public const bool DefaultCsvQuoteTextColumns = false;
    public const bool DefaultQuoteAutocompleteIdentifiers = true;
    public const double MinFontSize = 8;
    public const double MaxFontSize = 36;

    public string ThemeName { get; set; } = DefaultThemeName;
    public string EditorFontFamily { get; set; } = DefaultEditorFontFamily;
    public double EditorFontSize { get; set; } = DefaultEditorFontSize;
    public string JsonEditorFontFamily { get; set; } = DefaultJsonEditorFontFamily;
    public double JsonEditorFontSize { get; set; } = DefaultJsonEditorFontSize;
    public string ResultGridFontFamily { get; set; } = DefaultResultGridFontFamily;
    public double ResultGridFontSize { get; set; } = DefaultResultGridFontSize;
    public string CsvSeparator { get; set; } = DefaultCsvSeparator;
    public CsvEncoding CsvEncoding { get; set; } = DefaultCsvEncoding;
    public bool CsvQuoteTextColumns { get; set; } = DefaultCsvQuoteTextColumns;
    public bool QuoteAutocompleteIdentifiers { get; set; } = DefaultQuoteAutocompleteIdentifiers;
    public int DefaultRowLimit { get; set; } = 500;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 860;
    public bool ShowHistoryDrawer { get; set; }
    public string? ScriptsDirectory { get; set; }
    public string? DefaultBackupDirectory { get; set; }
    public bool UseLowMemoryRenderer { get; set; }
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
    public CliToolsConfig CliTools { get; set; } = new();

    public AppSettings Normalize()
    {
        if (string.IsNullOrWhiteSpace(ThemeName))
            ThemeName = DefaultThemeName;

        EditorFontFamily = string.IsNullOrWhiteSpace(EditorFontFamily)
            ? DefaultEditorFontFamily
            : EditorFontFamily.Trim();
        EditorFontSize = NormalizeFontSize(EditorFontSize, DefaultEditorFontSize);

        JsonEditorFontFamily = string.IsNullOrWhiteSpace(JsonEditorFontFamily)
            ? DefaultJsonEditorFontFamily
            : JsonEditorFontFamily.Trim();
        JsonEditorFontSize = NormalizeFontSize(JsonEditorFontSize, DefaultJsonEditorFontSize);

        ResultGridFontFamily = string.IsNullOrWhiteSpace(ResultGridFontFamily)
            ? DefaultResultGridFontFamily
            : ResultGridFontFamily.Trim();
        ResultGridFontSize = NormalizeFontSize(ResultGridFontSize, DefaultResultGridFontSize);

        CsvSeparator = NormalizeCsvSeparator(CsvSeparator);
        if (!Enum.IsDefined(CsvEncoding))
            CsvEncoding = DefaultCsvEncoding;

        if (DefaultRowLimit <= 0)
            DefaultRowLimit = 500;

        ScriptsDirectory = string.IsNullOrWhiteSpace(ScriptsDirectory)
            ? null
            : ScriptsDirectory.Trim();

        DefaultBackupDirectory = string.IsNullOrWhiteSpace(DefaultBackupDirectory)
            ? null
            : DefaultBackupDirectory.Trim();

        SkippedUpdateVersion = string.IsNullOrWhiteSpace(SkippedUpdateVersion)
            ? null
            : SkippedUpdateVersion.Trim();

        CliTools = (CliTools ?? new CliToolsConfig()).Normalize();

        return this;
    }

    public static string NormalizeCsvSeparator(string? separator)
    {
        if (string.IsNullOrEmpty(separator))
            return DefaultCsvSeparator;

        char ch = separator[0];
        if (ch is '"' or '\r' or '\n')
            return DefaultCsvSeparator;

        return ch.ToString();
    }

    private static double NormalizeFontSize(double size, double fallback)
    {
        if (double.IsNaN(size) || double.IsInfinity(size) || size <= 0)
            return fallback;
        return Math.Round(Math.Clamp(size, MinFontSize, MaxFontSize), 1);
    }
}
