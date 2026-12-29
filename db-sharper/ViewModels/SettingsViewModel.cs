using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Platform;
using DbSharper.Core.Transfer;
using DbSharper.Core.Updates;
using DbSharper.Theming;

namespace DbSharper.ViewModels;

public enum SettingsCategory
{
    Appearance,
    Editor,
    JsonEditor,
    ResultsGrid,
    CsvExport,
    Scripts,
    BackupTools,
    Connections,
    Updates
}

public partial class CliToolEntryViewModel : ObservableObject
{
    private readonly Action<string, string?> _onPathUpdated;
    private readonly Func<string, Task<string?>> _browseAsync;
    private bool _isSyncing;

    public string ToolKey { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    public partial string CustomPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsAvailable { get; set; }

    [ObservableProperty]
    public partial string ResolvedPathText { get; set; } = "Not detected";

    [ObservableProperty]
    public partial string VersionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusBadge { get; set; } = "Not Found";

    public bool HasVersionText => !string.IsNullOrWhiteSpace(VersionText);
    public bool HasCustomPath => !string.IsNullOrWhiteSpace(CustomPath);

    public CliToolEntryViewModel(
        string toolKey,
        string displayName,
        Action<string, string?> onPathUpdated,
        Func<string, Task<string?>> browseAsync)
    {
        ToolKey = toolKey;
        DisplayName = displayName;
        _onPathUpdated = onPathUpdated;
        _browseAsync = browseAsync;
    }

    partial void OnCustomPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasCustomPath));
        if (!_isSyncing)
            _onPathUpdated(ToolKey, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    partial void OnVersionTextChanged(string value) => OnPropertyChanged(nameof(HasVersionText));

    public void UpdateStatus(CliToolStatus status, string? configuredCustomPath)
    {
        _isSyncing = true;
        try
        {
            CustomPath = configuredCustomPath ?? string.Empty;
        }
        finally
        {
            _isSyncing = false;
        }

        IsAvailable = status.IsAvailable;
        StatusBadge = status.IsAvailable ? (status.IsCustomPath ? "Custom" : "Detected") : "Not Found";
        ResolvedPathText = status.ResolvedPath ?? "Not found on PATH or standard install folders";
        VersionText = status.Version ?? string.Empty;
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var picked = await _browseAsync(DisplayName);
        if (!string.IsNullOrWhiteSpace(picked))
            CustomPath = picked;
    }

    [RelayCommand]
    private void ResetToAuto()
    {
        CustomPath = string.Empty;
    }
}

public sealed record CsvSeparatorOption(string Label, string? Value, bool IsCustom = false)
{
    public override string ToString() => Label;
}

public sealed record CsvEncodingOption(string Label, CsvEncoding Value, string ShortLabel)
{
    public override string ToString() => Label;
}

public partial class ThemeOptionViewModel : ObservableObject
{
    public string Name { get; }
    public bool IsDark { get; }
    public string VariantBadge => IsDark ? "Dark" : "Light";

    public IBrush AppBgBrush { get; }
    public IBrush SurfaceBgBrush { get; }
    public IBrush BorderBrush { get; }
    public IBrush AccentBrush { get; }
    public IBrush TextPrimaryBrush { get; }
    public IBrush KeywordBrush { get; }
    public IBrush StringBrush { get; }
    public IBrush FunctionBrush { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public ThemeOptionViewModel(ThemePalette palette, bool isSelected)
    {
        Name = palette.Name;
        IsDark = palette.BaseVariant == ThemeVariant.Dark;
        IsSelected = isSelected;

        AppBgBrush = new SolidColorBrush(palette.AppBg);
        SurfaceBgBrush = new SolidColorBrush(palette.SurfaceBg);
        BorderBrush = new SolidColorBrush(palette.BorderSubtle);
        AccentBrush = new SolidColorBrush(palette.Accent);
        TextPrimaryBrush = new SolidColorBrush(palette.TextPrimary);
        KeywordBrush = new SolidColorBrush(palette.SqlKeyword);
        StringBrush = new SolidColorBrush(palette.SqlString);
        FunctionBrush = new SolidColorBrush(palette.SqlFunction);
    }
}

public partial class SettingsViewModel : ObservableObject, IDisposable
{
    public const string AllGroupsFilterId = "__ALL__";
    public const string UngroupedFilterId = "__UNGROUPED__";

    private readonly MainWindowViewModel _main;
    private bool _isSyncingGroupOptions;
    private bool _isSyncingCsvOptions;
    private bool _fontsLoaded;
    private bool _cliToolsDetected;
    private bool _isDetectingCliTools;
    private IReadOnlyList<string> _availableFontFamilies = [];

    private static readonly QueryResult SampleCsvPreviewResult = new()
    {
        Columns =
        [
            new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
            new QueryColumn { Name = "customer_name", DataTypeName = "VARCHAR(120)", Ordinal = 1 },
            new QueryColumn { Name = "city", DataTypeName = "TEXT", Ordinal = 2 },
            new QueryColumn { Name = "notes", DataTypeName = "TEXT", Ordinal = 3 },
            new QueryColumn { Name = "total_amount", DataTypeName = "DECIMAL(10,2)", Ordinal = 4 }
        ],
        Rows =
        [
            [1042, "Ada Lovelace", "São Paulo", "VIP, priority; \"fast\"", 249.50m],
            [1043, "Grace Hopper", "Lisboa", string.Empty, 120.00m],
            [1044, "Alan Turing", "London", null, 85.25m]
        ]
    };

    [ObservableProperty]
    public partial SettingsCategory SelectedCategory { get; set; } = SettingsCategory.Appearance;

    [ObservableProperty]
    public partial string ConnectionFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ConnectionGroupOption? SelectedGroupFilter { get; set; }

    [ObservableProperty]
    public partial string ConnectionStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsConnectionStatusError { get; set; }

    [ObservableProperty]
    public partial CsvSeparatorOption? SelectedCsvSeparatorOption { get; set; }

    [ObservableProperty]
    public partial string CustomCsvSeparatorText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CsvSeparatorValidationMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CsvEncodingOption? SelectedCsvEncodingOption { get; set; }

    [ObservableProperty]
    public partial string ScriptsDirectoryStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsScriptsDirectoryStatusError { get; set; }

    [ObservableProperty]
    public partial bool IsWindowsFileAssociationRegistered { get; set; }

