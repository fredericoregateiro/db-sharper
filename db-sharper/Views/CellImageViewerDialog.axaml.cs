using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using DbSharper.Core.Sql;
using DbSharper.Theming;

namespace DbSharper.Views;

public enum CellImageViewerAction
{
    Closed,
    OpenAsText
}

public partial class CellImageViewerDialog : Window
{
    private const double MinZoom = 0.1;
    private const double MaxZoom = 8.0;

    private Bitmap? _bitmap;
    private DetectedImageContent? _image;
    private string _columnName = "image";
    private int _rowNumber = 1;
    private bool _fitMode = true;
    private double _zoomFactor = 1.0;
    private bool _isThemeSubscribed;

    public CellImageViewerDialog()
    {
        InitializeComponent();
        ApplyCheckerboardBackground(ThemeManager.CurrentPalette);
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);

        Opened += (_, _) =>
        {
            if (!_isThemeSubscribed)
            {
                ThemeManager.ThemeChanged += OnThemeChanged;
                _isThemeSubscribed = true;
            }
            ApplyCheckerboardBackground(ThemeManager.CurrentPalette);
        };

        Closed += (_, _) =>
        {
            if (_isThemeSubscribed)
            {
                ThemeManager.ThemeChanged -= OnThemeChanged;
                _isThemeSubscribed = false;
            }
            _bitmap?.Dispose();
            _bitmap = null;
        };
    }

    public void Configure(string columnName, int displayRowNumber, DetectedImageContent image)
    {
        _columnName = string.IsNullOrWhiteSpace(columnName) ? "image" : columnName;
        _rowNumber = displayRowNumber;
        _image = image;

        Title = $"Image Viewer — {_columnName}";
        TitleText.Text = $"{_columnName} • Row {displayRowNumber}";

        _bitmap?.Dispose();
        _bitmap = null;

        try
        {
            using var ms = new MemoryStream(image.Bytes, writable: false);
            _bitmap = new Bitmap(ms);
            PreviewImage.Source = _bitmap;
            PreviewImage.IsVisible = true;
            DecodeErrorPanel.IsVisible = false;

            var px = _bitmap.PixelSize;
            MetaText.Text = $"{image.FormatName} • {px.Width} × {px.Height} px • {CellContentInspector.FormatByteSize(image.Bytes.Length)} • {FormatEncoding(image.Encoding)}";
            ApplyZoomState();
        }
        catch (Exception ex)
        {
            PreviewImage.Source = null;
            PreviewImage.IsVisible = false;
            DecodeErrorPanel.IsVisible = true;
            DecodeErrorDetail.Text = $"{ex.Message} You can still save the raw bytes to a file or open the value as text.";
            MetaText.Text = $"{image.FormatName} • {CellContentInspector.FormatByteSize(image.Bytes.Length)} • {FormatEncoding(image.Encoding)}";
            SetZoomButtonsEnabled(false);
        }
    }

    private static string FormatEncoding(CellImageEncoding encoding) => encoding switch
    {
        CellImageEncoding.Binary => "Binary BLOB",
        CellImageEncoding.DataUri => "Data URI",
        CellImageEncoding.Base64 => "Base64",
        CellImageEncoding.Hex => "Hex",
        _ => encoding.ToString()
    };

    private void SetZoomButtonsEnabled(bool enabled)
    {
        FitButton.IsEnabled = enabled;
        ActualSizeButton.IsEnabled = enabled;
        ZoomOutButton.IsEnabled = enabled;
        ZoomInButton.IsEnabled = enabled;
    }

    private void ApplyZoomState()
    {
        if (_bitmap is null)
            return;

        if (_fitMode)
        {
            PreviewImage.Stretch = Stretch.Uniform;
            PreviewImage.Width = double.NaN;
            PreviewImage.Height = double.NaN;
            ImageScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ImageScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ZoomLabel.Text = "Fit";
            FitButton.Classes.Add("active");
            ActualSizeButton.Classes.Remove("active");
        }
        else
        {
            _zoomFactor = Math.Clamp(_zoomFactor, MinZoom, MaxZoom);
            PreviewImage.Stretch = Stretch.Fill;
            PreviewImage.Width = _bitmap.PixelSize.Width * _zoomFactor;
            PreviewImage.Height = _bitmap.PixelSize.Height * _zoomFactor;
            ImageScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            ImageScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ZoomLabel.Text = $"{Math.Round(_zoomFactor * 100):0}%";
            FitButton.Classes.Remove("active");
            if (Math.Abs(_zoomFactor - 1.0) < 0.001)
                ActualSizeButton.Classes.Add("active");
            else
                ActualSizeButton.Classes.Remove("active");
        }
    }

    private void OnFitClick(object? sender, RoutedEventArgs e)
    {
        _fitMode = true;
        ApplyZoomState();
    }

    private void OnActualSizeClick(object? sender, RoutedEventArgs e)
    {
        _fitMode = false;
        _zoomFactor = 1.0;
        ApplyZoomState();
    }

    private void OnZoomOutClick(object? sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
            return;
        if (_fitMode)
            _zoomFactor = ComputeCurrentFitZoom();
        _fitMode = false;
        _zoomFactor = Math.Clamp(_zoomFactor / 1.25, MinZoom, MaxZoom);
        ApplyZoomState();
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
            return;
        if (_fitMode)
            _zoomFactor = ComputeCurrentFitZoom();
        _fitMode = false;
        _zoomFactor = Math.Clamp(_zoomFactor * 1.25, MinZoom, MaxZoom);
        ApplyZoomState();
    }

    private double ComputeCurrentFitZoom()
    {
        if (_bitmap is null || _bitmap.PixelSize.Width <= 0 || _bitmap.PixelSize.Height <= 0)
            return 1.0;

        double viewW = Math.Max(1, ImageScrollViewer.Viewport.Width - 24);
        double viewH = Math.Max(1, ImageScrollViewer.Viewport.Height - 24);
        double scale = Math.Min(viewW / _bitmap.PixelSize.Width, viewH / _bitmap.PixelSize.Height);
        return Math.Clamp(scale, MinZoom, MaxZoom);
    }

    private void OnOpenAsTextClick(object? sender, RoutedEventArgs e)
    {
        Close(CellImageViewerAction.OpenAsText);
    }

    private async void OnSaveImageClick(object? sender, RoutedEventArgs e)
    {
        if (_image is null)
            return;

        var safeCol = SanitizeFileName(_columnName);
        var defaultName = $"{safeCol}_row{_rowNumber}.{_image.Extension}";

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Save {_image.FormatName} Image",
                SuggestedFileName = defaultName,
                DefaultExtension = _image.Extension,
                FileTypeChoices =
                [
                    new FilePickerFileType($"{_image.FormatName} Image") { Patterns = [$"*.{_image.Extension}"] },
                    FilePickerFileTypes.All
                ]
            });

            if (file is null)
                return;

            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(_image.Bytes);
            await stream.FlushAsync();
            StatusText.Text = $"Saved to {file.Name}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Failed to save image: {ex.Message}";
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0 || char.IsWhiteSpace(chars[i]))
                chars[i] = '_';
        }
        var result = new string(chars).Trim('_');
        return string.IsNullOrEmpty(result) ? "image" : result;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close(CellImageViewerAction.Closed);
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(CellImageViewerAction.Closed);
            e.Handled = true;
        }
    }

    private void OnThemeChanged(ThemePalette palette) => ApplyCheckerboardBackground(palette);

    private void ApplyCheckerboardBackground(ThemePalette palette)
    {
        bool isDark = palette.BaseVariant == ThemeVariant.Dark;
        var tileA = isDark ? Color.Parse("#23262D") : Color.Parse("#F3F4F6");
        var tileB = isDark ? Color.Parse("#2E323B") : Color.Parse("#E5E7EB");

        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(tileA),
            Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16))
        });
        drawing.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(tileB),
            Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8))
        });
        drawing.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(tileB),
            Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8))
        });

        ImageScrollViewer.Background = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            SourceRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute)
        };
    }
}
