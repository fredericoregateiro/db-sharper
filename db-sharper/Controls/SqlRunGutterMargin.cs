using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Theming;

namespace DbSharper.Controls;

/// <summary>
/// Renders clickable per-statement run icons in the left gutter of the SQL editor.
/// </summary>
public sealed class SqlRunGutterMargin : AbstractMargin
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private readonly DispatcherTimer _refreshTimer;
    private IReadOnlyDictionary<int, SqlStatementSpan> _statementsByLine = new Dictionary<int, SqlStatementSpan>();
    private double _fontSize = AppSettings.DefaultEditorFontSize;
    private bool _isRunning;
    private int? _hoveredLine;
    private int? _pressedLine;

    private IBrush _normalBrush = Brushes.Gray;
    private IBrush _accentBrush = Brushes.DodgerBlue;
    private IBrush _hoverBgBrush = Brushes.Transparent;
    private IBrush _pressedBgBrush = Brushes.Transparent;
    private IBrush _disabledBrush = Brushes.Gray;
    private StreamGeometry? _cachedTriangle;
    private double _cachedIconWidth;
    private double _cachedIconHeight;

    public SqlRunGutterMargin(ThemePalette palette)
    {
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += OnRefreshTimerTick;
        UpdatePalette(palette);
    }

    public event EventHandler<SqlStatementSpan>? StatementRunRequested;

    public void UpdatePalette(ThemePalette palette)
    {
        _normalBrush = new SolidColorBrush(palette.TextSecondary);
        _accentBrush = new SolidColorBrush(palette.Accent);
        _hoverBgBrush = new SolidColorBrush(Color.FromArgb(40, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        _pressedBgBrush = new SolidColorBrush(Color.FromArgb(72, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        _disabledBrush = new SolidColorBrush(Color.FromArgb(85, palette.TextSecondary.R, palette.TextSecondary.G, palette.TextSecondary.B));
        InvalidateVisual();
    }

    public void UpdateFontSize(double fontSize)
    {
        _fontSize = Math.Clamp(fontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void SetIsRunning(bool isRunning)
    {
        if (_isRunning == isRunning)
            return;

        _isRunning = isRunning;
        if (_isRunning)
            _pressedLine = null;

        UpdateCursorAndTooltip(_hoveredLine);
        InvalidateVisual();
    }

    public void RefreshNow()
    {
        _refreshTimer.Stop();
        _statementsByLine = SqlStatementSplitter.GetStatementsByStartLine(Document?.Text ?? string.Empty);

        if (_hoveredLine is int hovered && !_statementsByLine.ContainsKey(hovered))
            _hoveredLine = null;

        if (_pressedLine is int pressed && !_statementsByLine.ContainsKey(pressed))
            _pressedLine = null;

        UpdateCursorAndTooltip(_hoveredLine);
        InvalidateVisual();
    }

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnTextViewVisualChanged;
            oldTextView.ScrollOffsetChanged -= OnTextViewVisualChanged;
        }

        base.OnTextViewChanged(oldTextView, newTextView);

        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnTextViewVisualChanged;
            newTextView.ScrollOffsetChanged += OnTextViewVisualChanged;
        }

        InvalidateVisual();
    }

    protected override void OnDocumentChanged(TextDocument? oldDocument, TextDocument? newDocument)
    {
        if (oldDocument is not null)
            oldDocument.TextChanged -= OnDocumentTextChanged;

        base.OnDocumentChanged(oldDocument, newDocument);

        if (newDocument is not null)
            newDocument.TextChanged += OnDocumentTextChanged;

        RefreshNow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        return new Size(Math.Max(18, Math.Round(_fontSize * 1.45)), 0);
    }

    public override void Render(DrawingContext context)
    {
        // Fill transparent background so Avalonia hit-testing captures pointer events across the entire margin cell.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        if (TextView is not { VisualLinesValid: true } textView || _statementsByLine.Count == 0)
            return;

        double scrollY = textView.ScrollOffset.Y;

        foreach (var visualLine in textView.VisualLines)
        {
            int lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!_statementsByLine.ContainsKey(lineNumber))
                continue;

            double lineTop = visualLine.VisualTop - scrollY;
            double lineHeight = visualLine.TextLines.Count > 0 ? visualLine.TextLines[0].Height : visualLine.Height;
            if (lineTop + lineHeight < 0 || lineTop > Bounds.Height)
                continue;

            bool isHovered = !_isRunning && _hoveredLine == lineNumber;
            bool isPressed = !_isRunning && _pressedLine == lineNumber;
            double cx = Bounds.Width * 0.5;
            double cy = lineTop + lineHeight * 0.5;

            if (isHovered || isPressed)
            {
                double boxSize = Math.Min(Bounds.Width - 2, Math.Max(lineHeight - 2, 14));
                var highlightRect = new Rect(cx - boxSize * 0.5, cy - boxSize * 0.5, boxSize, boxSize);
                context.FillRectangle(isPressed ? _pressedBgBrush : _hoverBgBrush, highlightRect, 3f);
            }

            double iconHeight = Math.Clamp(lineHeight * 0.48, 7.5, 11.5);
            double iconWidth = iconHeight * 0.85;
            var triangle = GetOrCreateTriangle(iconWidth, iconHeight);

            var iconBrush = _isRunning
                ? _disabledBrush
                : (isHovered || isPressed ? _accentBrush : _normalBrush);

            using (context.PushTransform(Matrix.CreateTranslation(cx, cy)))
            {
                context.DrawGeometry(iconBrush, null, triangle);
            }
        }
    }

    private StreamGeometry GetOrCreateTriangle(double iconWidth, double iconHeight)
    {
        if (_cachedTriangle is not null
            && Math.Abs(_cachedIconWidth - iconWidth) < 0.01
            && Math.Abs(_cachedIconHeight - iconHeight) < 0.01)
        {
            return _cachedTriangle;
        }

        var triangle = new StreamGeometry();
        using (var ctx = triangle.Open())
        {
            ctx.BeginFigure(new Point(-iconWidth * 0.42, -iconHeight * 0.5), isFilled: true);
            ctx.LineTo(new Point(iconWidth * 0.58, 0));
            ctx.LineTo(new Point(-iconWidth * 0.42, iconHeight * 0.5));
            ctx.EndFigure(isClosed: true);
        }

        _cachedTriangle = triangle;
        _cachedIconWidth = iconWidth;
        _cachedIconHeight = iconHeight;
        return triangle;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int? hitLine = GetStatementLineAtY(e.GetPosition(this).Y);
        if (hitLine != _hoveredLine)
        {
            _hoveredLine = hitLine;
            UpdateCursorAndTooltip(hitLine);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoveredLine is not null || _pressedLine is not null)
        {
            _hoveredLine = null;
            _pressedLine = null;
            UpdateCursorAndTooltip(null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_isRunning || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        int? hitLine = GetStatementLineAtY(e.GetPosition(this).Y);
        if (hitLine is not null)
        {
            _pressedLine = hitLine;
            e.Handled = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressedLine is not int pressedLine)
            return;

        _pressedLine = null;
        int? releaseLine = GetStatementLineAtY(e.GetPosition(this).Y);
        InvalidateVisual();

        if (!_isRunning
            && releaseLine == pressedLine
            && _statementsByLine.TryGetValue(pressedLine, out var span))
        {
            StatementRunRequested?.Invoke(this, span);
        }

        e.Handled = true;
    }

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        RefreshNow();
    }

    private void OnTextViewVisualChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnDocumentTextChanged(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private int? GetStatementLineAtY(double y)
    {
        if (TextView is not { VisualLinesValid: true } textView || _statementsByLine.Count == 0)
            return null;

        double scrollY = textView.ScrollOffset.Y;
        foreach (var visualLine in textView.VisualLines)
        {
            int lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!_statementsByLine.ContainsKey(lineNumber))
                continue;

            double lineTop = visualLine.VisualTop - scrollY;
            double lineHeight = visualLine.TextLines.Count > 0 ? visualLine.TextLines[0].Height : visualLine.Height;
            if (y >= lineTop && y <= lineTop + lineHeight)
                return lineNumber;
        }

        return null;
    }

    private void UpdateCursorAndTooltip(int? lineNumber)
    {
        Cursor = lineNumber is not null && !_isRunning ? HandCursor : Cursor.Default;
        string? tip = BuildTooltip(lineNumber);
        ToolTip.SetTip(this, tip);
        if (tip is null)
            ToolTip.SetIsOpen(this, false);
    }

    private string? BuildTooltip(int? lineNumber)
    {
        if (lineNumber is not int line || !_statementsByLine.TryGetValue(line, out var span))
            return null;

        if (_isRunning)
            return "Query execution in progress";

        var executable = SqlDialectHelper.StripLeadingCommentsAndWhitespace(span.Text);
        var collapsed = string.Join(' ', executable.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length > 64)
            collapsed = string.Concat(collapsed.AsSpan(0, 61), "...");

        return $"Run query (line {line})\n{collapsed}";
    }
}