    [ObservableProperty]
    public partial bool CanRegisterWindowsFileAssociations { get; set; }

    [ObservableProperty]
    public partial string FileAssociationExecutableSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FileAssociationStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsFileAssociationStatusError { get; set; }

    public bool IsWindowsPlatform => OperatingSystem.IsWindows();
    public bool HasFileAssociationStatus => !string.IsNullOrWhiteSpace(FileAssociationStatusMessage);
    public string FileAssociationBadgeText => IsWindowsFileAssociationRegistered ? "Registered" : "Not Registered";

    public bool IsAppearanceSelected => SelectedCategory == SettingsCategory.Appearance;
    public bool IsEditorSelected => SelectedCategory == SettingsCategory.Editor;
    public bool IsJsonEditorSelected => SelectedCategory == SettingsCategory.JsonEditor;
    public bool IsResultsGridSelected => SelectedCategory == SettingsCategory.ResultsGrid;
    public bool IsCsvExportSelected => SelectedCategory == SettingsCategory.CsvExport;
    public bool IsScriptsSelected => SelectedCategory == SettingsCategory.Scripts;
    public bool IsBackupToolsSelected => SelectedCategory == SettingsCategory.BackupTools;
    public bool IsConnectionsSelected => SelectedCategory == SettingsCategory.Connections;
    public bool IsUpdatesSelected => SelectedCategory == SettingsCategory.Updates;

    public string CurrentAppVersionDisplay => _main.CurrentAppVersionDisplay;
    public string CurrentPlatformLabel => _main.CurrentPlatformLabel;
    public string GitHubReleasesUrl => _main.GitHubReleasesUrl;

    public bool CheckForUpdatesOnStartup
    {
        get => _main.CheckForUpdatesOnStartup;
        set
        {
            if (_main.CheckForUpdatesOnStartup != value)
                _main.CheckForUpdatesOnStartup = value;
        }
    }

    public bool IsCheckingForUpdates => _main.IsCheckingForUpdates;
    public bool HasAvailableUpdate => _main.HasAvailableUpdate;
    public string AvailableUpdateLabel => _main.AvailableUpdate?.LatestRelease is { } rel
        ? $"View & Update ({rel.Version.ToDisplayString()})"
        : "View & Update";
    public string LastUpdateStatusMessage => _main.LastUpdateStatusMessage;
    public bool HasLastUpdateStatus => _main.HasLastUpdateStatus;
    public bool IsUpdateStatusError => _main.IsUpdateStatusError;
    public string? SkippedUpdateVersion => _main.SkippedUpdateVersion;
    public bool HasSkippedUpdateVersion => _main.HasSkippedUpdateVersion;
    public string SkippedUpdateLabel => $"Skipped version: {SkippedUpdateVersion}";

    public string EffectiveBackupDirectory => _main.EffectiveBackupDirectory;
    public bool IsCustomBackupDirectory => _main.IsCustomBackupDirectory;
    public string BackupDirectoryBadge => IsCustomBackupDirectory ? "Custom" : "Default";
    public ObservableCollection<CliToolEntryViewModel> CliToolsList { get; } = [];

    public string EffectiveScriptsDirectory => _main.EffectiveScriptsDirectory;
    public string DefaultScriptsDirectory => _main.Storage.DefaultScriptsDirectory;
    public bool IsCustomScriptsDirectory => _main.IsCustomScriptsDirectory;
    public string ScriptsDirectoryBadge => IsCustomScriptsDirectory ? "Custom" : "Default";
    public bool HasScriptsDirectoryStatus => !string.IsNullOrWhiteSpace(ScriptsDirectoryStatusMessage);

    public bool IsCustomCsvSeparator => SelectedCsvSeparatorOption?.IsCustom == true;
    public bool HasCsvSeparatorValidationMessage => !string.IsNullOrWhiteSpace(CsvSeparatorValidationMessage);

    public IReadOnlyList<CsvSeparatorOption> CsvSeparatorOptions { get; } =
    [
        new("Comma (,)", ","),
        new("Semicolon (;)", ";"),
        new("Tab (\\t)", "\t"),
        new("Pipe (|)", "|"),
        new("Custom...", null, IsCustom: true)
    ];

    public IReadOnlyList<CsvEncodingOption> CsvEncodingOptions { get; } =
    [
        new("UTF-8 (no BOM)", CsvEncoding.Utf8, "UTF-8"),
        new("UTF-8 with BOM (Excel compatible)", CsvEncoding.Utf8Bom, "UTF-8 BOM"),
        new("ISO-8859-1 (Latin-1)", CsvEncoding.Iso88591, "ISO-8859-1"),
        new("Windows-1252 (ANSI / Western European)", CsvEncoding.Windows1252, "Windows-1252"),
        new("UTF-16 LE", CsvEncoding.Utf16Le, "UTF-16 LE")
    ];

    public ObservableCollection<ThemeOptionViewModel> Themes { get; } = [];
    public ObservableCollection<ConnectionGroupItemViewModel> Groups => _main.ConnectionGroups;
    public ObservableCollection<ConnectionGroupOption> GroupFilterOptions { get; } = [];
    public ObservableCollection<ConnectionGroupOption> AssignableGroupOptions { get; } = [];
    public ObservableCollection<ConnectionItemViewModel> FilteredConnections { get; } = [];

    public IReadOnlyList<string> AvailableFontFamilies => _availableFontFamilies;
    public IReadOnlyList<string> RecommendedFonts => FontHelper.RecommendedFonts;

    public bool UseLowMemoryRenderer
    {
        get => _main.UseLowMemoryRenderer;
        set
        {
            if (_main.UseLowMemoryRenderer != value)
                _main.UseLowMemoryRenderer = value;
        }
    }

    public double MinFontSize => AppSettings.MinFontSize;
    public double MaxFontSize => AppSettings.MaxFontSize;
    public decimal MinFontSizeDecimal => (decimal)AppSettings.MinFontSize;
    public decimal MaxFontSizeDecimal => (decimal)AppSettings.MaxFontSize;

