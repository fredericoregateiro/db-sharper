using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DbSharper.Core.Export;

namespace DbSharper.Core.Sql;

public enum CellSyntaxMode
{
    PlainText,
    Json,
    Xml,
    Yaml,
    Markdown
}

public enum CellImageEncoding
{
    Binary,
    DataUri,
    Base64,
    Hex
}

public sealed record DetectedImageContent(
    byte[] Bytes,
    string FormatName,
    string Extension,
    string MimeType,
    CellImageEncoding Encoding);

public static partial class CellContentInspector
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> Gif87aSignature => "GIF87a"u8;
    private static ReadOnlySpan<byte> Gif89aSignature => "GIF89a"u8;
    private static ReadOnlySpan<byte> RiffSignature => "RIFF"u8;
    private static ReadOnlySpan<byte> WebpSignature => "WEBP"u8;
    private static ReadOnlySpan<byte> IcoSignature => [0x00, 0x00, 0x01, 0x00];

    public static bool TryDetectImage(object? value, out DetectedImageContent? image)
    {
        image = null;

        if (value is byte[] bytes)
            return TryDetectImageBytes(bytes, CellImageEncoding.Binary, out image);

        if (value is string str && !string.IsNullOrWhiteSpace(str))
            return TryDetectImageString(str, out image);

        return false;
    }

    public static bool TryDetectImageBytes(
        byte[] bytes,
        CellImageEncoding encoding,
        out DetectedImageContent? image)
    {
        image = null;
        if (bytes.Length < 4)
            return false;

        ReadOnlySpan<byte> span = bytes;

        if (span.Length >= 8 && span[..8].SequenceEqual(PngSignature))
        {
            image = new DetectedImageContent(bytes, "PNG", "png", "image/png", encoding);
            return true;
        }

        if (span.Length >= 4 && span[..3].SequenceEqual(JpegSignature))
        {
            image = new DetectedImageContent(bytes, "JPEG", "jpg", "image/jpeg", encoding);
            return true;
        }

        if (span.Length >= 6 && (span[..6].SequenceEqual(Gif87aSignature) || span[..6].SequenceEqual(Gif89aSignature)))
        {
            image = new DetectedImageContent(bytes, "GIF", "gif", "image/gif", encoding);
            return true;
        }

        if (span.Length >= 12 && span[..4].SequenceEqual(RiffSignature) && span.Slice(8, 4).SequenceEqual(WebpSignature))
        {
            image = new DetectedImageContent(bytes, "WebP", "webp", "image/webp", encoding);
            return true;
        }

        if (span.Length >= 26 && span[0] == (byte)'B' && span[1] == (byte)'M')
        {
            uint dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(14, 4));
            if (dibHeaderSize is 12 or 40 or 52 or 56 or 64 or 108 or 124)
            {
                image = new DetectedImageContent(bytes, "BMP", "bmp", "image/bmp", encoding);
                return true;
            }
        }

        if (span.Length >= 22 && span[..4].SequenceEqual(IcoSignature))
        {
            ushort count = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2));
            if (count is >= 1 and <= 256)
            {
                image = new DetectedImageContent(bytes, "ICO", "ico", "image/x-icon", encoding);
                return true;
            }
        }

        return false;
    }

    private static bool TryDetectImageString(string str, out DetectedImageContent? image)
    {
        image = null;
        var trimmed = str.AsSpan().Trim();
        if (trimmed.Length < 12)
            return false;

        // Data URI: data:image/<subtype>;base64,<payload>
        if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            const string marker = ";base64,";
            int markerIdx = trimmed.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx > "data:image/".Length)
            {
                var subtype = trimmed["data:image/".Length..markerIdx];
                if (subtype.Contains("svg", StringComparison.OrdinalIgnoreCase))
                    return false;

                var payload = trimmed[(markerIdx + marker.Length)..];
                if (TryDecodeBase64(payload, out var decoded))
                    return TryDetectImageBytes(decoded, CellImageEncoding.DataUri, out image);
            }
            return false;
        }

        // Hex string: 0x... or \x...
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("\\x", StringComparison.OrdinalIgnoreCase))
        {
            var hexPayload = trimmed[2..];
            if (hexPayload.Length >= 12 && hexPayload.Length % 2 == 0 && StartsWithImageHexPrefix(hexPayload))
            {
                try
                {
                    var decoded = Convert.FromHexString(hexPayload);
                    return TryDetectImageBytes(decoded, CellImageEncoding.Hex, out image);
                }
                catch (FormatException)
                {
                    return false;
                }
            }
            return false;
        }

        // Raw Base64 string starting with known raster image magic prefixes
        if (trimmed.Length >= 16 && StartsWithImageBase64Prefix(trimmed))
        {
            if (TryDecodeBase64(trimmed, out var decoded))
                return TryDetectImageBytes(decoded, CellImageEncoding.Base64, out image);
        }

        return false;
    }

    private static bool StartsWithImageBase64Prefix(ReadOnlySpan<char> span) =>
        span.StartsWith("iVBORw0KGgo", StringComparison.Ordinal)
        || span.StartsWith("/9j/", StringComparison.Ordinal)
        || span.StartsWith("R0lGODlh", StringComparison.Ordinal)
        || span.StartsWith("R0lGODdh", StringComparison.Ordinal)
        || span.StartsWith("UklGR", StringComparison.Ordinal)
        || span.StartsWith("Qk", StringComparison.Ordinal)
        || span.StartsWith("AAABAA", StringComparison.Ordinal);

    private static bool StartsWithImageHexPrefix(ReadOnlySpan<char> hex) =>
        hex.StartsWith("89504E47", StringComparison.OrdinalIgnoreCase)
        || hex.StartsWith("FFD8FF", StringComparison.OrdinalIgnoreCase)
        || hex.StartsWith("47494638", StringComparison.OrdinalIgnoreCase)
        || hex.StartsWith("52494646", StringComparison.OrdinalIgnoreCase)
        || hex.StartsWith("424D", StringComparison.OrdinalIgnoreCase)
        || hex.StartsWith("00000100", StringComparison.OrdinalIgnoreCase);

    private static bool TryDecodeBase64(ReadOnlySpan<char> input, out byte[] decoded)
    {
        decoded = [];
        if (input.IsEmpty)
            return false;

        string clean;
        if (ContainsWhitespace(input))
        {
            var sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                if (!char.IsWhiteSpace(input[i]))
                    sb.Append(input[i]);
            }
            clean = sb.ToString();
        }
        else
        {
            clean = input.ToString();
        }

        if (clean.Length < 8)
            return false;

        int maxBytes = (clean.Length * 3) / 4 + 3;
        var buffer = new byte[maxBytes];
        if (!Convert.TryFromBase64String(clean, buffer, out int bytesWritten) || bytesWritten == 0)
            return false;

        if (bytesWritten == buffer.Length)
            decoded = buffer;
        else
            decoded = buffer[..bytesWritten];

        return true;
    }

    private static bool ContainsWhitespace(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]))
                return true;
        }
        return false;
    }

    public static CellSyntaxMode DetectSyntaxMode(string? text, string? columnDataType = null)
    {
        var typeLower = (columnDataType ?? string.Empty).Trim().ToLowerInvariant();
        if (typeLower.Contains("json", StringComparison.Ordinal))
            return CellSyntaxMode.Json;
        if (typeLower.Contains("xml", StringComparison.Ordinal))
            return CellSyntaxMode.Xml;

        if (string.IsNullOrWhiteSpace(text))
            return CellSyntaxMode.PlainText;

        var trimmed = text.Trim();

        // JSON
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}'))
            || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            if (TryValidateJson(trimmed))
                return CellSyntaxMode.Json;
            if (trimmed.Contains(':', StringComparison.Ordinal) && trimmed.Contains('"', StringComparison.Ordinal))
                return CellSyntaxMode.Json;
        }

        // XML / SVG
        if (LooksLikeXml(trimmed))
            return CellSyntaxMode.Xml;

        // Markdown
        if (LooksLikeMarkdown(trimmed))
            return CellSyntaxMode.Markdown;

        // YAML
        if (LooksLikeYaml(trimmed))
            return CellSyntaxMode.Yaml;

        return CellSyntaxMode.PlainText;
    }

    private static bool TryValidateJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool LooksLikeXml(string trimmed)
    {
        if (trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Length >= 5 && trimmed[0] == '<' && trimmed[^1] == '>')
        {
            char second = trimmed[1];
            if (char.IsLetter(second) || second == '_')
            {
                if (trimmed.Contains("</", StringComparison.Ordinal) || trimmed.EndsWith("/>", StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static bool LooksLikeMarkdown(string trimmed)
    {
        bool hasHeading = MarkdownHeadingRegex().IsMatch(trimmed);
        bool hasCodeFence = trimmed.Contains("```", StringComparison.Ordinal);
        bool hasLink = MarkdownLinkRegex().IsMatch(trimmed);

        if (hasCodeFence || hasLink)
            return true;

        if (hasHeading)
        {
            bool hasNewline = trimmed.Contains('\n');
            if (hasNewline)
                return true;
            // Single-line ATX heading with content, e.g. "# Title"
            return true;
        }

        int featureCount = 0;
        if (MarkdownListRegex().IsMatch(trimmed)) featureCount++;
        if (MarkdownBlockquoteRegex().IsMatch(trimmed)) featureCount++;
        if (MarkdownBoldRegex().IsMatch(trimmed)) featureCount++;
        return featureCount >= 2;
    }

    private static bool LooksLikeYaml(string trimmed)
    {
        if (trimmed.StartsWith("---\n", StringComparison.Ordinal)
            || trimmed.StartsWith("---\r\n", StringComparison.Ordinal)
            || trimmed.Equals("---", StringComparison.Ordinal))
        {
            return true;
        }

        int mappingLines = 0;
        var lines = trimmed.Split('\n');
        int inspected = Math.Min(lines.Length, 40);
        for (int i = 0; i < inspected; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;

            if (YamlMappingLineRegex().IsMatch(line))
            {
                mappingLines++;
                if (mappingLines >= 2)
                    return true;
            }
        }

        return false;
    }

    public static bool TryFormatJson(string text, out string formatted)
    {
        formatted = text;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(text);
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                doc.WriteTo(writer);
            }
            formatted = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryFormatXml(string text, out string formatted)
    {
        formatted = text;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            bool hasDeclaration = text.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase);
            var doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
            var sb = new StringBuilder();
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                OmitXmlDeclaration = !hasDeclaration,
                NewLineChars = "\n"
            };

            using (var writer = XmlWriter.Create(sb, settings))
            {
                doc.Save(writer);
            }

            formatted = sb.ToString();
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    public static string FormatByteSize(long byteCount)
    {
        if (byteCount < 0)
            byteCount = 0;

        if (byteCount < 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{byteCount} B");
        if (byteCount < 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{byteCount / 1024.0:F1} KB");
        if (byteCount < 1024L * 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{byteCount / (1024.0 * 1024.0):F1} MB");

        return string.Create(CultureInfo.InvariantCulture, $"{byteCount / (1024.0 * 1024.0 * 1024.0):F2} GB");
    }

    public static string FormatGridCellPreview(object? value, int maxLength = 200)
    {
        if (value is null || value is DBNull)
            return "NULL";

        if (value is byte[] bytes)
        {
            if (TryDetectImageBytes(bytes, CellImageEncoding.Binary, out var img) && img is not null)
                return $"[{img.FormatName} Image • {FormatByteSize(bytes.Length)}]";

            if (bytes.Length == 0)
                return "0x";

            int maxSliceBytes = Math.Max(16, (maxLength - 2) / 2);
            int sliceLen = Math.Min(bytes.Length, maxSliceBytes);
            var hex = Convert.ToHexString(bytes.AsSpan(0, sliceLen));
            return sliceLen < bytes.Length
                ? $"0x{hex}… ({FormatByteSize(bytes.Length)})"
                : $"0x{hex}";
        }

        if (value is string str && TryDetectImage(str, out var strImg) && strImg is not null)
            return $"[{strImg.FormatName} Image ({strImg.Encoding}) • {FormatByteSize(strImg.Bytes.Length)}]";

        var display = DataExporter.FormatCellDisplay(value);
        if (display.Length > maxLength)
            display = display[..maxLength] + "…";
        if (display.IndexOfAny(['\r', '\n']) >= 0)
            display = display.Replace('\r', ' ').Replace('\n', ' ');

        return display;
    }

    [GeneratedRegex(@"^#{1,6}\s+\S", RegexOptions.Multiline)]
    private static partial Regex MarkdownHeadingRegex();

    [GeneratedRegex(@"\[[^\]]+\]\((https?://|mailto:|#|/)[^)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d+\.)\s+\S", RegexOptions.Multiline)]
    private static partial Regex MarkdownListRegex();

    [GeneratedRegex(@"^\s*>\s+\S", RegexOptions.Multiline)]
    private static partial Regex MarkdownBlockquoteRegex();

    [GeneratedRegex(@"\*\*[^*\r\n]+\*\*")]
    private static partial Regex MarkdownBoldRegex();

    [GeneratedRegex(@"^\s*[A-Za-z_][A-Za-z0-9_.\-]*\s*:(?:\s+.*)?$")]
    private static partial Regex YamlMappingLineRegex();
}
