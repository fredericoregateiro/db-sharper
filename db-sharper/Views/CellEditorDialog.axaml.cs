using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using DbSharper.Controls;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Theming;

namespace DbSharper.Views;

public sealed record CellEditorDialogResult(bool Applied, string? Text, bool SetNull);

public partial class CellEditorDialog : Window
{
    private readonly JsonSyntaxHighlighter _jsonHighlighter;
    private readonly XmlSyntaxHighlighter _xmlHighlighter;
    private readonly YamlSyntaxHighlighter _yamlHighlighter;
    private readonly MarkdownSyntaxHighlighter _markdownHighlighter;

    private bool _isEditable = true;
    private bool _wasNull;
    private bool _isThemeSubscribed;
    private bool _isConfiguring;
    private CellSyntaxMode _currentMode = CellSyntaxMode.PlainText;
    private string? _statusOverride;

    public CellEditorDialog()
    {
        InitializeComponent();

        var palette = ThemeManager.CurrentPalette;
        _jsonHighlighter = new JsonSyntaxHighlighter(palette);
        _xmlHighlighter = new XmlSyntaxHighlighter(palette);
        _yamlHighlighter = new YamlSyntaxHighlighter(palette);
        _markdownHighlighter = new MarkdownSyntaxHighlighter(palette);

        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.IndentationSize = 2;
        Editor.TextChanged += (_, _) =>
        {
            _wasNull = false;
            _statusOverride = null;
            UpdateStatus();
        };

        ApplyTheme(palette);
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);

        Opened += (_, _) =>
        {
            if (!_isThemeSubscribed)
            {
                ThemeManager.ThemeChanged += OnThemeChanged;
                _isThemeSubscribed = true;
            }
            ApplyTheme(ThemeManager.CurrentPalette);
            Editor.Focus();
        };

