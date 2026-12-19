using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Theming;

namespace DbSharper.Controls;

public partial class VirtualizedResultGrid : UserControl
{
    public const double RowNumberColumnWidth = 52;
    public const double RowHeight = 26;

    public static readonly StyledProperty<QueryResult?> ResultProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, QueryResult?>(nameof(Result));

    public static readonly StyledProperty<bool> IsEditableProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, bool>(nameof(IsEditable));

    public static readonly StyledProperty<string?> SortColumnProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, string?>(nameof(SortColumn));

    public static readonly StyledProperty<int> SortColumnIndexProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, int>(nameof(SortColumnIndex), defaultValue: -1);

    public static readonly StyledProperty<bool> SortDescendingProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, bool>(nameof(SortDescending));

    public static readonly StyledProperty<bool> IsServerSortedProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, bool>(nameof(IsServerSorted));

    public static readonly StyledProperty<int> EditVersionProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, int>(nameof(EditVersion));

    public static readonly StyledProperty<FontFamily> GridFontFamilyProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, FontFamily>(
            nameof(GridFontFamily),
            defaultValue: FontHelper.BuildFontFamily(AppSettings.DefaultResultGridFontFamily, FontHelper.GridFallbackStack));

    public static readonly StyledProperty<double> GridFontSizeProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, double>(
            nameof(GridFontSize),
            defaultValue: AppSettings.DefaultResultGridFontSize);

    public static readonly StyledProperty<CsvExportOptions> CsvExportOptionsProperty =
        AvaloniaProperty.Register<VirtualizedResultGrid, CsvExportOptions>(
            nameof(CsvExportOptions),
            defaultValue: CsvExportOptions.Default);

    public QueryResult? Result
    {
        get => GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    public bool IsEditable
    {
        get => GetValue(IsEditableProperty);
        set => SetValue(IsEditableProperty, value);
    }

    public string? SortColumn
    {
        get => GetValue(SortColumnProperty);
        set => SetValue(SortColumnProperty, value);
    }

    public int SortColumnIndex
    {
        get => GetValue(SortColumnIndexProperty);
        set => SetValue(SortColumnIndexProperty, value);
    }

    public bool SortDescending
    {
        get => GetValue(SortDescendingProperty);
        set => SetValue(SortDescendingProperty, value);
    }

    public bool IsServerSorted
    {
        get => GetValue(IsServerSortedProperty);
        set => SetValue(IsServerSortedProperty, value);
    }

    public int EditVersion
    {
        get => GetValue(EditVersionProperty);
        set => SetValue(EditVersionProperty, value);
    }

    public FontFamily GridFontFamily
    {
        get => GetValue(GridFontFamilyProperty);
        set => SetValue(GridFontFamilyProperty, value);
    }

    public double GridFontSize
    {
        get => GetValue(GridFontSizeProperty);
        set => SetValue(GridFontSizeProperty, value);
    }

    public CsvExportOptions CsvExportOptions
    {
        get => GetValue(CsvExportOptionsProperty);
        set => SetValue(CsvExportOptionsProperty, value);
    }

    public double EffectiveRowHeight => Math.Max(22, Math.Ceiling(GridFontSize * 1.65 + 5));
    public double EffectiveHeaderHeight => Math.Max(28, EffectiveRowHeight + 4);
    public double EffectiveRowNumberColumnWidth => Math.Max(RowNumberColumnWidth, Math.Ceiling(GridFontSize * 4.2));

    internal Typeface CellTypeface { get; private set; }
    internal Typeface NullTypeface { get; private set; }

    public ObservableCollection<ResultRowItem> RowItems { get; } = [];
    public List<ResultGridColumnHeader> Columns { get; } = [];

    // Staging state references provided by ViewModel/host
    internal Dictionary<CellCoordinate, PendingCellEdit>? StagedCellEdits { get; private set; }
    internal HashSet<int>? StagedRowDeletes { get; private set; }
    internal List<PendingRowInsert>? StagedRowInserts { get; private set; }

    public int SelectedRowDisplayIndex { get; private set; } = -1;
    public int SelectedColumnIndex { get; private set; } = -1;

    private ResultRowItem? _editingRow;
    private int _editingColIndex = -1;
    private bool _isBeginningEdit;
    private bool _editorFocused;
    private bool _isOpeningCellViewer;
    private bool _isInlineValueReadOnlyPreview;
    private string? _inlineOriginalText;
    private ScrollViewer? _verticalScrollViewer;
    private bool _isThemeSubscribed;

    internal double TotalContentWidth { get; private set; }
    internal IBrush SurfaceBrush { get; private set; } = Brushes.Transparent;
    internal IBrush AltRowBrush { get; private set; } = Brushes.Transparent;
    internal IBrush SelectedBrush { get; private set; } = Brushes.Transparent;
    internal IBrush DirtyBrush { get; private set; } = Brushes.Transparent;
    internal IBrush InsertedBrush { get; private set; } = Brushes.Transparent;
    internal IBrush DeletedBrush { get; private set; } = Brushes.Transparent;
    internal IBrush HeaderBgBrush { get; private set; } = Brushes.Transparent;
    internal IBrush TextPrimaryBrush { get; private set; } = Brushes.White;
    internal IBrush TextSecondaryBrush { get; private set; } = Brushes.Gray;
    internal IBrush NumberBrush { get; private set; } = Brushes.Gold;
    internal IBrush NullBrush { get; private set; } = Brushes.Gray;
    internal IPen BorderPen { get; private set; } = new Pen(Brushes.Gray, 1);
    internal IPen AccentPen { get; private set; } = new Pen(Brushes.CornflowerBlue, 1.5);
    internal IPen StrikePen { get; private set; } = new Pen(Brushes.Gray, 1);

    public event EventHandler<CellEditCommittedEventArgs>? CellEditCommitted;
    public event EventHandler<ResultRowItem>? ToggleDeleteRowRequested;
    public event EventHandler<ColumnSortRequestedEventArgs>? ColumnSortRequested;
    public event EventHandler<CellViewerRequestedEventArgs>? CellViewerRequested;

    public VirtualizedResultGrid()
    {
        InitializeComponent();
        UpdateTypography(refreshLayout: false);
        RowsListBox.ItemsSource = RowItems;
        RowsListBox.SelectionChanged += OnRowsSelectionChanged;
        RowsListBox.TemplateApplied += (_, _) => AttachVerticalScrollViewer();
        RowsListBox.Loaded += (_, _) => AttachVerticalScrollViewer();
        InlineEditorTextBox.KeyDown += OnInlineEditorKeyDown;
        InlineEditorTextBox.GotFocus += (_, _) => _editorFocused = true;
        InlineEditorTextBox.LostFocus += (_, _) =>
        {
            if (!_isBeginningEdit && !_isOpeningCellViewer && _editorFocused && InlineEditorHost.IsVisible && !InlineExpandButton.IsPointerOver)
                CommitInlineEdit(advanceToNextRow: false);
        };
        InlineExpandButton.Click += OnInlineExpandButtonClick;
        RowsListBox.AddHandler(KeyDownEvent, OnRowsListBoxKeyDown, RoutingStrategies.Tunnel);
        HorizontalScroller.ScrollChanged += (_, e) =>
        {
            if (InlineEditorHost.IsVisible && !_isBeginningEdit)
                CancelInlineEdit();

            if (Math.Abs(e.OffsetDelta.X) > 0.01 || Math.Abs(e.ViewportDelta.X) > 0.01)
                RedrawRows();
        };
        RefreshThemeBrushes(ThemeManager.CurrentPalette);
        BuildContextMenu();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isThemeSubscribed)
        {
            ThemeManager.ThemeChanged += OnThemeChanged;
            _isThemeSubscribed = true;
        }
        RefreshThemeBrushes(ThemeManager.CurrentPalette);
        RebuildHeaders();
        RedrawRows();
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

    private void OnThemeChanged(ThemePalette palette)
    {
        RefreshThemeBrushes(palette);
        RebuildHeaders();
        RedrawRows();
    }

    private void RefreshThemeBrushes(ThemePalette palette)
    {
        SurfaceBrush = new SolidColorBrush(palette.SurfaceBg);
        AltRowBrush = new SolidColorBrush(palette.GridAltRowBg);
        SelectedBrush = new SolidColorBrush(palette.GridSelectedBg);
        DirtyBrush = new SolidColorBrush(palette.GridDirtyBg);
        InsertedBrush = new SolidColorBrush(palette.GridInsertedBg);
        DeletedBrush = new SolidColorBrush(palette.GridDeletedBg);
        HeaderBgBrush = new SolidColorBrush(palette.GridHeaderBg);
        TextPrimaryBrush = new SolidColorBrush(palette.TextPrimary);
        TextSecondaryBrush = new SolidColorBrush(palette.TextSecondary);
        NumberBrush = new SolidColorBrush(palette.SqlNumber);
        NullBrush = new SolidColorBrush(palette.GridNullFg);
        BorderPen = new Pen(new SolidColorBrush(palette.BorderSubtle), 1);
        AccentPen = new Pen(new SolidColorBrush(palette.Accent), 1.5);
        StrikePen = new Pen(TextSecondaryBrush, 1);
    }

    internal void GetHorizontalViewport(out double left, out double right)
    {
        double viewportWidth = HorizontalScroller.Viewport.Width;
        if (viewportWidth <= 0)
        {
            left = 0;
            right = double.MaxValue;
            return;
        }

        double offsetX = HorizontalScroller.Offset.X;
        left = Math.Max(0, offsetX - 60);
        right = offsetX + viewportWidth + 60;
    }

    private void AttachVerticalScrollViewer()
    {
        var sv = RowsListBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (ReferenceEquals(sv, _verticalScrollViewer))
            return;

        if (_verticalScrollViewer is not null)
            _verticalScrollViewer.ScrollChanged -= OnVerticalScrollChanged;

        _verticalScrollViewer = sv;
        if (_verticalScrollViewer is not null)
            _verticalScrollViewer.ScrollChanged += OnVerticalScrollChanged;
    }

    private void OnVerticalScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (InlineEditorHost.IsVisible && !_isBeginningEdit)
            CommitInlineEdit(advanceToNextRow: false);
    }

