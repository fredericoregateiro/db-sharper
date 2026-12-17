using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using DbSharper.Core.Models;
using DbSharper.Theming;

namespace DbSharper.Controls;

public partial class JsonResultViewer : UserControl
{
    public static readonly StyledProperty<string> JsonTextProperty =
        AvaloniaProperty.Register<JsonResultViewer, string>(
            nameof(JsonText),
            defaultValue: string.Empty);

    public static readonly StyledProperty<bool> HasResultProperty =
        AvaloniaProperty.Register<JsonResultViewer, bool>(
            nameof(HasResult),
            defaultValue: false);

    public static readonly StyledProperty<bool> IsGeneratingProperty =
        AvaloniaProperty.Register<JsonResultViewer, bool>(
            nameof(IsGenerating),
            defaultValue: false);

    public static readonly StyledProperty<bool> WordWrapProperty =
        AvaloniaProperty.Register<JsonResultViewer, bool>(
            nameof(WordWrap),
            defaultValue: false);

    public static readonly StyledProperty<FontFamily> ViewerFontFamilyProperty =
        AvaloniaProperty.Register<JsonResultViewer, FontFamily>(
            nameof(ViewerFontFamily),
            defaultValue: FontHelper.BuildFontFamily(AppSettings.DefaultJsonEditorFontFamily, FontHelper.EditorFallbackStack));

    public static readonly StyledProperty<double> ViewerFontSizeProperty =
        AvaloniaProperty.Register<JsonResultViewer, double>(
            nameof(ViewerFontSize),
            defaultValue: AppSettings.DefaultJsonEditorFontSize);

    private readonly JsonSyntaxHighlighter _highlighter;
    private bool _isThemeSubscribed;

    public string JsonText
    {
        get => GetValue(JsonTextProperty);
        set => SetValue(JsonTextProperty, value);
    }

    public bool HasResult
    {
        get => GetValue(HasResultProperty);
        set => SetValue(HasResultProperty, value);
    }

    public bool IsGenerating
    {
        get => GetValue(IsGeneratingProperty);
        set => SetValue(IsGeneratingProperty, value);
    }

    public bool WordWrap
    {
        get => GetValue(WordWrapProperty);
        set => SetValue(WordWrapProperty, value);
    }

    public FontFamily ViewerFontFamily
    {
        get => GetValue(ViewerFontFamilyProperty);
        set => SetValue(ViewerFontFamilyProperty, value);
    }

    public double ViewerFontSize
    {
        get => GetValue(ViewerFontSizeProperty);
        set => SetValue(ViewerFontSizeProperty, value);
    }

    public JsonResultViewer()
    {
        InitializeComponent();

        _highlighter = new JsonSyntaxHighlighter(ThemeManager.CurrentPalette);
        Editor.TextArea.TextView.LineTransformers.Add(_highlighter);
        Editor.Document.UndoStack.SizeLimit = 0;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.IndentationSize = 2;

        BuildContextMenu();
        ApplyTypography();
        ApplyTheme(ThemeManager.CurrentPalette);
        UpdateOverlayState();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isThemeSubscribed)
        {
            ThemeManager.ThemeChanged += OnThemeChanged;
            _isThemeSubscribed = true;
        }
        ApplyTheme(ThemeManager.CurrentPalette);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_isThemeSubscribed)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _isThemeSubscribed = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == JsonTextProperty)
        {
            var newText = change.GetNewValue<string>() ?? string.Empty;
            if (!string.Equals(Editor.Text, newText, StringComparison.Ordinal))
            {
                Editor.Text = newText;
                Editor.ScrollTo(1, 0);
            }
            UpdateOverlayState();
        }
        else if (change.Property == HasResultProperty || change.Property == IsGeneratingProperty)
        {
            UpdateOverlayState();
        }
        else if (change.Property == WordWrapProperty)
        {
            Editor.WordWrap = WordWrap;
        }
        else if (change.Property == ViewerFontFamilyProperty || change.Property == ViewerFontSizeProperty)
        {
            ApplyTypography();
        }
    }

    private void OnThemeChanged(ThemePalette palette) => ApplyTheme(palette);

    private void ApplyTheme(ThemePalette palette)
    {
        _highlighter.UpdatePalette(palette);
        Editor.LineNumbersForeground = new SolidColorBrush(palette.EditorLineNumberFg);
        Editor.TextArea.TextView.Redraw();
    }

    private void ApplyTypography()
    {
        Editor.FontFamily = ViewerFontFamily ?? FontHelper.BuildFontFamily(null, FontHelper.EditorFallbackStack);
        Editor.FontSize = Math.Clamp(ViewerFontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        Editor.TextArea.TextView.Redraw();
    }

    private void UpdateOverlayState()
    {
        LoadingOverlay.IsVisible = IsGenerating;
        bool showEditor = HasResult && !IsGenerating;
        Editor.IsVisible = showEditor;
        EmptyStateText.IsVisible = !HasResult && !IsGenerating;
    }

    private void BuildContextMenu()
    {
        var copyItem = new MenuItem { Header = "Copy" };
        copyItem.Click += async (_, _) =>
        {
            var text = !string.IsNullOrEmpty(Editor.SelectedText) ? Editor.SelectedText : Editor.Text;
            await CopyTextAsync(text);
        };

        var copyAllItem = new MenuItem { Header = "Copy All JSON" };
        copyAllItem.Click += async (_, _) => await CopyTextAsync(Editor.Text);

        var selectAllItem = new MenuItem { Header = "Select All" };
        selectAllItem.Click += (_, _) => Editor.SelectAll();

        Editor.ContextMenu = new ContextMenu
        {
            Items =
            {
                copyItem,
                copyAllItem,
                new Separator(),
                selectAllItem
            }
        };
    }

    private async Task CopyTextAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }
}