        Closed += (_, _) =>
        {
            if (_isThemeSubscribed)
            {
                ThemeManager.ThemeChanged -= OnThemeChanged;
                _isThemeSubscribed = false;
            }
        };
    }

    public void Configure(
        string columnName,
        string columnDataType,
        int displayRowNumber,
        string initialText,
        bool isNull,
        bool isEditable,
        CellSyntaxMode initialMode,
        FontFamily editorFontFamily,
        double editorFontSize)
    {
        _isConfiguring = true;
        try
        {
            _isEditable = isEditable;
            _wasNull = isNull;
            _statusOverride = null;

            var typeSuffix = string.IsNullOrWhiteSpace(columnDataType) ? string.Empty : $" ({columnDataType})";
            Title = $"Cell Editor — {columnName}";
            TitleText.Text = $"{columnName}{typeSuffix} • Row {displayRowNumber}";
            SubtitleText.Text = isEditable
                ? "Edit cell content. Press Ctrl+Enter to apply or Esc to cancel."
                : "Read-only cell viewer. Press Esc to close.";

            Editor.IsReadOnly = !isEditable;
            Editor.FontFamily = editorFontFamily;
            Editor.FontSize = Math.Clamp(editorFontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
            Editor.Text = initialText ?? string.Empty;
            Editor.ScrollTo(1, 0);

            SetNullButton.IsVisible = isEditable;
            ApplyButton.IsVisible = isEditable;
            CancelButton.Content = isEditable ? "Cancel" : "Close";

            SelectSyntaxMode(initialMode);
            ApplySyntaxMode(initialMode);
            UpdateStatus();
        }
        finally
        {
            _isConfiguring = false;
        }
    }

    private void SelectSyntaxMode(CellSyntaxMode mode)
    {
        int targetIndex = mode switch
        {
            CellSyntaxMode.PlainText => 0,
            CellSyntaxMode.Json => 1,
            CellSyntaxMode.Xml => 2,
            CellSyntaxMode.Yaml => 3,
            CellSyntaxMode.Markdown => 4,
            _ => 0
        };
        SyntaxComboBox.SelectedIndex = targetIndex;
    }

    private void ApplySyntaxMode(CellSyntaxMode mode)
    {
        _currentMode = mode;
        var transformers = Editor.TextArea.TextView.LineTransformers;
        transformers.Remove(_jsonHighlighter);
        transformers.Remove(_xmlHighlighter);
        transformers.Remove(_yamlHighlighter);
        transformers.Remove(_markdownHighlighter);

        switch (mode)
        {
            case CellSyntaxMode.Json:
                transformers.Add(_jsonHighlighter);
                break;
            case CellSyntaxMode.Xml:
                transformers.Add(_xmlHighlighter);
                break;
            case CellSyntaxMode.Yaml:
                transformers.Add(_yamlHighlighter);
                break;
            case CellSyntaxMode.Markdown:
                transformers.Add(_markdownHighlighter);
                break;
        }

        FormatButton.IsEnabled = mode is CellSyntaxMode.Json or CellSyntaxMode.Xml;
        Editor.TextArea.TextView.Redraw();
    }

    private void OnSyntaxSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isConfiguring || Editor is null)
            return;

        if (SyntaxComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            var mode = tag switch
            {
                "Json" => CellSyntaxMode.Json,
                "Xml" => CellSyntaxMode.Xml,
                "Yaml" => CellSyntaxMode.Yaml,
                "Markdown" => CellSyntaxMode.Markdown,
                _ => CellSyntaxMode.PlainText
            };
            ApplySyntaxMode(mode);
        }
    }

    private void OnWordWrapClick(object? sender, RoutedEventArgs e)
    {
        Editor.WordWrap = !Editor.WordWrap;
        if (Editor.WordWrap)
            WordWrapButton.Classes.Add("active");
        else
            WordWrapButton.Classes.Remove("active");
    }

    private void OnFormatClick(object? sender, RoutedEventArgs e)
    {
        var current = Editor.Text ?? string.Empty;
        bool ok = false;
        string formatted = current;

        if (_currentMode == CellSyntaxMode.Json)
            ok = CellContentInspector.TryFormatJson(current, out formatted);
        else if (_currentMode == CellSyntaxMode.Xml)
            ok = CellContentInspector.TryFormatXml(current, out formatted);

        if (!ok)
        {
            _statusOverride = $"Invalid {_currentMode} content — could not format.";
            UpdateStatus();
            return;
        }

        bool wasReadOnly = Editor.IsReadOnly;
        try
        {
            if (wasReadOnly)
                Editor.IsReadOnly = false;
            Editor.Text = formatted;
        }
        finally
        {
            if (wasReadOnly)
                Editor.IsReadOnly = true;
        }

        _statusOverride = $"Formatted {_currentMode}.";
        UpdateStatus();
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var text = !string.IsNullOrEmpty(Editor.SelectedText) ? Editor.SelectedText : Editor.Text;
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is not null && text is not null)
        {
            await clipboard.SetTextAsync(text);
            _statusOverride = !string.IsNullOrEmpty(Editor.SelectedText) ? "Selection copied." : "Copied to clipboard.";
            UpdateStatus();
        }
    }

    private void OnSetNullClick(object? sender, RoutedEventArgs e)
    {
        if (!_isEditable)
            return;
        Close(new CellEditorDialogResult(Applied: true, Text: null, SetNull: true));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(new CellEditorDialogResult(Applied: false, Text: null, SetNull: false));
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (!_isEditable)
        {
            Close(new CellEditorDialogResult(Applied: false, Text: null, SetNull: false));
            return;
        }
        Close(new CellEditorDialogResult(Applied: true, Text: Editor.Text, SetNull: false));
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(new CellEditorDialogResult(Applied: false, Text: null, SetNull: false));
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _isEditable)
        {
            Close(new CellEditorDialogResult(Applied: true, Text: Editor.Text, SetNull: false));
            e.Handled = true;
        }
    }

    private void UpdateStatus()
    {
        if (!string.IsNullOrEmpty(_statusOverride))
        {
            StatusText.Text = _statusOverride;
            return;
        }

        var text = Editor.Text ?? string.Empty;
        int lines = Editor.Document?.LineCount ?? 1;
        var nullTag = _wasNull && text.Length == 0 ? " • NULL" : string.Empty;
        StatusText.Text = $"{text.Length:N0} chars • {lines:N0} lines{nullTag}";
    }

    private void OnThemeChanged(ThemePalette palette) => ApplyTheme(palette);

    private void ApplyTheme(ThemePalette palette)
    {
        _jsonHighlighter.UpdatePalette(palette);
        _xmlHighlighter.UpdatePalette(palette);
        _yamlHighlighter.UpdatePalette(palette);
        _markdownHighlighter.UpdatePalette(palette);
        Editor.LineNumbersForeground = new SolidColorBrush(palette.EditorLineNumberFg);
        Editor.TextArea.TextView.Redraw();
    }
}
