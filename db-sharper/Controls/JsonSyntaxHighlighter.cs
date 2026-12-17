using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DbSharper.Theming;

namespace DbSharper.Controls;

/// <summary>
/// Lightweight, NativeAOT-compatible JSON syntax highlighter for AvaloniaEdit.
/// </summary>
public sealed class JsonSyntaxHighlighter : DocumentColorizingTransformer
{
    private IBrush _keyBrush;
    private IBrush _stringBrush;
    private IBrush _numberBrush;
    private IBrush _booleanBrush;
    private IBrush _nullBrush;
    private IBrush _punctuationBrush;

    public JsonSyntaxHighlighter(ThemePalette palette)
    {
        _keyBrush = new SolidColorBrush(palette.SqlKeyword);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _booleanBrush = new SolidColorBrush(palette.SqlFunction);
        _nullBrush = new SolidColorBrush(palette.GridNullFg);
        _punctuationBrush = new SolidColorBrush(palette.TextSecondary);
    }

    public void UpdatePalette(ThemePalette palette)
    {
        _keyBrush = new SolidColorBrush(palette.SqlKeyword);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _booleanBrush = new SolidColorBrush(palette.SqlFunction);
        _nullBrush = new SolidColorBrush(palette.GridNullFg);
        _punctuationBrush = new SolidColorBrush(palette.TextSecondary);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        if (string.IsNullOrEmpty(text))
            return;

        int lineStart = line.Offset;
        int len = text.Length;
        int i = 0;

        while (i < len)
        {
            char c = text[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // Double-quoted JSON string or property key
            if (c == '"')
            {
                int start = i++;
                while (i < len)
                {
                    if (text[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }

                    if (text[i] == '"')
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                int end = Math.Min(i, len);
                int lookahead = end;
                while (lookahead < len && char.IsWhiteSpace(text[lookahead]))
                    lookahead++;

                var brush = lookahead < len && text[lookahead] == ':'
                    ? _keyBrush
                    : _stringBrush;

                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(brush);
                });

                i = end;
                continue;
            }

            // Numbers (-123, 45.67, 1e-5)
            if (char.IsDigit(c) || (c == '-' && i + 1 < len && char.IsDigit(text[i + 1])))
            {
                int start = i++;
                while (i < len && char.IsDigit(text[i]))
                    i++;

                if (i < len && text[i] == '.')
                {
                    i++;
                    while (i < len && char.IsDigit(text[i]))
                        i++;
                }

                if (i < len && (text[i] == 'e' || text[i] == 'E'))
                {
                    i++;
                    if (i < len && (text[i] == '+' || text[i] == '-'))
                        i++;
                    while (i < len && char.IsDigit(text[i]))
                        i++;
                }

                int end = i;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_numberBrush);
                });
                continue;
            }

            // Boolean literals (true / false)
            if (MatchLiteral(text, i, "true"))
            {
                int start = i;
                int end = i + 4;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_booleanBrush);
                });
                i = end;
                continue;
            }

            if (MatchLiteral(text, i, "false"))
            {
                int start = i;
                int end = i + 5;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_booleanBrush);
                });
                i = end;
                continue;
            }

            // Null literal
            if (MatchLiteral(text, i, "null"))
            {
                int start = i;
                int end = i + 4;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_nullBrush);
                    var tf = el.TextRunProperties.Typeface;
                    el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, FontStyle.Italic, tf.Weight));
                });
                i = end;
                continue;
            }

            // Structural punctuation
            if (c is '{' or '}' or '[' or ']' or ':' or ',')
            {
                int start = i;
                int end = i + 1;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_punctuationBrush);
                });
            }

            i++;
        }
    }

    private static bool MatchLiteral(string text, int index, string literal)
    {
        int end = index + literal.Length;
        if (end > text.Length)
            return false;

        if (!text.AsSpan(index, literal.Length).SequenceEqual(literal.AsSpan()))
            return false;

        if (index > 0 && IsIdentifierChar(text[index - 1]))
            return false;

        if (end < text.Length && IsIdentifierChar(text[end]))
            return false;

        return true;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
