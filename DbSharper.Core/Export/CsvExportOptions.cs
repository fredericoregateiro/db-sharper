using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Export;

public sealed record CsvExportOptions(
    string Separator = AppSettings.DefaultCsvSeparator,
    CsvEncoding Encoding = AppSettings.DefaultCsvEncoding,
    bool QuoteTextColumns = AppSettings.DefaultCsvQuoteTextColumns)
{
    private static int _codePagesRegistered;

    public static CsvExportOptions Default { get; } = new();

    public string EffectiveSeparator => NormalizeSeparator(Separator);

    public static CsvExportOptions FromSettings(AppSettings settings) =>
        new(settings.CsvSeparator, settings.CsvEncoding, settings.CsvQuoteTextColumns);

    public static string NormalizeSeparator(string? separator) =>
        AppSettings.NormalizeCsvSeparator(separator);

    public Encoding ResolveEncoding()
    {
        return Encoding switch
        {
            CsvEncoding.Utf8 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CsvEncoding.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            CsvEncoding.Iso88591 => System.Text.Encoding.Latin1,
            CsvEncoding.Windows1252 => GetWindows1252Encoding(),
            CsvEncoding.Utf16Le => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };
    }

    private static Encoding GetWindows1252Encoding()
    {
        if (Interlocked.Exchange(ref _codePagesRegistered, 1) == 0)
            System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        return System.Text.Encoding.GetEncoding(1252);
    }
}
