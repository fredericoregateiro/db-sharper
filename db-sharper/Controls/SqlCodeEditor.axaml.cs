using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Theming;

namespace DbSharper.Controls;

public partial class SqlCodeEditor : UserControl
{
    public static readonly StyledProperty<string> SqlTextProperty =
        AvaloniaProperty.Register<SqlCodeEditor, string>(
            nameof(SqlText),
            defaultValue: string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> SelectedSqlTextProperty =
        AvaloniaProperty.Register<SqlCodeEditor, string>(
            nameof(SelectedSqlText),
            defaultValue: string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> CaretOffsetProperty =
        AvaloniaProperty.Register<SqlCodeEditor, int>(
            nameof(CaretOffset),
            defaultValue: 0,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<DatabaseSchema?> SchemaProperty =
        AvaloniaProperty.Register<SqlCodeEditor, DatabaseSchema?>(nameof(Schema));

    public static readonly StyledProperty<DatabaseEngine?> DatabaseEngineProperty =
        AvaloniaProperty.Register<SqlCodeEditor, DatabaseEngine?>(nameof(DatabaseEngine));

    public static readonly StyledProperty<bool> QuoteAutocompleteIdentifiersProperty =
        AvaloniaProperty.Register<SqlCodeEditor, bool>(
            nameof(QuoteAutocompleteIdentifiers),
            defaultValue: AppSettings.DefaultQuoteAutocompleteIdentifiers);

    public static readonly StyledProperty<ICommand?> ExecuteCurrentCommandProperty =
        AvaloniaProperty.Register<SqlCodeEditor, ICommand?>(nameof(ExecuteCurrentCommand));

    public static readonly StyledProperty<ICommand?> ExecuteStatementCommandProperty =
        AvaloniaProperty.Register<SqlCodeEditor, ICommand?>(nameof(ExecuteStatementCommand));

    public static readonly StyledProperty<ICommand?> ExecuteAllCommandProperty =
        AvaloniaProperty.Register<SqlCodeEditor, ICommand?>(nameof(ExecuteAllCommand));

    public static readonly StyledProperty<ICommand?> ExplainCommandProperty =
        AvaloniaProperty.Register<SqlCodeEditor, ICommand?>(nameof(ExplainCommand));

    public static readonly StyledProperty<ICommand?> FormatCommandProperty =
        AvaloniaProperty.Register<SqlCodeEditor, ICommand?>(nameof(FormatCommand));

    public static readonly StyledProperty<bool> IsRunningProperty =
        AvaloniaProperty.Register<SqlCodeEditor, bool>(nameof(IsRunning));

    public static readonly StyledProperty<FontFamily> EditorFontFamilyProperty =
        AvaloniaProperty.Register<SqlCodeEditor, FontFamily>(
            nameof(EditorFontFamily),
            defaultValue: FontHelper.BuildFontFamily(AppSettings.DefaultEditorFontFamily, FontHelper.EditorFallbackStack));

    public static readonly StyledProperty<double> EditorFontSizeProperty =
        AvaloniaProperty.Register<SqlCodeEditor, double>(
            nameof(EditorFontSize),
            defaultValue: AppSettings.DefaultEditorFontSize);

    private readonly SqlSyntaxHighlighter _highlighter;
    private readonly SqlRunGutterMargin _runGutterMargin;
    private CompletionWindow? _completionWindow;
    private bool _isSyncingText;
    private bool _isThemeSubscribed;

    public string SqlText
    {
        get => GetValue(SqlTextProperty);
        set => SetValue(SqlTextProperty, value);
    }

    public string SelectedSqlText
    {
        get => GetValue(SelectedSqlTextProperty);
        set => SetValue(SelectedSqlTextProperty, value);
    }

    public int CaretOffset
    {
        get => GetValue(CaretOffsetProperty);
        set => SetValue(CaretOffsetProperty, value);
    }

    public DatabaseSchema? Schema
    {
        get => GetValue(SchemaProperty);
        set => SetValue(SchemaProperty, value);
    }

    public DatabaseEngine? DatabaseEngine
    {
        get => GetValue(DatabaseEngineProperty);
        set => SetValue(DatabaseEngineProperty, value);
    }

    public bool QuoteAutocompleteIdentifiers
    {
        get => GetValue(QuoteAutocompleteIdentifiersProperty);
        set => SetValue(QuoteAutocompleteIdentifiersProperty, value);
    }

    public ICommand? ExecuteCurrentCommand
    {
        get => GetValue(ExecuteCurrentCommandProperty);
        set => SetValue(ExecuteCurrentCommandProperty, value);
    }

    public ICommand? ExecuteStatementCommand
    {
        get => GetValue(ExecuteStatementCommandProperty);
        set => SetValue(ExecuteStatementCommandProperty, value);
    }

    public ICommand? ExecuteAllCommand
    {
        get => GetValue(ExecuteAllCommandProperty);
        set => SetValue(ExecuteAllCommandProperty, value);
    }

    public ICommand? ExplainCommand
    {
        get => GetValue(ExplainCommandProperty);
        set => SetValue(ExplainCommandProperty, value);
    }

    public ICommand? FormatCommand
    {
        get => GetValue(FormatCommandProperty);
        set => SetValue(FormatCommandProperty, value);
    }

    public bool IsRunning
    {
        get => GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    public FontFamily EditorFontFamily
    {
        get => GetValue(EditorFontFamilyProperty);
        set => SetValue(EditorFontFamilyProperty, value);
    }

    public double EditorFontSize
    {
        get => GetValue(EditorFontSizeProperty);
        set => SetValue(EditorFontSizeProperty, value);
    }

    public SqlCodeEditor()
    {
        InitializeComponent();

        _runGutterMargin = new SqlRunGutterMargin(ThemeManager.CurrentPalette);
        _runGutterMargin.StatementRunRequested += OnStatementRunRequested;
        Editor.TextArea.LeftMargins.Insert(0, _runGutterMargin);

        _highlighter = new SqlSyntaxHighlighter(ThemeManager.CurrentPalette);
        Editor.TextArea.TextView.LineTransformers.Add(_highlighter);
        Editor.Options.IndentationSize = 2;
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.HighlightCurrentLine = true;
        ApplyTypography();
        ApplyTheme(ThemeManager.CurrentPalette);

        Editor.TextChanged += OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        Editor.TextArea.SelectionChanged += OnSelectionChanged;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.KeyDown += OnTextAreaKeyDown;
    }

    public void FocusEditor() => Editor.Focus();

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
        if (change.Property == SqlTextProperty && !_isSyncingText)
        {
            var newText = change.GetNewValue<string>() ?? string.Empty;
            if (!string.Equals(Editor.Text, newText, StringComparison.Ordinal))
            {
                _isSyncingText = true;
                Editor.Text = newText;
                _isSyncingText = false;
                _runGutterMargin.RefreshNow();
            }
        }
        else if (change.Property == EditorFontFamilyProperty || change.Property == EditorFontSizeProperty)
        {
            ApplyTypography();
        }
        else if (change.Property == IsRunningProperty)
        {
            _runGutterMargin.SetIsRunning(IsRunning);
        }
    }

    private void ApplyTypography()
    {
        Editor.FontFamily = EditorFontFamily ?? FontHelper.BuildFontFamily(null, FontHelper.EditorFallbackStack);
        Editor.FontSize = Math.Clamp(EditorFontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        _runGutterMargin.UpdateFontSize(Editor.FontSize);
        Editor.TextArea.TextView.Redraw();
    }

    private void OnThemeChanged(ThemePalette palette) => ApplyTheme(palette);

    private void ApplyTheme(ThemePalette palette)
    {
        _highlighter.UpdatePalette(palette);
        _runGutterMargin.UpdatePalette(palette);
        Editor.LineNumbersForeground = new SolidColorBrush(palette.EditorLineNumberFg);
        Editor.TextArea.TextView.Redraw();
    }

    private void OnStatementRunRequested(object? sender, SqlStatementSpan span)
    {
        if (ExecuteStatementCommand?.CanExecute(span.Text) == true)
            ExecuteStatementCommand.Execute(span.Text);
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_isSyncingText)
            return;

        _isSyncingText = true;
        SetCurrentValue(SqlTextProperty, Editor.Text ?? string.Empty);
        _isSyncingText = false;
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        SetCurrentValue(CaretOffsetProperty, Editor.CaretOffset);
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        SetCurrentValue(SelectedSqlTextProperty, Editor.SelectedText ?? string.Empty);
    }

    private void OnTextAreaKeyDown(object? sender, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (e.Key == Key.Space && mods == KeyModifiers.Control)
        {
            ShowCompletion(force: true);
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Enter && mods == (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            if (ExecuteAllCommand?.CanExecute(null) == true)
                ExecuteAllCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Enter && mods == KeyModifiers.Control) || e.Key == Key.F5)
        {
            if (ExecuteCurrentCommand?.CanExecute(null) == true)
                ExecuteCurrentCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.E && mods == KeyModifiers.Control)
        {
            if (ExplainCommand?.CanExecute(null) == true)
                ExplainCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && mods == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            if (FormatCommand?.CanExecute(null) == true)
                FormatCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;

        char ch = e.Text[0];
        if (ch == '.')
        {
            ShowCompletion(force: true);
        }
        else if (char.IsLetter(ch) || ch == '_')
        {
            if (_completionWindow is null && GetCurrentWordLength() >= 2)
                ShowCompletion(force: false);
        }
        else if (ch == ' ')
        {
            // Trigger FK JOIN ON suggestion right after "JOIN table " or "JOIN table alias "
            var textBefore = Editor.Text?[..Math.Min(Editor.CaretOffset, Editor.Text.Length)] ?? string.Empty;
            if (textBefore.Contains("JOIN", StringComparison.OrdinalIgnoreCase))
                ShowCompletion(force: false, onlyJoinSuggestions: true);
        }
        else if (ch is '`' or '[' || (ch == '"' && DatabaseEngine is Core.Models.DatabaseEngine.PostgreSql or Core.Models.DatabaseEngine.Sqlite))
        {
            if (_completionWindow is null)
                ShowCompletion(force: false, requireOpenQuoteChar: ch);
        }
    }

    private int GetCurrentWordLength()
    {
        var doc = Editor.Document;
        int offset = Editor.CaretOffset;
        int count = 0;
        while (offset > 0)
        {
            char c = doc.GetCharAt(offset - 1);
            if (!char.IsLetterOrDigit(c) && c != '_')
                break;
            count++;
            offset--;
        }
        return count;
    }

    private void ShowCompletion(bool force, bool onlyJoinSuggestions = false, char? requireOpenQuoteChar = null)
    {
        var sql = Editor.Text ?? string.Empty;
        var result = SqlAutocompleteEngine.GetCompletionResult(sql, Editor.CaretOffset, Schema);
        if (requireOpenQuoteChar.HasValue && result.OpenQuoteChar != requireOpenQuoteChar.Value)
            return;

        var suggestions = result.Suggestions;
        if (onlyJoinSuggestions)
            suggestions = suggestions.Where(s => s.Kind == CompletionItemKind.JoinCondition).ToList();

        if (suggestions.Count == 0)
            return;

        if (!force && suggestions.All(s => s.Kind == CompletionItemKind.Keyword) && (requireOpenQuoteChar.HasValue || GetCurrentWordLength() < 2))
            return;

        _completionWindow?.Close();
        _completionWindow = new CompletionWindow(Editor.TextArea)
        {
            MinWidth = 280,
            MaxWidth = 520
        };

        int filterStartOffset = onlyJoinSuggestions ? Editor.CaretOffset : result.FilterStartOffset;
        int replacementStartOffset = onlyJoinSuggestions ? Editor.CaretOffset : result.ReplacementStartOffset;
        char? openQuoteChar = onlyJoinSuggestions ? null : result.OpenQuoteChar;
        _completionWindow.StartOffset = filterStartOffset;

        var engine = DatabaseEngine;
        var quoteIdentifiers = QuoteAutocompleteIdentifiers;
        var data = _completionWindow.CompletionList.CompletionData;
        foreach (var item in suggestions)
            data.Add(new SqlCompletionData(item, replacementStartOffset, openQuoteChar, engine, quoteIdentifiers));

        _completionWindow.Closed += (_, _) => _completionWindow = null;
        _completionWindow.Show();
    }

    private sealed class SqlCompletionData(
        SqlCompletionSuggestion suggestion,
        int replacementStartOffset,
        char? openQuoteChar,
        DatabaseEngine? databaseEngine,
        bool quoteAutocompleteIdentifiers) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => suggestion.DisplayText;
        public object Content => $"{suggestion.DisplayText}  [{suggestion.Kind}]";
        public object Description => suggestion.Description;
        public double Priority => suggestion.Priority;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var document = textArea.Document;
            bool appendTrailingSpace = !(insertionRequestEventArgs is TextInputEventArgs textInput && !string.IsNullOrEmpty(textInput.Text));
            var edit = SqlAutocompleteEngine.CreateCompletionEdit(
                document.Text,
                completionSegment.Offset,
                completionSegment.EndOffset,
                replacementStartOffset,
                openQuoteChar,
                suggestion,
                databaseEngine,
                quoteAutocompleteIdentifiers,
                appendTrailingSpace);

            document.Replace(edit.ReplaceStartOffset, edit.ReplaceLength, edit.Text);
            textArea.Caret.Offset = Math.Clamp(edit.CaretOffset, 0, document.TextLength);
        }
    }
}