    public string EditorFontFamilyName
    {
        get => _main.EditorFontFamilyName;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(_main.EditorFontFamilyName, value, StringComparison.Ordinal))
            {
                _main.EditorFontFamilyName = value.Trim();
            }
        }
    }

    public double EditorFontSize
    {
        get => _main.EditorFontSize;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, AppSettings.MinFontSize, AppSettings.MaxFontSize), 1);
            if (Math.Abs(_main.EditorFontSize - clamped) > 0.001)
            {
                _main.EditorFontSize = clamped;
            }
        }
    }

    public decimal? EditorFontSizeDecimal
    {
        get => (decimal)EditorFontSize;
        set
        {
            if (value.HasValue)
                EditorFontSize = (double)value.Value;
        }
    }

    public FontFamily EditorPreviewFontFamily => _main.EditorFontFamily;

    public bool QuoteAutocompleteIdentifiers
    {
        get => _main.QuoteAutocompleteIdentifiers;
        set
        {
            if (_main.QuoteAutocompleteIdentifiers != value)
                _main.QuoteAutocompleteIdentifiers = value;
        }
    }

    public string JsonEditorFontFamilyName
    {
        get => _main.JsonEditorFontFamilyName;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(_main.JsonEditorFontFamilyName, value, StringComparison.Ordinal))
            {
                _main.JsonEditorFontFamilyName = value.Trim();
            }
        }
    }

    public double JsonEditorFontSize
    {
        get => _main.JsonEditorFontSize;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, AppSettings.MinFontSize, AppSettings.MaxFontSize), 1);
            if (Math.Abs(_main.JsonEditorFontSize - clamped) > 0.001)
            {
                _main.JsonEditorFontSize = clamped;
            }
        }
    }

    public decimal? JsonEditorFontSizeDecimal
    {
        get => (decimal)JsonEditorFontSize;
        set
        {
            if (value.HasValue)
                JsonEditorFontSize = (double)value.Value;
        }
    }

    public FontFamily JsonEditorPreviewFontFamily => _main.JsonEditorFontFamily;

    public bool CsvQuoteTextColumns
    {
        get => _main.CsvQuoteTextColumns;
        set
        {
            if (_main.CsvQuoteTextColumns != value)
                _main.CsvQuoteTextColumns = value;
        }
    }

    public string LiveCsvPreview
    {
        get
        {
            using var sw = new StringWriter();
            DataExporter.ExportCsv(SampleCsvPreviewResult, sw, _main.CsvExportOptions);
            return sw.ToString().TrimEnd('\r', '\n');
        }
    }

    public string LiveCsvPreviewSummary
    {
        get
        {
            var encodingShort = CsvEncodingOptions.FirstOrDefault(e => e.Value == _main.CsvEncoding)?.ShortLabel
                ?? _main.CsvEncoding.ToString();
            var sep = _main.CsvExportOptions.EffectiveSeparator;
            var sepLabel = sep == "\t" ? "Tab (\\t)" : $"'{sep}'";
            var quoting = _main.CsvQuoteTextColumns ? "Text quoted" : "Minimal quotes";
            return $"{encodingShort} · Separator: {sepLabel} · {quoting}";
        }
    }

    public string ResultGridFontFamilyName
    {
        get => _main.ResultGridFontFamilyName;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(_main.ResultGridFontFamilyName, value, StringComparison.Ordinal))
            {
                _main.ResultGridFontFamilyName = value.Trim();
            }
        }
    }

    public double ResultGridFontSize
    {
        get => _main.ResultGridFontSize;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, AppSettings.MinFontSize, AppSettings.MaxFontSize), 1);
            if (Math.Abs(_main.ResultGridFontSize - clamped) > 0.001)
            {
                _main.ResultGridFontSize = clamped;
            }
        }
    }

    public decimal? ResultGridFontSizeDecimal
    {
        get => (decimal)ResultGridFontSize;
        set
        {
            if (value.HasValue)
                ResultGridFontSize = (double)value.Value;
        }
    }

    public FontFamily ResultGridPreviewFontFamily => _main.ResultGridFontFamily;
    public double ResultGridPreviewRowHeight => Math.Max(22, Math.Ceiling(ResultGridFontSize * 1.65 + 5));
    public double ResultGridPreviewHeaderFontSize => Math.Max(9.5, ResultGridFontSize - 0.5);

    public int TotalConnectionsCount => _main.Connections.Count;
    public string ConnectionsNavLabel => $"Connections ({TotalConnectionsCount})";
    public bool HasAnyGroups => _main.ConnectionGroups.Count > 0;
    public bool HasMultipleGroups => _main.ConnectionGroups.Count > 1;
    public bool HasAnyConnections => _main.Connections.Count > 0;
    public bool HasMultipleConnections => _main.Connections.Count > 1;
    public bool IsGroupFilterActive => SelectedGroupFilter is not null && SelectedGroupFilter.Id != AllGroupsFilterId;
    public bool IsConnectionFilterActive => !string.IsNullOrWhiteSpace(ConnectionFilter) || IsGroupFilterActive;
    public bool IsConnectionReorderEnabled => HasMultipleConnections && !IsConnectionFilterActive;
    public bool ShowReorderDisabledHint => HasMultipleConnections && IsConnectionFilterActive;
    public bool HasFilteredConnections => FilteredConnections.Count > 0;
    public bool ShowNoFilterMatches => HasAnyConnections && !HasFilteredConnections;
    public bool HasConnectionStatus => !string.IsNullOrWhiteSpace(ConnectionStatusMessage);

    public string SamplePreviewSql { get; } =
        """
        -- SQL Editor Font Preview
        SELECT
            c.id,
            c.full_name,
            COUNT(o.id) AS order_count,
            COALESCE(SUM(o.total_amount), 0) AS total_spent
        FROM customers c
        LEFT JOIN orders o ON o.customer_id = c.id
        WHERE c.country = 'US'
        GROUP BY c.id, c.full_name
        ORDER BY total_spent DESC
        LIMIT 50;
        """;

    public string SamplePreviewJson { get; } =
        """
        [
          {
            "id": 1042,
            "customer_name": "Ada Lovelace",
            "city": "São Paulo",
            "active": true,
            "total_amount": 249.5,
            "notes": null,
            "tags": ["vip", "priority"]
          }
        ]
        """;

    public SettingsViewModel(MainWindowViewModel main)
    {
        _main = main;
        _availableFontFamilies = BuildInitialFontList();

        foreach (var palette in ThemeManager.Palettes)
        {
            Themes.Add(new ThemeOptionViewModel(
                palette,
                palette.Name.Equals(_main.SelectedThemeName, StringComparison.OrdinalIgnoreCase)));
        }

        _main.PropertyChanged += OnMainPropertyChanged;
        _main.Connections.CollectionChanged += OnMainConnectionsChanged;
        _main.ConnectionGroups.CollectionChanged += OnMainConnectionGroupsChanged;

        SyncCsvControlsFromMain();
        RebuildGroupOptions();
        RebuildFilteredConnections();
        InitializeCliTools();
        RefreshWindowsFileAssociationState();
    }

    public void Dispose()
    {
        _main.PropertyChanged -= OnMainPropertyChanged;
        _main.Connections.CollectionChanged -= OnMainConnectionsChanged;
        _main.ConnectionGroups.CollectionChanged -= OnMainConnectionGroupsChanged;
    }

    partial void OnSelectedCategoryChanged(SettingsCategory value)
    {
        OnPropertyChanged(nameof(IsAppearanceSelected));
        OnPropertyChanged(nameof(IsEditorSelected));
        OnPropertyChanged(nameof(IsJsonEditorSelected));
        OnPropertyChanged(nameof(IsResultsGridSelected));
        OnPropertyChanged(nameof(IsCsvExportSelected));
        OnPropertyChanged(nameof(IsScriptsSelected));
        OnPropertyChanged(nameof(IsBackupToolsSelected));
        OnPropertyChanged(nameof(IsConnectionsSelected));
        OnPropertyChanged(nameof(IsUpdatesSelected));

        if (value is SettingsCategory.Editor or SettingsCategory.JsonEditor or SettingsCategory.ResultsGrid)
            EnsureSystemFontsLoaded();
        else if (value == SettingsCategory.BackupTools && !_cliToolsDetected)
            _ = RefreshCliToolStatusesAsync();
    }

    partial void OnScriptsDirectoryStatusMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasScriptsDirectoryStatus));

    partial void OnConnectionFilterChanged(string value)
    {
        RebuildFilteredConnections();
        OnPropertyChanged(nameof(IsConnectionFilterActive));
        OnPropertyChanged(nameof(IsConnectionReorderEnabled));
        OnPropertyChanged(nameof(ShowReorderDisabledHint));
    }

    partial void OnSelectedGroupFilterChanged(ConnectionGroupOption? value)
    {
        if (_isSyncingGroupOptions)
            return;

        RebuildFilteredConnections();
        OnPropertyChanged(nameof(IsGroupFilterActive));
        OnPropertyChanged(nameof(IsConnectionFilterActive));
        OnPropertyChanged(nameof(IsConnectionReorderEnabled));
        OnPropertyChanged(nameof(ShowReorderDisabledHint));
    }

    partial void OnConnectionStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasConnectionStatus));

    partial void OnCsvSeparatorValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasCsvSeparatorValidationMessage));

    partial void OnSelectedCsvSeparatorOptionChanged(CsvSeparatorOption? value)
    {
        OnPropertyChanged(nameof(IsCustomCsvSeparator));
        if (_isSyncingCsvOptions || value is null)
            return;

        if (value.IsCustom)
        {
            if (string.IsNullOrEmpty(CustomCsvSeparatorText))
            {
                var current = _main.CsvSeparator;
                CustomCsvSeparatorText = CsvSeparatorOptions.Any(o => !o.IsCustom && o.Value == current)
                    ? string.Empty
                    : current;
            }
            else
            {
                ApplyCustomSeparatorText(CustomCsvSeparatorText);
            }
            return;
        }

        CsvSeparatorValidationMessage = string.Empty;
        if (!string.IsNullOrEmpty(value.Value) && !string.Equals(_main.CsvSeparator, value.Value, StringComparison.Ordinal))
        {
            _main.CsvSeparator = value.Value;
        }
    }

    partial void OnCustomCsvSeparatorTextChanged(string value)
    {
        if (_isSyncingCsvOptions || !IsCustomCsvSeparator)
            return;

        ApplyCustomSeparatorText(value);
    }

    partial void OnSelectedCsvEncodingOptionChanged(CsvEncodingOption? value)
    {
        if (_isSyncingCsvOptions || value is null)
            return;

        if (_main.CsvEncoding != value.Value)
            _main.CsvEncoding = value.Value;
    }

    [RelayCommand]
    private void SelectAppearance() => SelectedCategory = SettingsCategory.Appearance;

    [RelayCommand]
    private void SelectEditor() => SelectedCategory = SettingsCategory.Editor;

    [RelayCommand]
    private void SelectJsonEditor() => SelectedCategory = SettingsCategory.JsonEditor;

    [RelayCommand]
    private void SelectResultsGrid() => SelectedCategory = SettingsCategory.ResultsGrid;

    [RelayCommand]
    private void SelectCsvExport() => SelectedCategory = SettingsCategory.CsvExport;

    [RelayCommand]
    private void SelectScripts() => SelectedCategory = SettingsCategory.Scripts;

    [RelayCommand]
    private void SelectBackupTools() => SelectedCategory = SettingsCategory.BackupTools;

    [RelayCommand]
    private void SelectConnections() => SelectedCategory = SettingsCategory.Connections;

    [RelayCommand]
    private void SelectUpdates() => SelectedCategory = SettingsCategory.Updates;

    [RelayCommand]
    private Task CheckForUpdatesAsync() => _main.CheckForUpdatesManuallyAsync();

    [RelayCommand]
    private Task OpenUpdateDialogAsync() => _main.OpenUpdateDialogAsync();

    [RelayCommand]
    private void ClearSkippedUpdate() => _main.ClearSkippedUpdateVersion();

    [RelayCommand]
    private void OpenGitHubReleases() => UpdateInstallerLauncher.OpenUrlInBrowser(_main.GitHubReleasesUrl);

    [RelayCommand]
    private Task RedetectCliToolsAsync() => RefreshCliToolStatusesAsync();

    [RelayCommand]
    private async Task ChooseBackupDirectoryAsync()
    {
        if (_main.PickFolderAsync is null)
            return;

        var picked = await _main.PickFolderAsync("Select Default Backup Folder");
        if (!string.IsNullOrWhiteSpace(picked))
            _main.DefaultBackupDirectory = picked;
    }

    [RelayCommand]
    private void OpenBackupDirectory()
    {
        var dir = EffectiveBackupDirectory;
        Directory.CreateDirectory(dir);
        _main.OpenPathInExplorer?.Invoke(dir, false);
    }

    [RelayCommand]
    private void ResetBackupDirectory() => _main.DefaultBackupDirectory = null;

    [RelayCommand]
    private void SelectTheme(ThemeOptionViewModel? option)
    {
        if (option is null)
            return;
        _main.SelectedThemeName = option.Name;
    }

    [RelayCommand]
    private void ResetAppearanceDefaults()
    {
        _main.SelectedThemeName = AppSettings.DefaultThemeName;
        _main.UseLowMemoryRenderer = false;
    }

    [RelayCommand]
    private void SelectEditorPresetFont(string? fontName)
    {
        if (!string.IsNullOrWhiteSpace(fontName))
            EditorFontFamilyName = fontName;
    }

    [RelayCommand]
    private void ResetEditorDefaults()
    {
        EditorFontFamilyName = AppSettings.DefaultEditorFontFamily;
        EditorFontSize = AppSettings.DefaultEditorFontSize;
        QuoteAutocompleteIdentifiers = AppSettings.DefaultQuoteAutocompleteIdentifiers;
    }

    [RelayCommand]
    private void SelectJsonEditorPresetFont(string? fontName)
    {
        if (!string.IsNullOrWhiteSpace(fontName))
            JsonEditorFontFamilyName = fontName;
    }

    [RelayCommand]
    private void ResetJsonEditorDefaults()
    {
        JsonEditorFontFamilyName = AppSettings.DefaultJsonEditorFontFamily;
        JsonEditorFontSize = AppSettings.DefaultJsonEditorFontSize;
    }

    [RelayCommand]
    private void SelectResultGridPresetFont(string? fontName)
    {
        if (!string.IsNullOrWhiteSpace(fontName))
            ResultGridFontFamilyName = fontName;
    }

    [RelayCommand]
    private void ResetResultGridDefaults()
    {
        ResultGridFontFamilyName = AppSettings.DefaultResultGridFontFamily;
        ResultGridFontSize = AppSettings.DefaultResultGridFontSize;
    }

    [RelayCommand]
    private void ResetCsvExportDefaults()
    {
        CsvSeparatorValidationMessage = string.Empty;
        _main.CsvSeparator = AppSettings.DefaultCsvSeparator;
        _main.CsvEncoding = AppSettings.DefaultCsvEncoding;
        _main.CsvQuoteTextColumns = AppSettings.DefaultCsvQuoteTextColumns;
        SyncCsvControlsFromMain();
    }

    [RelayCommand]
    private async Task ChooseScriptsDirectoryAsync()
    {
        if (_main.PickFolderAsync is null)
            return;

        var picked = await _main.PickFolderAsync("Select Scripts Folder");
        if (string.IsNullOrWhiteSpace(picked))
            return;

        var (success, message) = _main.ChangeScriptsDirectory(picked);
        IsScriptsDirectoryStatusError = !success;
        ScriptsDirectoryStatusMessage = message;
    }

    [RelayCommand]
    private void OpenScriptsDirectory()
    {
        var dir = EffectiveScriptsDirectory;
        Directory.CreateDirectory(dir);
        _main.OpenPathInExplorer?.Invoke(dir, false);
    }

    [RelayCommand]
    private void ResetScriptsDirectory()
    {
        var (success, message) = _main.ChangeScriptsDirectory(null);
        IsScriptsDirectoryStatusError = !success;
        ScriptsDirectoryStatusMessage = message;
    }

    [RelayCommand]
    private void ClearScriptsDirectoryStatus()
    {
        ScriptsDirectoryStatusMessage = string.Empty;
        IsScriptsDirectoryStatusError = false;
    }

    [RelayCommand]
    private async Task NewConnectionAsync()
    {
        await _main.NewConnectionCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task NewGroupAsync()
    {
        var created = await _main.NewConnectionGroupAsync();
        if (created is not null)
        {
            RebuildGroupOptions();
            RebuildFilteredConnections();
            IsConnectionStatusError = false;
            ConnectionStatusMessage = $"Created group '{created.Name}'.";
        }
    }

    [RelayCommand]
    private async Task RenameGroupAsync(ConnectionGroupItemViewModel? group)
    {
        if (group is null)
            return;

        if (await _main.RenameConnectionGroupAsync(group))
        {
            RebuildGroupOptions();
            RebuildFilteredConnections();
            IsConnectionStatusError = false;
            ConnectionStatusMessage = $"Renamed group to '{group.Name}'.";
        }
    }

    [RelayCommand]
    private void MoveGroupUp(ConnectionGroupItemViewModel? group) => _main.MoveConnectionGroupUp(group);

    [RelayCommand]
    private void MoveGroupDown(ConnectionGroupItemViewModel? group) => _main.MoveConnectionGroupDown(group);

    [RelayCommand]
    private void RequestDeleteGroup(ConnectionGroupItemViewModel? group)
    {
        if (group is null)
            return;

        if (!group.CanDelete)
        {
            IsConnectionStatusError = true;
            ConnectionStatusMessage = group.DeleteTooltip;
            return;
        }

        foreach (var g in _main.ConnectionGroups)
            g.IsPendingDelete = ReferenceEquals(g, group);
    }

    [RelayCommand]
    private void CancelDeleteGroup(ConnectionGroupItemViewModel? group)
    {
        if (group is not null)
            group.IsPendingDelete = false;
    }

    [RelayCommand]
    private void ConfirmDeleteGroup(ConnectionGroupItemViewModel? group)
    {
        if (group is null)
            return;

        group.IsPendingDelete = false;
        var (success, message) = _main.TryDeleteConnectionGroup(group);
        IsConnectionStatusError = !success;
        ConnectionStatusMessage = message;
        if (success)
        {
            RebuildGroupOptions();
            RebuildFilteredConnections();
        }
    }

    public void AssignConnectionToGroup(ConnectionItemViewModel? item, string? groupId)
    {
        if (item is null)
            return;

        _main.AssignConnectionToGroup(item, groupId);
        SyncConnectionSelectedGroupOptions();
        RebuildFilteredConnections();
        IsConnectionStatusError = false;
        ConnectionStatusMessage = _main.GlobalStatus;
    }

    [RelayCommand]
    private async Task EditConnectionAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;
        await _main.EditConnectionCommand.ExecuteAsync(item);
    }

    [RelayCommand]
    private void DuplicateConnection(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;
        _main.DuplicateConnection(item);
        IsConnectionStatusError = false;
        ConnectionStatusMessage = $"Duplicated '{item.Name}'.";
    }

    [RelayCommand]
    private void MoveConnectionUp(ConnectionItemViewModel? item)
    {
        if (!IsConnectionReorderEnabled || item is null)
            return;
        _main.MoveConnectionUp(item);
    }

    [RelayCommand]
    private void MoveConnectionDown(ConnectionItemViewModel? item)
    {
        if (!IsConnectionReorderEnabled || item is null)
            return;
        _main.MoveConnectionDown(item);
    }

    public bool ReorderConnection(ConnectionItemViewModel source, ConnectionItemViewModel target, bool insertAfter)
    {
        if (!IsConnectionReorderEnabled)
            return false;
        return _main.MoveConnectionTo(source, target, insertAfter);
    }

    [RelayCommand]
    private async Task ConnectOrDisconnectAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        if (item.IsConnected)
        {
            await _main.DisconnectAsync();
            IsConnectionStatusError = false;
            ConnectionStatusMessage = $"Disconnected from '{item.Name}'.";
        }
        else
        {
            await _main.ConnectAsync(item);
            if (item.IsConnected)
            {
                IsConnectionStatusError = false;
                ConnectionStatusMessage = $"Connected to '{item.Name}'.";
            }
            else
            {
                IsConnectionStatusError = true;
                ConnectionStatusMessage = _main.GlobalStatus;
            }
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync(ConnectionItemViewModel? item)
    {
        if (item is null || item.IsTesting)
            return;

        item.IsTesting = true;
        try
        {
            var (success, message) = await _main.TestConnectionProfileAsync(item);
            IsConnectionStatusError = !success;
            ConnectionStatusMessage = message;
        }
        finally
        {
            item.IsTesting = false;
        }
    }

    [RelayCommand]
    private void RequestDeleteConnection(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        foreach (var conn in _main.Connections)
            conn.IsPendingDelete = ReferenceEquals(conn, item);
    }

    [RelayCommand]
    private void CancelDeleteConnection(ConnectionItemViewModel? item)
    {
        if (item is not null)
            item.IsPendingDelete = false;
    }

    [RelayCommand]
    private async Task ConfirmDeleteConnectionAsync(ConnectionItemViewModel? item)
    {
        if (item is null)
            return;

        var deletedName = item.Name;
        item.IsPendingDelete = false;
        await _main.DeleteConnectionCommand.ExecuteAsync(item);
        IsConnectionStatusError = false;
        ConnectionStatusMessage = $"Deleted connection '{deletedName}'.";
    }

    [RelayCommand]
    private void ClearConnectionStatus()
    {
        ConnectionStatusMessage = string.Empty;
        IsConnectionStatusError = false;
    }

    [RelayCommand]
    private void CloseSettings() => _main.CloseSettings();

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.SelectedThemeName):
                SyncSelectedTheme();
                break;
            case nameof(MainWindowViewModel.UseLowMemoryRenderer):
                OnPropertyChanged(nameof(UseLowMemoryRenderer));
                break;
            case nameof(MainWindowViewModel.EditorFontFamilyName):
                OnPropertyChanged(nameof(EditorFontFamilyName));
                OnPropertyChanged(nameof(EditorPreviewFontFamily));
                break;
            case nameof(MainWindowViewModel.EditorFontSize):
                OnPropertyChanged(nameof(EditorFontSize));
                OnPropertyChanged(nameof(EditorFontSizeDecimal));
                break;
            case nameof(MainWindowViewModel.QuoteAutocompleteIdentifiers):
                OnPropertyChanged(nameof(QuoteAutocompleteIdentifiers));
                break;
            case nameof(MainWindowViewModel.JsonEditorFontFamilyName):
                OnPropertyChanged(nameof(JsonEditorFontFamilyName));
                OnPropertyChanged(nameof(JsonEditorPreviewFontFamily));
                break;
            case nameof(MainWindowViewModel.JsonEditorFontSize):
                OnPropertyChanged(nameof(JsonEditorFontSize));
                OnPropertyChanged(nameof(JsonEditorFontSizeDecimal));
                break;
            case nameof(MainWindowViewModel.ResultGridFontFamilyName):
                OnPropertyChanged(nameof(ResultGridFontFamilyName));
                OnPropertyChanged(nameof(ResultGridPreviewFontFamily));
                break;
            case nameof(MainWindowViewModel.ResultGridFontSize):
                OnPropertyChanged(nameof(ResultGridFontSize));
                OnPropertyChanged(nameof(ResultGridFontSizeDecimal));
                OnPropertyChanged(nameof(ResultGridPreviewRowHeight));
                OnPropertyChanged(nameof(ResultGridPreviewHeaderFontSize));
                break;
            case nameof(MainWindowViewModel.CsvSeparator):
                SyncCsvSeparatorFromMain();
                OnPropertyChanged(nameof(LiveCsvPreview));
                OnPropertyChanged(nameof(LiveCsvPreviewSummary));
                break;
            case nameof(MainWindowViewModel.CsvEncoding):
                SyncCsvEncodingFromMain();
                OnPropertyChanged(nameof(LiveCsvPreview));
                OnPropertyChanged(nameof(LiveCsvPreviewSummary));
                break;
            case nameof(MainWindowViewModel.CsvQuoteTextColumns):
                OnPropertyChanged(nameof(CsvQuoteTextColumns));
                OnPropertyChanged(nameof(LiveCsvPreview));
                OnPropertyChanged(nameof(LiveCsvPreviewSummary));
                break;
            case nameof(MainWindowViewModel.ScriptsDirectory):
                OnPropertyChanged(nameof(EffectiveScriptsDirectory));
                OnPropertyChanged(nameof(IsCustomScriptsDirectory));
                OnPropertyChanged(nameof(ScriptsDirectoryBadge));
                break;
            case nameof(MainWindowViewModel.DefaultBackupDirectory):
                OnPropertyChanged(nameof(EffectiveBackupDirectory));
                OnPropertyChanged(nameof(IsCustomBackupDirectory));
                OnPropertyChanged(nameof(BackupDirectoryBadge));
                break;
            case nameof(MainWindowViewModel.CheckForUpdatesOnStartup):
                OnPropertyChanged(nameof(CheckForUpdatesOnStartup));
                break;
            case nameof(MainWindowViewModel.IsCheckingForUpdates):
                OnPropertyChanged(nameof(IsCheckingForUpdates));
                break;
            case nameof(MainWindowViewModel.AvailableUpdate):
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(AvailableUpdateLabel));
                break;
            case nameof(MainWindowViewModel.LastUpdateStatusMessage):
                OnPropertyChanged(nameof(LastUpdateStatusMessage));
                OnPropertyChanged(nameof(HasLastUpdateStatus));
                break;
            case nameof(MainWindowViewModel.IsUpdateStatusError):
                OnPropertyChanged(nameof(IsUpdateStatusError));
                break;
            case nameof(MainWindowViewModel.SkippedUpdateVersion):
                OnPropertyChanged(nameof(SkippedUpdateVersion));
                OnPropertyChanged(nameof(HasSkippedUpdateVersion));
                OnPropertyChanged(nameof(SkippedUpdateLabel));
                break;
        }
    }

    private void ApplyCustomSeparatorText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            CsvSeparatorValidationMessage = "Enter a single separator character (e.g. : or ~).";
            return;
        }

        char ch = value[0];
        if (ch is '"' or '\r' or '\n')
        {
            CsvSeparatorValidationMessage = "Double quote (\") and line breaks cannot be used as a CSV separator.";
            return;
        }

        CsvSeparatorValidationMessage = string.Empty;
        var sep = ch.ToString();
        if (!string.Equals(_main.CsvSeparator, sep, StringComparison.Ordinal))
            _main.CsvSeparator = sep;
    }

    private void SyncCsvControlsFromMain()
    {
        SyncCsvSeparatorFromMain();
        SyncCsvEncodingFromMain();
    }

    private void SyncCsvSeparatorFromMain()
    {
        _isSyncingCsvOptions = true;
        try
        {
            var currentSep = AppSettings.NormalizeCsvSeparator(_main.CsvSeparator);
            var preset = CsvSeparatorOptions.FirstOrDefault(o => !o.IsCustom && o.Value == currentSep);
            if (preset is not null)
            {
                SelectedCsvSeparatorOption = preset;
                CsvSeparatorValidationMessage = string.Empty;
            }
            else
            {
                SelectedCsvSeparatorOption = CsvSeparatorOptions.First(o => o.IsCustom);
                CustomCsvSeparatorText = currentSep;
                CsvSeparatorValidationMessage = string.Empty;
            }
        }
        finally
        {
            _isSyncingCsvOptions = false;
        }
    }

    private void SyncCsvEncodingFromMain()
    {
        _isSyncingCsvOptions = true;
        try
        {
            SelectedCsvEncodingOption = CsvEncodingOptions.FirstOrDefault(o => o.Value == _main.CsvEncoding)
                ?? CsvEncodingOptions[0];
        }
        finally
        {
            _isSyncingCsvOptions = false;
        }
    }

    private void OnMainConnectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncConnectionSelectedGroupOptions();
        RebuildFilteredConnections();
        OnPropertyChanged(nameof(TotalConnectionsCount));
        OnPropertyChanged(nameof(ConnectionsNavLabel));
        OnPropertyChanged(nameof(HasAnyConnections));
        OnPropertyChanged(nameof(HasMultipleConnections));
        OnPropertyChanged(nameof(IsConnectionReorderEnabled));
        OnPropertyChanged(nameof(ShowReorderDisabledHint));
    }

    private void OnMainConnectionGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildGroupOptions();
        RebuildFilteredConnections();
        OnPropertyChanged(nameof(HasAnyGroups));
        OnPropertyChanged(nameof(HasMultipleGroups));
        OnPropertyChanged(nameof(IsGroupFilterActive));
        OnPropertyChanged(nameof(IsConnectionFilterActive));
        OnPropertyChanged(nameof(IsConnectionReorderEnabled));
        OnPropertyChanged(nameof(ShowReorderDisabledHint));
    }

    private void RebuildGroupOptions()
    {
        _isSyncingGroupOptions = true;
        try
        {
            var previousFilterId = SelectedGroupFilter?.Id ?? AllGroupsFilterId;

            GroupFilterOptions.Clear();
            GroupFilterOptions.Add(new ConnectionGroupOption(AllGroupsFilterId, "All Groups"));
            GroupFilterOptions.Add(new ConnectionGroupOption(UngroupedFilterId, "Ungrouped"));

            AssignableGroupOptions.Clear();
            AssignableGroupOptions.Add(new ConnectionGroupOption(null, "(No Group)"));

            foreach (var group in _main.ConnectionGroups)
            {
                var opt = new ConnectionGroupOption(group.Id, group.Name);
                GroupFilterOptions.Add(opt);
                AssignableGroupOptions.Add(opt);
            }

            SelectedGroupFilter = GroupFilterOptions.FirstOrDefault(o =>
                    string.Equals(o.Id, previousFilterId, StringComparison.OrdinalIgnoreCase))
                ?? GroupFilterOptions[0];

            SyncConnectionSelectedGroupOptions();
        }
        finally
        {
            _isSyncingGroupOptions = false;
        }
    }

    private void SyncConnectionSelectedGroupOptions()
    {
        if (AssignableGroupOptions.Count == 0)
            return;

        var noGroupOption = AssignableGroupOptions[0];
        foreach (var item in _main.Connections)
        {
            item.SelectedGroupOption = string.IsNullOrWhiteSpace(item.GroupId)
                ? noGroupOption
                : AssignableGroupOptions.FirstOrDefault(o =>
                    string.Equals(o.Id, item.GroupId, StringComparison.OrdinalIgnoreCase))
                    ?? noGroupOption;
        }
    }

    private void SyncSelectedTheme()
    {
        foreach (var option in Themes)
        {
            option.IsSelected = option.Name.Equals(_main.SelectedThemeName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RebuildFilteredConnections()
    {
        FilteredConnections.Clear();
        var filter = ConnectionFilter.Trim();
        var groupFilterId = SelectedGroupFilter?.Id ?? AllGroupsFilterId;

        foreach (var item in _main.Connections)
        {
            if (groupFilterId == UngroupedFilterId && !string.IsNullOrWhiteSpace(item.GroupId))
                continue;

            if (groupFilterId != AllGroupsFilterId
                && groupFilterId != UngroupedFilterId
                && !string.Equals(item.GroupId, groupFilterId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrEmpty(filter)
                || item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(item.GroupName)
                    && item.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                || item.EngineBadge.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || item.FullEndpointDetail.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || item.EnvironmentLabel.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                FilteredConnections.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasFilteredConnections));
        OnPropertyChanged(nameof(ShowNoFilterMatches));
    }

    private IReadOnlyList<string> BuildInitialFontList()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(_main.EditorFontFamilyName))
            names.Add(_main.EditorFontFamilyName.Trim());
        if (!string.IsNullOrWhiteSpace(_main.JsonEditorFontFamilyName))
            names.Add(_main.JsonEditorFontFamilyName.Trim());
        if (!string.IsNullOrWhiteSpace(_main.ResultGridFontFamilyName))
            names.Add(_main.ResultGridFontFamilyName.Trim());
        foreach (var f in RecommendedFonts)
            names.Add(f);
        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void EnsureSystemFontsLoaded()
    {
        if (_fontsLoaded)
            return;

        _fontsLoaded = true;
        _availableFontFamilies = FontHelper.GetAvailableFontNames(
            _main.EditorFontFamilyName,
            _main.JsonEditorFontFamilyName,
            _main.ResultGridFontFamilyName);
        OnPropertyChanged(nameof(AvailableFontFamilies));
        OnPropertyChanged(nameof(EditorFontFamilyName));
        OnPropertyChanged(nameof(JsonEditorFontFamilyName));
        OnPropertyChanged(nameof(ResultGridFontFamilyName));
    }

    private void InitializeCliTools()
    {
        CliToolsList.Clear();
        string[] keys =
        [
            CliToolLocator.PgDumpKey,
            CliToolLocator.PgRestoreKey,
            CliToolLocator.PsqlKey,
            CliToolLocator.MySqlDumpKey,
            CliToolLocator.MySqlClientKey,
            CliToolLocator.SshKey
        ];

        var cfg = _main.CliTools;
        foreach (var key in keys)
        {
            var entry = new CliToolEntryViewModel(
                key,
                CliToolLocator.GetDisplayName(key),
                OnCliToolPathUpdated,
                async displayName => _main.PickExecutablePathAsync is null
                    ? null
                    : await _main.PickExecutablePathAsync($"Select {displayName}", null));

            entry.StatusBadge = "Checking...";
            entry.ResolvedPathText = "Detecting when Backup & CLI Tools is opened";
            var custom = GetCustomCliPath(cfg, key);
            if (!string.IsNullOrWhiteSpace(custom))
                entry.UpdateStatus(new CliToolStatus(key, entry.DisplayName, false, custom, null, IsCustomPath: true), custom);

            CliToolsList.Add(entry);
        }
    }

    private static string? GetCustomCliPath(CliToolsConfig cfg, string toolKey) => toolKey switch
    {
        CliToolLocator.PgDumpKey => cfg.PgDumpPath,
        CliToolLocator.PgRestoreKey => cfg.PgRestorePath,
        CliToolLocator.PsqlKey => cfg.PsqlPath,
        CliToolLocator.MySqlDumpKey => cfg.MySqlDumpPath,
        CliToolLocator.MySqlClientKey => cfg.MySqlClientPath,
        CliToolLocator.SshKey => cfg.SshPath,
        _ => null
    };

    private void OnCliToolPathUpdated(string toolKey, string? customPath)
    {
        var updated = _main.CliTools.Clone();
        switch (toolKey)
        {
            case CliToolLocator.PgDumpKey: updated.PgDumpPath = customPath; break;
            case CliToolLocator.PgRestoreKey: updated.PgRestorePath = customPath; break;
            case CliToolLocator.PsqlKey: updated.PsqlPath = customPath; break;
            case CliToolLocator.MySqlDumpKey: updated.MySqlDumpPath = customPath; break;
            case CliToolLocator.MySqlClientKey: updated.MySqlClientPath = customPath; break;
            case CliToolLocator.SshKey: updated.SshPath = customPath; break;
        }

        _main.UpdateCliTools(updated);
        _ = RefreshCliToolStatusesAsync();
    }

    partial void OnIsWindowsFileAssociationRegisteredChanged(bool value) =>
        OnPropertyChanged(nameof(FileAssociationBadgeText));

    partial void OnFileAssociationStatusMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasFileAssociationStatus));

    private void RefreshWindowsFileAssociationState()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (exePath, warning) = WindowsFileAssociationService.ResolveExecutablePath();
        CanRegisterWindowsFileAssociations = !string.IsNullOrWhiteSpace(exePath);
        FileAssociationExecutableSummary = exePath ?? warning ?? "DbSharper.exe not found";
        IsWindowsFileAssociationRegistered = WindowsFileAssociationService.IsRegistered(exePath);
    }

    [RelayCommand]
    private void RegisterWindowsFileAssociations()
    {
        var (ok, msg) = WindowsFileAssociationService.Register();
        IsFileAssociationStatusError = !ok;
        FileAssociationStatusMessage = msg;
        RefreshWindowsFileAssociationState();
    }

    [RelayCommand]
    private void UnregisterWindowsFileAssociations()
    {
        var (ok, msg) = WindowsFileAssociationService.Unregister();
        IsFileAssociationStatusError = !ok;
        FileAssociationStatusMessage = msg;
        RefreshWindowsFileAssociationState();
    }

    private async Task RefreshCliToolStatusesAsync()
    {
        if (_isDetectingCliTools)
            return;

        _isDetectingCliTools = true;
        try
        {
            var cfg = _main.CliTools.Clone();
            var statuses = await Task.Run(() => CliToolLocator.DetectAll(cfg));
            _cliToolsDetected = true;

            foreach (var entry in CliToolsList)
            {
                var status = statuses.FirstOrDefault(s => s.ToolKey == entry.ToolKey);
                if (status is null)
                    continue;

                entry.UpdateStatus(status, GetCustomCliPath(cfg, entry.ToolKey));
            }
        }
        finally
        {
            _isDetectingCliTools = false;
        }
    }
}