    private void OnRowsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (RowsListBox.SelectedItem is ResultRowItem row)
        {
            SelectedRowDisplayIndex = row.DisplayRowIndex;
            if (SelectedColumnIndex < 0 && Columns.Count > 0)
                SelectedColumnIndex = 0;
        }
        else
        {
            SelectedRowDisplayIndex = -1;
        }

        RedrawRows();
    }

    public void BindStagingState(
        Dictionary<CellCoordinate, PendingCellEdit>? cellEdits,
        List<PendingRowInsert>? rowInserts,
        HashSet<int>? rowDeletes)
    {
        StagedCellEdits = cellEdits;
        StagedRowInserts = rowInserts;
        StagedRowDeletes = rowDeletes;
        RebuildRows();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ResultProperty)
        {
            CancelInlineEdit();
            SelectedRowDisplayIndex = -1;
            SelectedColumnIndex = -1;
            RebuildAll();
        }
        else if (change.Property == SortColumnProperty
            || change.Property == SortColumnIndexProperty
            || change.Property == SortDescendingProperty
            || change.Property == IsServerSortedProperty)
        {
            RebuildHeaders();
            if (!IsServerSorted)
            {
                CancelInlineEdit();
                RebuildRows();
            }
        }
        else if (change.Property == EditVersionProperty)
        {
            SyncRowsWithStaging();
        }
        else if (change.Property == GridFontFamilyProperty || change.Property == GridFontSizeProperty)
        {
            UpdateTypography(refreshLayout: true);
        }
    }

    private void UpdateTypography(bool refreshLayout)
    {
        var size = Math.Clamp(GridFontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        var family = GridFontFamily ?? FontHelper.BuildFontFamily(null, FontHelper.GridFallbackStack);

        CellTypeface = new Typeface(family);
        NullTypeface = new Typeface(family, FontStyle.Italic);

        InlineEditorTextBox.FontFamily = family;
        InlineEditorTextBox.FontSize = size;
        InlineEditorHost.Height = EffectiveRowHeight;
        HeaderBorder.Height = EffectiveHeaderHeight;

        if (!refreshLayout)
            return;

        CancelInlineEdit();
        RebuildHeaders();
        RebuildRows();
        RowsListBox.InvalidateMeasure();
    }

    public void RebuildAll()
    {
        RebuildColumns();
        RebuildHeaders();
        RebuildRows();
    }

    private void RebuildColumns()
    {
        Columns.Clear();
        var res = Result;
        if (res is null)
            return;

        for (int i = 0; i < res.Columns.Count; i++)
        {
            var col = res.Columns[i];
            var displayType = ColumnTypeHelper.FormatCompactTypeName(col.DataTypeName);
            bool isNumeric = ColumnTypeHelper.IsNumericTypeName(col.DataTypeName);

            // Estimate initial column width & infer numeric type when provider reports generic/empty type
            int sampleCount = Math.Min(res.Rows.Count, 30);
            int maxDataChars = 0;
            bool sawNonNullSample = false;
            bool allSamplesNumeric = true;
            object? firstNonNullSample = null;

            for (int r = 0; r < sampleCount; r++)
            {
                if (i >= res.Rows[r].Length)
                    continue;

                var cellVal = res.Rows[r][i];
                if (cellVal is not null && cellVal is not DBNull)
                {
                    if (!sawNonNullSample)
                    {
                        sawNonNullSample = true;
                        firstNonNullSample = cellVal;
                    }
                    if (!ColumnTypeHelper.IsNumericValue(cellVal))
                        allSamplesNumeric = false;
                }

                var len = DataExporter.FormatCellDisplay(cellVal).Length;
                if (len > maxDataChars) maxDataChars = len;
            }

            if (!isNumeric && ColumnTypeHelper.IsGenericOrEmptyTypeName(col.DataTypeName) && sawNonNullSample && allSamplesNumeric)
            {
                isNumeric = true;
                if (string.IsNullOrEmpty(displayType))
                    displayType = ColumnTypeHelper.FormatCompactTypeName(ColumnTypeHelper.InferTypeNameFromValue(firstNonNullSample));
            }

            int headerChars = col.Name.Length
                + (col.IsPrimaryKey ? 3 : 0)
                + (string.IsNullOrEmpty(displayType) ? 0 : displayType.Length + 1);
            int maxChars = Math.Max(headerChars, maxDataChars);

            double charWidth = 8.2 * (GridFontSize / AppSettings.DefaultResultGridFontSize);
            double width = Math.Clamp(maxChars * charWidth + 44, 100, 420);
            Columns.Add(new ResultGridColumnHeader
            {
                Ordinal = i,
                Name = col.Name,
                DataType = col.DataTypeName,
                DisplayDataType = displayType,
                IsNumeric = isNumeric,
                IsPrimaryKey = col.IsPrimaryKey,
                IsReadOnly = col.IsReadOnly,
                Width = width
            });
        }
    }

    private void RebuildHeaders()
    {
        HeaderPanel.Children.Clear();
        if (Columns.Count == 0)
            return;

        var headerFontFamily = GridFontFamily ?? FontHelper.BuildFontFamily(null, FontHelper.GridFallbackStack);
        double headerFontSize = Math.Max(9.5, GridFontSize - 0.5);

        // Corner cell (#)
        HeaderPanel.Children.Add(new Border
        {
            Width = EffectiveRowNumberColumnWidth,
            BorderBrush = Application.Current?.FindResource("BorderSubtleBrush") as IBrush ?? Brushes.Gray,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new TextBlock
            {
                Text = "#",
                FontFamily = headerFontFamily,
                FontSize = headerFontSize,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Application.Current?.FindResource("TextSecondaryBrush") as IBrush ?? Brushes.Gray
            }
        });

        for (int i = 0; i < Columns.Count; i++)
        {
            var col = Columns[i];
            HeaderPanel.Children.Add(CreateHeaderCell(col));
        }

        UpdateTotalContentWidth();
    }

    private Control CreateHeaderCell(ResultGridColumnHeader col)
    {
        var headerFontFamily = GridFontFamily ?? FontHelper.BuildFontFamily(null, FontHelper.GridFallbackStack);
        double headerFontSize = Math.Max(9.5, GridFontSize - 0.5);
        var textPrimaryBrush = Application.Current?.FindResource("TextPrimaryBrush") as IBrush ?? Brushes.White;
        var textSecondaryBrush = Application.Current?.FindResource("TextSecondaryBrush") as IBrush ?? Brushes.Gray;
        var accentBrush = Application.Current?.FindResource("AccentBrush") as IBrush ?? Brushes.CornflowerBlue;

        var container = new Grid
        {
            Width = col.Width,
            ColumnDefinitions = new ColumnDefinitions("*,Auto,5")
        };

        bool isSortedColumn = SortColumnIndex >= 0
            ? SortColumnIndex == col.Ordinal
            : (!string.IsNullOrEmpty(SortColumn) && string.Equals(SortColumn, col.Name, StringComparison.OrdinalIgnoreCase));
        bool isSortedAsc = isSortedColumn && !SortDescending;
        bool isSortedDesc = isSortedColumn && SortDescending;

        var headerLabelGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto")
        };

        if (col.IsPrimaryKey)
        {
            var pkText = new TextBlock
            {
                Text = "🔑",
                FontFamily = headerFontFamily,
                FontSize = Math.Max(9, headerFontSize - 1),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = textPrimaryBrush
            };
            Grid.SetColumn(pkText, 0);
            headerLabelGrid.Children.Add(pkText);
        }

        var nameText = new TextBlock
        {
            Text = col.Name,
            FontFamily = headerFontFamily,
            FontSize = headerFontSize,
            FontWeight = FontWeight.SemiBold,
            Foreground = textPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(nameText, 1);
        headerLabelGrid.Children.Add(nameText);

        if (!string.IsNullOrEmpty(col.DisplayDataType))
        {
            var typeText = new TextBlock
            {
                Text = col.DisplayDataType,
                FontFamily = headerFontFamily,
                FontSize = Math.Max(8.5, headerFontSize - 2),
                FontWeight = FontWeight.Medium,
                Foreground = textSecondaryBrush,
                Opacity = 0.72,
                Margin = new Thickness(6, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(typeText, 2);
            headerLabelGrid.Children.Add(typeText);
        }

        var typeInfo = string.IsNullOrWhiteSpace(col.DataType) ? col.DisplayDataType : col.DataType;
        var labelBorder = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 0, 4, 0),
            ClipToBounds = true,
            Child = headerLabelGrid
        };
        ToolTip.SetTip(
            labelBorder,
            $"{col.Name}{(string.IsNullOrWhiteSpace(typeInfo) ? "" : $" ({typeInfo})")}{(col.IsPrimaryKey ? " • Primary Key" : "")}{(col.IsReadOnly ? " • Read-only" : "")}");

        var upChevron = CreateSortChevron(
            "M1.5,4.5 L5,1 L8.5,4.5",
            isSortedAsc ? accentBrush : textSecondaryBrush,
            isSortedAsc ? 1.7 : 1.3,
            isSortedAsc ? 1.0 : (isSortedDesc ? 0.22 : 0.6));

        var downChevron = CreateSortChevron(
            "M1.5,7.5 L5,11 L8.5,7.5",
            isSortedDesc ? accentBrush : textSecondaryBrush,
            isSortedDesc ? 1.7 : 1.3,
            isSortedDesc ? 1.0 : (isSortedAsc ? 0.22 : 0.6));

        var sortGlyph = new Grid
        {
            Width = 10,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        sortGlyph.Children.Add(upChevron);
        sortGlyph.Children.Add(downChevron);

        var sortBtn = new Button
        {
            Content = sortGlyph,
            VerticalAlignment = VerticalAlignment.Center
        };
        sortBtn.Classes.Add("grid-sort-btn");
        if (isSortedColumn)
            sortBtn.Classes.Add("sorted");

        ToolTip.SetTip(
            sortBtn,
            isSortedAsc
                ? $"Sorted ascending by {col.Name} (click to sort descending)"
                : isSortedDesc
                    ? $"Sorted descending by {col.Name} (click to clear sort)"
                    : $"Sort by {col.Name}");

        sortBtn.Click += (_, _) =>
        {
            if (!isSortedColumn)
                ColumnSortRequested?.Invoke(this, new ColumnSortRequestedEventArgs(col.Ordinal, col.Name, Descending: false));
            else if (!SortDescending)
                ColumnSortRequested?.Invoke(this, new ColumnSortRequestedEventArgs(col.Ordinal, col.Name, Descending: true));
            else
                ColumnSortRequested?.Invoke(this, new ColumnSortRequestedEventArgs(-1, null, Descending: false));
        };

        var thumb = new Thumb
        {
            Width = 5,
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Background = Brushes.Transparent,
            BorderBrush = Application.Current?.FindResource("BorderSubtleBrush") as IBrush ?? Brushes.Gray,
            BorderThickness = new Thickness(0, 0, 1, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        thumb.DragDelta += (_, e) =>
        {
            var next = Math.Clamp(col.Width + e.Vector.X, 65, 700);
            col.Width = next;
            container.Width = next;
            UpdateTotalContentWidth();
            RedrawRows();
        };

        Grid.SetColumn(labelBorder, 0);
        Grid.SetColumn(sortBtn, 1);
        Grid.SetColumn(thumb, 2);
        container.Children.Add(labelBorder);
        container.Children.Add(sortBtn);
        container.Children.Add(thumb);
        return container;
    }

    private static Avalonia.Controls.Shapes.Path CreateSortChevron(
        string geometryData,
        IBrush stroke,
        double strokeThickness,
        double opacity)
    {
        return new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(geometryData),
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Opacity = opacity
        };
    }

    private void UpdateTotalContentWidth()
    {
        double total = EffectiveRowNumberColumnWidth;
        for (int i = 0; i < Columns.Count; i++)
            total += Columns[i].Width;

        TotalContentWidth = total;
        HeaderPanel.Width = total;
        RowsListBox.Width = total;
    }

    public void RebuildRows()
    {
        RowItems.Clear();
        SelectedRowDisplayIndex = -1;
        var res = Result;
        if (res is null)
            return;

        int sortColIdx = -1;
        if (!IsServerSorted)
        {
            if (SortColumnIndex >= 0 && SortColumnIndex < Columns.Count)
            {
                sortColIdx = SortColumnIndex;
            }
            else if (!string.IsNullOrEmpty(SortColumn))
            {
                sortColIdx = Columns.FindIndex(c => string.Equals(c.Name, SortColumn, StringComparison.OrdinalIgnoreCase));
            }
        }

        int displayIdx = 0;
        if (sortColIdx >= 0 && res.Rows.Count > 1)
        {
            var sortedIndices = ResultRowSorter.GetSortedRowIndices(
                res,
                sortColIdx,
                SortDescending,
                sourceRowIdx => GetEffectiveSourceValue(res, sourceRowIdx, sortColIdx));

            for (int i = 0; i < sortedIndices.Length; i++)
            {
                int srcIdx = sortedIndices[i];
                RowItems.Add(new ResultRowItem
                {
                    DisplayRowIndex = displayIdx++,
                    SourceRowIndex = srcIdx,
                    IsInserted = false,
                    Values = res.Rows[srcIdx],
                    Owner = this
                });
            }
        }
        else
        {
            for (int i = 0; i < res.Rows.Count; i++)
            {
                RowItems.Add(new ResultRowItem
                {
                    DisplayRowIndex = displayIdx++,
                    SourceRowIndex = i,
                    IsInserted = false,
                    Values = res.Rows[i],
                    Owner = this
                });
            }
        }

        if (StagedRowInserts is not null)
        {
            foreach (var ins in StagedRowInserts)
            {
                RowItems.Add(new ResultRowItem
                {
                    DisplayRowIndex = displayIdx++,
                    SourceRowIndex = ins.TempRowIndex,
                    IsInserted = true,
                    Values = ins.Values,
                    Owner = this
                });
            }
        }

        RedrawRows();
    }

    private object? GetEffectiveSourceValue(QueryResult res, int sourceRowIndex, int colIndex)
    {
        if (StagedCellEdits is not null &&
            StagedCellEdits.TryGetValue(new CellCoordinate(sourceRowIndex, colIndex), out var edit))
        {
            return edit.IsNull ? null : edit.NewValue;
        }

        var row = res.Rows[sourceRowIndex];
        var val = colIndex < row.Length ? row[colIndex] : null;
        return val is DBNull ? null : val;
    }

    private void SyncRowsWithStaging()
    {
        var res = Result;
        if (res is null)
        {
            if (RowItems.Count > 0)
                RowItems.Clear();
            return;
        }

        int baseCount = 0;
        while (baseCount < RowItems.Count && !RowItems[baseCount].IsInserted)
            baseCount++;

        // If base row count changed or there are base rows after inserted rows, fall back to full rebuild
        if (baseCount != res.Rows.Count)
        {
            RebuildRows();
            return;
        }

        var stagedInserts = StagedRowInserts;
        var stagedIds = stagedInserts is null
            ? new HashSet<int>()
            : stagedInserts.Select(i => i.TempRowIndex).ToHashSet();

        // Remove inserted rows that are no longer staged
        for (int i = RowItems.Count - 1; i >= baseCount; i--)
        {
            if (!stagedIds.Contains(RowItems[i].SourceRowIndex))
                RowItems.RemoveAt(i);
        }

        // Re-index existing inserted rows
        for (int i = baseCount; i < RowItems.Count; i++)
            RowItems[i].DisplayRowIndex = i;

        // Append newly added inserts
        ResultRowItem? newlyAddedInsert = null;
        if (stagedInserts is not null)
        {
            var existingIds = new HashSet<int>();
            for (int i = baseCount; i < RowItems.Count; i++)
                existingIds.Add(RowItems[i].SourceRowIndex);

            foreach (var ins in stagedInserts)
            {
                if (existingIds.Contains(ins.TempRowIndex))
                    continue;

                var item = new ResultRowItem
                {
                    DisplayRowIndex = RowItems.Count,
                    SourceRowIndex = ins.TempRowIndex,
                    IsInserted = true,
                    Values = ins.Values,
                    Owner = this
                };
                RowItems.Add(item);
                newlyAddedInsert = item;
            }
        }

        if (RowsListBox.SelectedItem is ResultRowItem selected)
            SelectedRowDisplayIndex = selected.DisplayRowIndex;

        RedrawRows();

        if (newlyAddedInsert is not null && IsEditable && TryFindPreferredInsertColumn(out int editCol))
        {
            SelectCell(newlyAddedInsert, editCol);
            RowsListBox.ScrollIntoView(newlyAddedInsert);
            EnsureColumnVisible(editCol);
            Dispatcher.UIThread.Post(() =>
            {
                if (RowItems.Contains(newlyAddedInsert))
                    BeginInlineEdit(newlyAddedInsert, editCol);
            }, DispatcherPriority.Loaded);
        }
    }

    public void RedrawRows()
    {
        foreach (var ctrl in RowsListBox.GetVisualDescendants().OfType<ResultRowControl>())
            ctrl.InvalidateVisual();
    }

    internal void SelectCell(ResultRowItem row, int colIndex)
    {
        SelectedRowDisplayIndex = row.DisplayRowIndex;
        SelectedColumnIndex = colIndex;
        RowsListBox.SelectedItem = row;
        RedrawRows();
    }

    private ResultRowControl? FindRowControl(ResultRowItem row)
    {
        return RowsListBox.GetVisualDescendants()
            .OfType<ResultRowControl>()
            .FirstOrDefault(c => ReferenceEquals(c.RowItem, row));
    }

    private void EnsureColumnVisible(int colIndex)
    {
        if (colIndex < 0 || colIndex >= Columns.Count)
            return;

        double viewportWidth = HorizontalScroller.Viewport.Width;
        if (viewportWidth <= 0)
            return;

        double colStart = colIndex == 0 ? 0 : EffectiveRowNumberColumnWidth;
        double colLeftWithRowNum = EffectiveRowNumberColumnWidth;
        for (int i = 0; i < colIndex; i++)
            colLeftWithRowNum += Columns[i].Width;
        if (colIndex > 0)
            colStart = colLeftWithRowNum;
        double colEnd = colLeftWithRowNum + Columns[colIndex].Width;

        var offset = HorizontalScroller.Offset;
        if (colStart < offset.X)
            HorizontalScroller.Offset = new Vector(colStart, offset.Y);
        else if (colEnd > offset.X + viewportWidth)
            HorizontalScroller.Offset = new Vector(Math.Max(0, colEnd - viewportWidth), offset.Y);
    }

    internal void BeginInlineEdit(ResultRowItem row, int colIndex, Control? rowControl = null)
    {
        if (!IsEditable || colIndex < 0 || colIndex >= Columns.Count)
            return;

        if (Columns[colIndex].IsReadOnly || IsRowDeleted(row))
            return;

        if (InlineEditorHost.IsVisible)
            CommitInlineEdit(advanceToNextRow: false);

        SelectCell(row, colIndex);
        EnsureColumnVisible(colIndex);

        rowControl ??= FindRowControl(row);
        if (rowControl is null)
        {
            RowsListBox.ScrollIntoView(row);
            Dispatcher.UIThread.Post(() =>
            {
                var ctrl = FindRowControl(row);
                if (ctrl is not null)
                    ShowInlineEditorCore(row, colIndex, ctrl);
            }, DispatcherPriority.Loaded);
            return;
        }

        ShowInlineEditorCore(row, colIndex, rowControl);
    }

    private void ShowInlineEditorCore(ResultRowItem row, int colIndex, Control rowControl)
    {
        if (!IsEditable || colIndex < 0 || colIndex >= Columns.Count)
            return;

        if (Columns[colIndex].IsReadOnly || IsRowDeleted(row))
            return;

        double x = EffectiveRowNumberColumnWidth;
        for (int i = 0; i < colIndex; i++)
            x += Columns[i].Width;

        // Convert rowControl top-left into grid local coordinates
        var origin = rowControl.TranslatePoint(new Point(0, 0), this);
        if (origin is null)
            return;

        double cellWidth = Columns[colIndex].Width;
        var currentVal = GetEffectiveValue(row, colIndex, out bool isNull);
        bool isImage = CellContentInspector.TryDetectImage(currentVal, out _);

        _editingRow = row;
        _editingColIndex = colIndex;
        _isBeginningEdit = true;
        _editorFocused = false;
        _isOpeningCellViewer = false;

        InlineExpandEditorIcon.IsVisible = !isImage;
        InlineExpandImageIcon.IsVisible = isImage;
        ToolTip.SetTip(
            InlineExpandButton,
            isImage ? "Open Image Viewer (Ctrl+Shift+E)" : "Open in Cell Editor (Ctrl+Shift+E)");

        if (currentVal is byte[] bytes && (isImage || bytes.Length > 16384))
        {
            _isInlineValueReadOnlyPreview = true;
            _inlineOriginalText = null;
            InlineEditorTextBox.IsReadOnly = true;
            InlineEditorTextBox.Text = CellContentInspector.FormatGridCellPreview(currentVal, 200);
        }
        else
        {
            _isInlineValueReadOnlyPreview = false;
            InlineEditorTextBox.IsReadOnly = false;
            var fullText = isNull ? string.Empty : DataExporter.FormatCellDisplay(currentVal);
            _inlineOriginalText = fullText;
            InlineEditorTextBox.Text = fullText;
        }

        double left = origin.Value.X + x;
        double editorWidth = Math.Max(cellWidth, 96);
        if (Bounds.Width > 0 && left + editorWidth > Bounds.Width)
            editorWidth = Math.Max(48, Bounds.Width - Math.Max(0, left));

        InlineEditorHost.Margin = new Thickness(left, origin.Value.Y, 0, 0);
        InlineEditorHost.Width = editorWidth;
        InlineEditorHost.Height = EffectiveRowHeight;
        InlineEditorTextBox.TextAlignment = Columns[colIndex].IsNumeric ? TextAlignment.Right : TextAlignment.Left;
        InlineEditorHost.IsVisible = true;

        Dispatcher.UIThread.Post(() =>
        {
            if (!InlineEditorHost.IsVisible || !ReferenceEquals(_editingRow, row) || _editingColIndex != colIndex)
            {
                _isBeginningEdit = false;
                return;
            }

            InlineEditorTextBox.Focus();
            InlineEditorTextBox.SelectAll();
            _isBeginningEdit = false;
        }, DispatcherPriority.Input);
    }

    internal object? GetEffectiveValue(ResultRowItem row, int colIndex, out bool isNull)
    {
        if (!row.IsInserted && StagedCellEdits is not null &&
            StagedCellEdits.TryGetValue(new CellCoordinate(row.SourceRowIndex, colIndex), out var edit))
        {
            isNull = edit.IsNull;
            return edit.IsNull ? null : edit.NewValue;
        }

        var val = colIndex < row.Values.Length ? row.Values[colIndex] : null;
        isNull = val is null || val is DBNull;
        return isNull ? null : val;
    }

    internal bool IsCellDirty(ResultRowItem row, int colIndex)
    {
        return !row.IsInserted
            && StagedCellEdits is not null
            && StagedCellEdits.ContainsKey(new CellCoordinate(row.SourceRowIndex, colIndex));
    }

    internal bool IsRowDeleted(ResultRowItem row)
    {
        return !row.IsInserted
            && StagedRowDeletes is not null
            && StagedRowDeletes.Contains(row.SourceRowIndex);
    }

    private void CommitInlineEdit(bool advanceToNextRow)
    {
        if (!InlineEditorHost.IsVisible || _editingRow is null || _editingColIndex < 0)
            return;

        var row = _editingRow;
        int col = _editingColIndex;
        bool readOnlyPreview = _isInlineValueReadOnlyPreview;
        var text = InlineEditorTextBox.Text;

        CancelInlineEdit();

        if (!readOnlyPreview)
            CellEditCommitted?.Invoke(this, new CellEditCommittedEventArgs(row, col, text, SetNull: false));

        if (advanceToNextRow)
        {
            int nextRowIdx = row.DisplayRowIndex + 1;
            if (nextRowIdx >= 0 && nextRowIdx < RowItems.Count)
            {
                var nextRow = RowItems[nextRowIdx];
                SelectCell(nextRow, col);
                RowsListBox.ScrollIntoView(nextRow);
            }
            else
            {
                SelectCell(row, col);
            }
            FocusGrid();
        }
        else
        {
            RedrawRows();
        }
    }

    private void CancelInlineEdit()
    {
        InlineEditorHost.IsVisible = false;
        InlineEditorTextBox.IsReadOnly = false;
        _editingRow = null;
        _editingColIndex = -1;
        _isBeginningEdit = false;
        _editorFocused = false;
        _isOpeningCellViewer = false;
        _isInlineValueReadOnlyPreview = false;
        _inlineOriginalText = null;
    }

    private void OnInlineExpandButtonClick(object? sender, RoutedEventArgs e)
    {
        RequestCellViewerFromInlineEditor();
    }

    private void RequestCellViewerFromInlineEditor()
    {
        if (!InlineEditorHost.IsVisible || _editingRow is null || _editingColIndex < 0)
            return;

        var row = _editingRow;
        int col = _editingColIndex;
        string? draftText = !_isInlineValueReadOnlyPreview
            && !string.Equals(InlineEditorTextBox.Text, _inlineOriginalText, StringComparison.Ordinal)
                ? InlineEditorTextBox.Text
                : null;

        _isOpeningCellViewer = true;
        CancelInlineEdit();
        RequestCellViewer(row, col, draftText);
    }

    internal void RequestCellViewer(ResultRowItem row, int colIndex, string? draftText = null)
    {
        if (colIndex < 0 || colIndex >= Columns.Count)
            return;

        var col = Columns[colIndex];
        var val = GetEffectiveValue(row, colIndex, out bool isNull);
        bool canEdit = IsEditable && !col.IsReadOnly && !IsRowDeleted(row);

        CellViewerRequested?.Invoke(
            this,
            new CellViewerRequestedEventArgs(
                row,
                colIndex,
                col.Name,
                col.DataType,
                val,
                isNull,
                draftText,
                canEdit));
    }

    public void FocusGrid()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (RowsListBox.SelectedItem is ResultRowItem row
                && RowsListBox.ContainerFromItem(row) is Control container)
            {
                container.Focus();
            }
            else
            {
                RowsListBox.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private bool TryFindPreferredInsertColumn(out int colIndex)
    {
        for (int i = 0; i < Columns.Count; i++)
        {
            if (!Columns[i].IsReadOnly && !Columns[i].IsPrimaryKey)
            {
                colIndex = i;
                return true;
            }
        }

        for (int i = 0; i < Columns.Count; i++)
        {
            if (!Columns[i].IsReadOnly)
            {
                colIndex = i;
                return true;
            }
        }

        colIndex = -1;
        return false;
    }

    private bool TryFindNextEditableCell(
        ResultRowItem startRow,
        int startCol,
        bool backwards,
        out ResultRowItem nextRow,
        out int nextCol)
    {
        nextRow = startRow;
        nextCol = startCol;

        if (RowItems.Count == 0 || Columns.Count == 0)
            return false;

        int totalCells = RowItems.Count * Columns.Count;
        int rowIdx = Math.Clamp(startRow.DisplayRowIndex, 0, RowItems.Count - 1);
        int colIdx = Math.Clamp(startCol, 0, Columns.Count - 1);
        int step = backwards ? -1 : 1;

        for (int i = 0; i < totalCells; i++)
        {
            colIdx += step;
            if (colIdx >= Columns.Count)
            {
                colIdx = 0;
                rowIdx++;
                if (rowIdx >= RowItems.Count)
                    return false;
            }
            else if (colIdx < 0)
            {
                colIdx = Columns.Count - 1;
                rowIdx--;
                if (rowIdx < 0)
                    return false;
            }

            var candidateRow = RowItems[rowIdx];
            if (!Columns[colIdx].IsReadOnly && !IsRowDeleted(candidateRow))
            {
                nextRow = candidateRow;
                nextCol = colIdx;
                return true;
            }
        }

        return false;
    }

    private void OnInlineEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.E
            && e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            RequestCellViewerFromInlineEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            CommitInlineEdit(advanceToNextRow: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && _editingRow is not null && _editingColIndex >= 0)
        {
            var currentRow = _editingRow;
            int currentCol = _editingColIndex;
            bool backwards = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            CommitInlineEdit(advanceToNextRow: false);

            if (TryFindNextEditableCell(currentRow, currentCol, backwards, out var nextRow, out int nextCol))
                BeginInlineEdit(nextRow, nextCol);
            else
                FocusGrid();

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelInlineEdit();
            FocusGrid();
            e.Handled = true;
        }
    }

    private void OnRowsListBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (InlineEditorHost.IsVisible)
            return;

        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            _ = CopySelectedCellAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.E
            && e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && RowsListBox.SelectedItem is ResultRowItem viewRow
            && SelectedColumnIndex >= 0)
        {
            RequestCellViewer(viewRow, SelectedColumnIndex);
            e.Handled = true;
        }
        else if ((e.Key == Key.F2 || (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None))
            && RowsListBox.SelectedItem is ResultRowItem row)
        {
            int targetCol = SelectedColumnIndex >= 0
                ? SelectedColumnIndex
                : (TryFindPreferredInsertColumn(out int firstCol) ? firstCol : (Columns.Count > 0 ? 0 : -1));
            if (targetCol >= 0)
            {
                if (IsEditable && !Columns[targetCol].IsReadOnly && !IsRowDeleted(row))
                    BeginInlineEdit(row, targetCol);
                else
                    RequestCellViewer(row, targetCol);
            }
            e.Handled = true;
        }
        else if (RowItems.Count > 0 && Columns.Count > 0 && TryMapNavigationCommand(e.Key, e.KeyModifiers, out var navCommand))
        {
            int currentRow = RowsListBox.SelectedItem is ResultRowItem sel ? sel.DisplayRowIndex : 0;
            int currentCol = SelectedColumnIndex;
            int pageSize = _verticalScrollViewer is not null && _verticalScrollViewer.Viewport.Height > 0
                ? Math.Max(1, (int)Math.Floor(_verticalScrollViewer.Viewport.Height / EffectiveRowHeight) - 1)
                : 10;

            var (nextRow, nextCol) = ResultGridNavigationHelper.ComputeNextCell(
                currentRow,
                currentCol,
                RowItems.Count,
                Columns.Count,
                navCommand,
                pageSize);

            if (nextRow >= 0 && nextCol >= 0)
            {
                var targetRow = RowItems[nextRow];
                RowsListBox.ScrollIntoView(targetRow);
                SelectCell(targetRow, nextCol);
                EnsureColumnVisible(nextCol);

                if (RowsListBox.ContainerFromItem(targetRow) is Control container)
                    container.Focus();
                else
                    FocusGrid();
            }

            e.Handled = true;
        }
    }

    private static bool TryMapNavigationCommand(Key key, KeyModifiers modifiers, out GridNavigationCommand command)
    {
        if (modifiers == KeyModifiers.Control)
        {
            if (key == Key.Home) { command = GridNavigationCommand.GridStart; return true; }
            if (key == Key.End) { command = GridNavigationCommand.GridEnd; return true; }
        }

        if (modifiers == KeyModifiers.None)
        {
            switch (key)
            {
                case Key.Left: command = GridNavigationCommand.Left; return true;
                case Key.Right: command = GridNavigationCommand.Right; return true;
                case Key.Up: command = GridNavigationCommand.Up; return true;
                case Key.Down: command = GridNavigationCommand.Down; return true;
                case Key.Home: command = GridNavigationCommand.RowStart; return true;
                case Key.End: command = GridNavigationCommand.RowEnd; return true;
                case Key.PageUp: command = GridNavigationCommand.PageUp; return true;
                case Key.PageDown: command = GridNavigationCommand.PageDown; return true;
            }
        }

        command = default;
        return false;
    }

    private void BuildContextMenu()
    {
        var copyCell = new MenuItem { Header = "Copy Cell" };
        copyCell.Click += async (_, _) => await CopySelectedCellAsync();

        var copyRowCsv = new MenuItem { Header = "Copy Row as CSV" };
        copyRowCsv.Click += async (_, _) => await CopySelectedRowCsvAsync();

        var copyRowJson = new MenuItem { Header = "Copy Row as JSON" };
        copyRowJson.Click += async (_, _) => await CopySelectedRowJsonAsync();

        var viewCell = new MenuItem { Header = "Open in Cell Editor..." };
        viewCell.Click += (_, _) =>
        {
            if (RowsListBox.SelectedItem is not ResultRowItem row || SelectedColumnIndex < 0)
                return;
            int col = SelectedColumnIndex;
            Dispatcher.UIThread.Post(() => RequestCellViewer(row, col), DispatcherPriority.Background);
        };

        var editCell = new MenuItem { Header = "Edit Cell (F2)" };
        editCell.Click += (_, _) =>
        {
            if (!IsEditable || RowsListBox.SelectedItem is not ResultRowItem row || SelectedColumnIndex < 0)
                return;
            int col = SelectedColumnIndex;
            Dispatcher.UIThread.Post(() => BeginInlineEdit(row, col), DispatcherPriority.Background);
        };

        var setNull = new MenuItem { Header = "Set Cell to NULL" };
        setNull.Click += (_, _) =>
        {
            if (!IsEditable || RowsListBox.SelectedItem is not ResultRowItem row || SelectedColumnIndex < 0)
                return;
            if (Columns[SelectedColumnIndex].IsReadOnly || IsRowDeleted(row))
                return;
            CellEditCommitted?.Invoke(this, new CellEditCommittedEventArgs(row, SelectedColumnIndex, null, SetNull: true));
            RedrawRows();
        };

        var deleteRow = new MenuItem { Header = "Toggle Delete Row" };
        deleteRow.Click += (_, _) =>
        {
            if (!IsEditable || RowsListBox.SelectedItem is not ResultRowItem row)
                return;
            ToggleDeleteRowRequested?.Invoke(this, row);
            RedrawRows();
        };

        var menu = new ContextMenu();
        menu.Items.Add(copyCell);
        menu.Items.Add(copyRowCsv);
        menu.Items.Add(copyRowJson);
        menu.Items.Add(new Separator());
        menu.Items.Add(viewCell);
        menu.Items.Add(editCell);
        menu.Items.Add(setNull);
        menu.Items.Add(deleteRow);

        menu.Opening += (_, _) =>
        {
            var row = RowsListBox.SelectedItem as ResultRowItem;
            bool hasRow = row is not null;
            bool hasCell = hasRow && SelectedColumnIndex >= 0 && SelectedColumnIndex < Columns.Count;
            bool canEditCell = IsEditable && hasCell && row is not null && !IsRowDeleted(row) && !Columns[SelectedColumnIndex].IsReadOnly;
            bool isImage = hasCell && row is not null && CellContentInspector.TryDetectImage(GetEffectiveValue(row, SelectedColumnIndex, out _), out _);
            copyCell.IsEnabled = hasCell;
            copyRowCsv.IsEnabled = hasRow;
            copyRowJson.IsEnabled = hasRow;
            viewCell.IsEnabled = hasCell;
            viewCell.Header = isImage
                ? "View Image..."
                : (canEditCell ? "Open in Cell Editor..." : "View Cell Content...");
            editCell.IsEnabled = canEditCell;
            setNull.IsEnabled = canEditCell;
            deleteRow.IsEnabled = IsEditable && hasRow;
        };

        RowsListBox.ContextMenu = menu;
    }

    private async Task CopySelectedCellAsync()
    {
        if (RowsListBox.SelectedItem is not ResultRowItem row || SelectedColumnIndex < 0)
            return;

        var val = GetEffectiveValue(row, SelectedColumnIndex, out bool isNull);
        var text = isNull ? "NULL" : DataExporter.FormatCellDisplay(val);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    private async Task CopySelectedRowCsvAsync()
    {
        if (Result is null || RowsListBox.SelectedItem is not ResultRowItem row)
            return;

        var values = ResolveEffectiveRowArray(row);
        var csv = DataExporter.RowToCsv(Result, values, CsvExportOptions);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(csv);
    }

    private async Task CopySelectedRowJsonAsync()
    {
        if (Result is null || RowsListBox.SelectedItem is not ResultRowItem row)
            return;

        var values = ResolveEffectiveRowArray(row);
        var json = DataExporter.RowToJson(Result, values);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(json);
    }

    private object?[] ResolveEffectiveRowArray(ResultRowItem row)
    {
        var arr = new object?[Columns.Count];
        for (int i = 0; i < Columns.Count; i++)
            arr[i] = GetEffectiveValue(row, i, out _);
        return arr;
    }
}

public sealed class ResultRowControl : Control
{
    public static readonly StyledProperty<ResultRowItem?> RowItemProperty =
        AvaloniaProperty.Register<ResultRowControl, ResultRowItem?>(nameof(RowItem));

    public ResultRowItem? RowItem
    {
        get => GetValue(RowItemProperty);
        set => SetValue(RowItemProperty, value);
    }

    static ResultRowControl()
    {
        AffectsRender<ResultRowControl>(RowItemProperty);
        AffectsMeasure<ResultRowControl>(RowItemProperty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var item = RowItem;
        if (item is null)
            return new Size(0, VirtualizedResultGrid.RowHeight);

        return new Size(item.Owner.TotalContentWidth, item.Owner.EffectiveRowHeight);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var item = RowItem;
        if (item is null)
            return;

        var pos = e.GetPosition(this);
        int colIndex = HitTestColumn(item.Owner, pos.X);
        var props = e.GetCurrentPoint(this).Properties;

        if (props.IsLeftButtonPressed || props.IsRightButtonPressed)
            item.Owner.SelectCell(item, colIndex);

        if (e.ClickCount == 2 && props.IsLeftButtonPressed && colIndex >= 0)
        {
            if (item.Owner.IsEditable && !item.Owner.Columns[colIndex].IsReadOnly && !item.Owner.IsRowDeleted(item))
                item.Owner.BeginInlineEdit(item, colIndex, this);
            else
                item.Owner.RequestCellViewer(item, colIndex);
            e.Handled = true;
        }
    }

    private static int HitTestColumn(VirtualizedResultGrid grid, double x)
    {
        double cursor = grid.EffectiveRowNumberColumnWidth;
        if (x < cursor)
            return -1;

        for (int i = 0; i < grid.Columns.Count; i++)
        {
            double w = grid.Columns[i].Width;
            if (x <= cursor + w)
                return i;
            cursor += w;
        }
        return -1;
    }

    public override void Render(DrawingContext context)
    {
        var item = RowItem;
        if (item is null)
            return;

        var grid = item.Owner;
        double h = Bounds.Height > 0 ? Bounds.Height : grid.EffectiveRowHeight;
        double rowNumWidth = grid.EffectiveRowNumberColumnWidth;
        double totalW = grid.TotalContentWidth;
        double fontSize = Math.Clamp(grid.GridFontSize, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        double rowNumFontSize = Math.Max(9, fontSize - 1);

        bool isRowSelected = grid.SelectedRowDisplayIndex == item.DisplayRowIndex;
        bool isDeleted = grid.IsRowDeleted(item);

        // Row background
        IBrush rowBgBrush = item.IsInserted
            ? grid.InsertedBrush
            : isDeleted
                ? grid.DeletedBrush
                : isRowSelected
                    ? grid.SelectedBrush
                    : (item.DisplayRowIndex % 2 == 1 ? grid.AltRowBrush : grid.SurfaceBrush);

        context.FillRectangle(rowBgBrush, new Rect(0, 0, totalW, h));

        var borderPen = grid.BorderPen;
        var textPrimaryBrush = grid.TextPrimaryBrush;
        var textSecondaryBrush = grid.TextSecondaryBrush;
        var numberBrush = grid.NumberBrush;
        var nullBrush = grid.NullBrush;
        var dirtyBrush = grid.DirtyBrush;
        var accentPen = grid.AccentPen;
        var strikePen = grid.StrikePen;

        // Row number cell
        context.FillRectangle(grid.HeaderBgBrush, new Rect(0, 0, rowNumWidth, h));
        var rowLabel = item.IsInserted ? "+" : (item.DisplayRowIndex + 1).ToString(CultureInfo.InvariantCulture);
        var rowNumText = new FormattedText(rowLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, grid.CellTypeface, rowNumFontSize, textSecondaryBrush);
        double numX = Math.Max(4, (rowNumWidth - rowNumText.Width) / 2);
        context.DrawText(rowNumText, new Point(numX, (h - rowNumText.Height) / 2));
        context.DrawLine(borderPen, new Point(rowNumWidth, 0), new Point(rowNumWidth, h));

        grid.GetHorizontalViewport(out double viewLeft, out double viewRight);

        // Data cells (with horizontal viewport culling)
        double x = rowNumWidth;
        for (int c = 0; c < grid.Columns.Count; c++)
        {
            double colW = grid.Columns[c].Width;
            if (x + colW < viewLeft)
            {
                x += colW;
                continue;
            }
            if (x > viewRight)
                break;

            bool isNumericCol = grid.Columns[c].IsNumeric;
            var cellRect = new Rect(x, 0, colW, h);

            if (!isDeleted && grid.IsCellDirty(item, c))
                context.FillRectangle(dirtyBrush, cellRect);

            if (isRowSelected && grid.SelectedColumnIndex == c)
                context.DrawRectangle(accentPen, new Rect(x + 1, 1, Math.Max(1, colW - 2), Math.Max(1, h - 2)));

            var val = grid.GetEffectiveValue(item, c, out bool isNull);
            var display = isNull ? "NULL" : CellContentInspector.FormatGridCellPreview(val, 200);

            var cellBrush = isNull
                ? nullBrush
                : (isNumericCol ? numberBrush : textPrimaryBrush);

            var ft = new FormattedText(
                display,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isNull ? grid.NullTypeface : grid.CellTypeface,
                fontSize,
                cellBrush)
            {
                MaxTextWidth = Math.Max(4, colW - 14),
                MaxTextHeight = h,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };

            double textY = (h - ft.Height) / 2;
            double textX = isNumericCol
                ? Math.Max(x + 7, x + colW - 7 - ft.Width)
                : x + 7;
            context.DrawText(ft, new Point(textX, textY));

            if (isDeleted)
                context.DrawLine(strikePen, new Point(x + 6, h / 2), new Point(x + colW - 6, h / 2));

            x += colW;
            context.DrawLine(borderPen, new Point(x, 0), new Point(x, h));
        }

        // Bottom row line
        context.DrawLine(borderPen, new Point(0, h - 0.5), new Point(totalW, h - 0.5));
    }
}
