using System.Buffers.Binary;
using System.Text;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class CellContentInspectorTests
{
    private static readonly byte[] SamplePngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01
    ];

    private static readonly byte[] SampleJpegBytes =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01
    ];

    private static readonly byte[] SampleGif87aBytes = "GIF87a\x01\x00\x01\x00\x80\x00\x00"u8.ToArray();
    private static readonly byte[] SampleGif89aBytes = "GIF89a\x01\x00\x01\x00\x80\x00\x00"u8.ToArray();

    private static readonly byte[] SampleWebpBytes =
    [
        (byte)'R', (byte)'I', (byte)'F', (byte)'F',
        0x24, 0x00, 0x00, 0x00,
        (byte)'W', (byte)'E', (byte)'B', (byte)'P',
        (byte)'V', (byte)'P', (byte)'8', (byte)' '
    ];

    private static byte[] CreateSampleBmpBytes()
    {
        var bytes = new byte[30];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14, 4), 40);
        return bytes;
    }

    private static byte[] CreateSampleIcoBytes()
    {
        var bytes = new byte[22];
        bytes[0] = 0x00;
        bytes[1] = 0x00;
        bytes[2] = 0x01;
        bytes[3] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), 1);
        return bytes;
    }

    [Fact]
    public void TryDetectImage_DetectsBinaryImageFormats()
    {
        Assert.True(CellContentInspector.TryDetectImage(SamplePngBytes, out var png));
        Assert.Equal("PNG", png!.FormatName);
        Assert.Equal("png", png.Extension);
        Assert.Equal("image/png", png.MimeType);
        Assert.Equal(CellImageEncoding.Binary, png.Encoding);

        Assert.True(CellContentInspector.TryDetectImage(SampleJpegBytes, out var jpg));
        Assert.Equal("JPEG", jpg!.FormatName);
        Assert.Equal("jpg", jpg.Extension);

        Assert.True(CellContentInspector.TryDetectImage(SampleGif87aBytes, out var gif87));
        Assert.Equal("GIF", gif87!.FormatName);
        Assert.True(CellContentInspector.TryDetectImage(SampleGif89aBytes, out var gif89));
        Assert.Equal("GIF", gif89!.FormatName);

        Assert.True(CellContentInspector.TryDetectImage(SampleWebpBytes, out var webp));
        Assert.Equal("WebP", webp!.FormatName);

        Assert.True(CellContentInspector.TryDetectImage(CreateSampleBmpBytes(), out var bmp));
        Assert.Equal("BMP", bmp!.FormatName);

        Assert.True(CellContentInspector.TryDetectImage(CreateSampleIcoBytes(), out var ico));
        Assert.Equal("ICO", ico!.FormatName);
    }

    [Fact]
    public void TryDetectImage_DetectsDataUriBase64AndHexStrings()
    {
        var pngBase64 = Convert.ToBase64String(SamplePngBytes);
        var jpegBase64 = Convert.ToBase64String(SampleJpegBytes);

        // Data URI
        Assert.True(CellContentInspector.TryDetectImage($"data:image/png;base64,{pngBase64}", out var dataUriPng));
        Assert.Equal("PNG", dataUriPng!.FormatName);
        Assert.Equal(CellImageEncoding.DataUri, dataUriPng.Encoding);
        Assert.Equal(SamplePngBytes, dataUriPng.Bytes);

        Assert.True(CellContentInspector.TryDetectImage($"data:image/jpeg;base64,{jpegBase64}", out var dataUriJpeg));
        Assert.Equal("JPEG", dataUriJpeg!.FormatName);
        Assert.Equal(CellImageEncoding.DataUri, dataUriJpeg.Encoding);

        // Raw Base64
        Assert.True(CellContentInspector.TryDetectImage(pngBase64, out var rawPng));
        Assert.Equal("PNG", rawPng!.FormatName);
        Assert.Equal(CellImageEncoding.Base64, rawPng.Encoding);

        Assert.True(CellContentInspector.TryDetectImage(jpegBase64, out var rawJpeg));
        Assert.Equal("JPEG", rawJpeg!.FormatName);
        Assert.Equal(CellImageEncoding.Base64, rawJpeg.Encoding);

        // Hex (0x and \x)
        var hex = Convert.ToHexString(SamplePngBytes);
        Assert.True(CellContentInspector.TryDetectImage($"0x{hex}", out var hex0x));
        Assert.Equal("PNG", hex0x!.FormatName);
        Assert.Equal(CellImageEncoding.Hex, hex0x.Encoding);
        Assert.Equal(SamplePngBytes, hex0x.Bytes);

        Assert.True(CellContentInspector.TryDetectImage($"\\x{hex.ToLowerInvariant()}", out var hexBackslash));
        Assert.Equal("PNG", hexBackslash!.FormatName);
        Assert.Equal(CellImageEncoding.Hex, hexBackslash.Encoding);
    }

    [Fact]
    public void TryDetectImage_RejectsNonImageValues()
    {
        Assert.False(CellContentInspector.TryDetectImage(null, out _));
        Assert.False(CellContentInspector.TryDetectImage(DBNull.Value, out _));
        Assert.False(CellContentInspector.TryDetectImage(Array.Empty<byte>(), out _));
        Assert.False(CellContentInspector.TryDetectImage(new byte[] { 0x89, 0x50 }, out _));
        Assert.False(CellContentInspector.TryDetectImage(Encoding.ASCII.GetBytes("BM hello world this is just plain text!"), out _));
        Assert.False(CellContentInspector.TryDetectImage("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=", out _));
        Assert.False(CellContentInspector.TryDetectImage("{\"key\": \"value\"}", out _));
        Assert.False(CellContentInspector.TryDetectImage("iVBORw0KGgo!!!not-valid-base64!!!", out _));
        Assert.False(CellContentInspector.TryDetectImage("0xZZZZZZZZZZZZZZ", out _));
    }

    [Theory]
    [InlineData("{\"name\":\"db\"}", null, CellSyntaxMode.Json)]
    [InlineData("[1, 2, 3]", null, CellSyntaxMode.Json)]
    [InlineData("plain", "jsonb", CellSyntaxMode.Json)]
    [InlineData("<?xml version=\"1.0\"?><root><item id=\"1\"/></root>", null, CellSyntaxMode.Xml)]
    [InlineData("<root><child>hi</child></root>", null, CellSyntaxMode.Xml)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>", null, CellSyntaxMode.Xml)]
    [InlineData("plain", "xml", CellSyntaxMode.Xml)]
    [InlineData("---\nhost: localhost\nport: 5432", null, CellSyntaxMode.Yaml)]
    [InlineData("host: localhost\nport: 5432\nssl: true", null, CellSyntaxMode.Yaml)]
    [InlineData("# Heading\nSome text", null, CellSyntaxMode.Markdown)]
    [InlineData("Check [docs](https://example.com)", null, CellSyntaxMode.Markdown)]
    [InlineData("```sql\nSELECT 1;\n```", null, CellSyntaxMode.Markdown)]
    [InlineData("Just a regular sentence.", null, CellSyntaxMode.PlainText)]
    [InlineData("", null, CellSyntaxMode.PlainText)]
    [InlineData(null, null, CellSyntaxMode.PlainText)]
    public void DetectSyntaxMode_DetectsExpectedMode(string? text, string? columnType, CellSyntaxMode expected)
    {
        Assert.Equal(expected, CellContentInspector.DetectSyntaxMode(text, columnType));
    }

    [Fact]
    public void TryFormatJsonAndXml_HandleValidAndInvalidContent()
    {
        Assert.True(CellContentInspector.TryFormatJson("{\"a\":1,\"b\":[2,3]}", out var formattedJson));
        Assert.Contains("\n", formattedJson);
        Assert.Contains("\"a\": 1", formattedJson);
        Assert.False(CellContentInspector.TryFormatJson("{not json", out _));

        Assert.True(CellContentInspector.TryFormatXml("<root><item id=\"1\">ok</item></root>", out var formattedXml));
        Assert.Contains("\n", formattedXml);
        Assert.Contains("<item id=\"1\">ok</item>", formattedXml);
        Assert.False(CellContentInspector.TryFormatXml("<root><unclosed>", out _));
    }

    [Fact]
    public void FormatGridCellPreview_FormatsImagesLargeBlobsNullAndText()
    {
        Assert.Equal("NULL", CellContentInspector.FormatGridCellPreview(null));
        Assert.Equal("NULL", CellContentInspector.FormatGridCellPreview(DBNull.Value));

        var pngPreview = CellContentInspector.FormatGridCellPreview(SamplePngBytes);
        Assert.StartsWith("[PNG Image • ", pngPreview);

        var largeBlob = new byte[2048];
        largeBlob[0] = 0xDE;
        largeBlob[1] = 0xAD;
        var blobPreview = CellContentInspector.FormatGridCellPreview(largeBlob, maxLength: 64);
        Assert.StartsWith("0xDEAD", blobPreview);
        Assert.Contains("…", blobPreview);
        Assert.Contains("2.0 KB", blobPreview);

        var multiline = "line1\r\nline2\nline3";
        Assert.Equal("line1  line2 line3", CellContentInspector.FormatGridCellPreview(multiline));
    }

    [Fact]
    public void ResultGridNavigationHelper_ComputesAllCommandsAndBounds()
    {
        // Empty grid
        Assert.Equal((-1, -1), ResultGridNavigationHelper.ComputeNextCell(0, 0, 0, 5, GridNavigationCommand.Right));
        Assert.Equal((-1, -1), ResultGridNavigationHelper.ComputeNextCell(0, 0, 5, 0, GridNavigationCommand.Down));

        // Starting with unselected column (-1): Left/Right both land on column 0
        Assert.Equal((2, 0), ResultGridNavigationHelper.ComputeNextCell(2, -1, 10, 4, GridNavigationCommand.Right));
        Assert.Equal((2, 0), ResultGridNavigationHelper.ComputeNextCell(2, -1, 10, 4, GridNavigationCommand.Left));

        // Basic directional moves
        Assert.Equal((1, 2), ResultGridNavigationHelper.ComputeNextCell(1, 1, 10, 4, GridNavigationCommand.Right));
        Assert.Equal((1, 0), ResultGridNavigationHelper.ComputeNextCell(1, 1, 10, 4, GridNavigationCommand.Left));
        Assert.Equal((0, 1), ResultGridNavigationHelper.ComputeNextCell(1, 1, 10, 4, GridNavigationCommand.Up));
        Assert.Equal((2, 1), ResultGridNavigationHelper.ComputeNextCell(1, 1, 10, 4, GridNavigationCommand.Down));

        // Clamping at edges
        Assert.Equal((0, 0), ResultGridNavigationHelper.ComputeNextCell(0, 0, 10, 4, GridNavigationCommand.Left));
        Assert.Equal((0, 0), ResultGridNavigationHelper.ComputeNextCell(0, 0, 10, 4, GridNavigationCommand.Up));
        Assert.Equal((9, 3), ResultGridNavigationHelper.ComputeNextCell(9, 3, 10, 4, GridNavigationCommand.Right));
        Assert.Equal((9, 3), ResultGridNavigationHelper.ComputeNextCell(9, 3, 10, 4, GridNavigationCommand.Down));

        // Home/End/Ctrl+Home/Ctrl+End/PageUp/PageDown
        Assert.Equal((4, 0), ResultGridNavigationHelper.ComputeNextCell(4, 2, 20, 5, GridNavigationCommand.RowStart));
        Assert.Equal((4, 4), ResultGridNavigationHelper.ComputeNextCell(4, 2, 20, 5, GridNavigationCommand.RowEnd));
        Assert.Equal((0, 0), ResultGridNavigationHelper.ComputeNextCell(12, 3, 20, 5, GridNavigationCommand.GridStart));
        Assert.Equal((19, 4), ResultGridNavigationHelper.ComputeNextCell(2, 1, 20, 5, GridNavigationCommand.GridEnd));
        Assert.Equal((15, 2), ResultGridNavigationHelper.ComputeNextCell(5, 2, 20, 5, GridNavigationCommand.PageDown, pageSize: 10));
        Assert.Equal((2, 2), ResultGridNavigationHelper.ComputeNextCell(12, 2, 20, 5, GridNavigationCommand.PageUp, pageSize: 10));
        Assert.Equal((0, 2), ResultGridNavigationHelper.ComputeNextCell(3, 2, 20, 5, GridNavigationCommand.PageUp, pageSize: 10));
        Assert.Equal((19, 2), ResultGridNavigationHelper.ComputeNextCell(16, 2, 20, 5, GridNavigationCommand.PageDown, pageSize: 10));
    }
}
