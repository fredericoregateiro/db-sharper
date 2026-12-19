using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DbSharper.Theming;

namespace DbSharper.Controls;

/// <summary>
/// Lightweight, NativeAOT-compatible XML syntax highlighter for AvaloniaEdit.
/// </summary>
public sealed class XmlSyntaxHighlighter : DocumentColorizingTransformer
{
    private const int MaxBackscanLines = 2000;

    private IBrush _tagBrush;
    private IBrush _attributeBrush;
    private IBrush _stringBrush;
    private IBrush _commentBrush;
    private IBrush _cdataBrush;
    private IBrush _entityBrush;
    private IBrush _operatorBrush;
    private IBrush _punctuationBrush;

    public XmlSyntaxHighlighter(ThemePalette palette)
    {
        _tagBrush = new SolidColorBrush(palette.SqlKeyword);
        _attributeBrush = new SolidColorBrush(palette.SqlFunction);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _cdataBrush = new SolidColorBrush(palette.SqlIdentifier);
        _entityBrush = new SolidColorBrush(palette.SqlNumber);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _punctuationBrush = new SolidColorBrush(palette.TextSecondary);
    }

    public void UpdatePalette(ThemePalette palette)
    {
        _tagBrush = new SolidColorBrush(palette.SqlKeyword);
        _attributeBrush = new SolidColorBrush(palette.SqlFunction);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _cdataBrush = new SolidColorBrush(palette.SqlIdentifier);
        _entityBrush = new SolidColorBrush(palette.SqlNumber);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _punctuationBrush = new SolidColorBrush(palette.TextSecondary);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var doc = CurrentContext.Document;
        var text = doc.GetText(line);
        if (string.IsNullOrEmpty(text))
            return;

        int lineStart = line.Offset;
        int len = text.Length;
        int i = 0;

        var multiLineState = GetInitialLineState(doc, line);
        if (multiLineState == MultiLineState.Comment)
        {
            int endIdx = text.IndexOf("-->", StringComparison.Ordinal);
            if (endIdx < 0)
            {
                ColorRange(lineStart, lineStart + len, _commentBrush);
                return;
            }
            int closeEnd = endIdx + 3;
            ColorRange(lineStart, lineStart + closeEnd, _commentBrush);
            i = closeEnd;
        }
        else if (multiLineState == MultiLineState.CData)
        {
            int endIdx = text.IndexOf("]]>", StringComparison.Ordinal);
            if (endIdx < 0)
            {
                ColorRange(lineStart, lineStart + len, _cdataBrush);
                return;
            }
            int closeEnd = endIdx + 3;
            ColorRange(lineStart, lineStart + closeEnd, _cdataBrush);
            i = closeEnd;
        }

        while (i < len)
        {
            char c = text[i];

            if (c == '<')
            {
                // Comment <!-- ... -->
                if (MatchesAt(text, i, "<!--"))
                {
                    int endIdx = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        ColorRange(lineStart + i, lineStart + len, _commentBrush);
                        return;
                    }
                    int closeEnd = endIdx + 3;
                    ColorRange(lineStart + i, lineStart + closeEnd, _commentBrush);
                    i = closeEnd;
                    continue;
                }

                // CDATA <![CDATA[ ... ]]>
                if (MatchesAt(text, i, "<![CDATA["))
                {
                    int endIdx = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        ColorRange(lineStart + i, lineStart + len, _cdataBrush);
                        return;
                    }
                    int closeEnd = endIdx + 3;
                    ColorRange(lineStart + i, lineStart + closeEnd, _cdataBrush);
                    i = closeEnd;
                    continue;
                }

                // Processing instruction <? ... ?>
                if (MatchesAt(text, i, "<?"))
                {
                    int endIdx = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                    int closeEnd = endIdx < 0 ? len : endIdx + 2;
                    ColorRange(lineStart + i, lineStart + closeEnd, _operatorBrush);
                    i = closeEnd;
                    continue;
                }

                // Declaration <!DOCTYPE ... >
                if (MatchesAt(text, i, "<!"))
                {
                    int endIdx = text.IndexOf('>', i + 2);
                    int closeEnd = endIdx < 0 ? len : endIdx + 1;
                    ColorRange(lineStart + i, lineStart + closeEnd, _operatorBrush);
                    i = closeEnd;
                    continue;
                }

                // Regular opening / closing tag
                i = ColorizeTag(lineStart, text, i);
                continue;
            }

            // XML entity &amp; / &#123;
            if (c == '&')
            {
                int semi = text.IndexOf(';', i + 1);
                if (semi > i + 1 && semi - i <= 12 && IsValidEntityBody(text.AsSpan(i + 1, semi - i - 1)))
                {
                    ColorRange(lineStart + i, lineStart + semi + 1, _entityBrush);
                    i = semi + 1;
                    continue;
                }
            }

            i++;
        }
    }

    private int ColorizeTag(int lineStart, string text, int start)
    {
        int len = text.Length;
        int i = start;

        bool isClosing = i + 1 < len && text[i + 1] == '/';
        int bracketEnd = isClosing ? i + 2 : i + 1;
        ColorRange(lineStart + i, lineStart + bracketEnd, _punctuationBrush);
        i = bracketEnd;

        // Tag name
        int nameStart = i;
        while (i < len && IsNameChar(text[i]))
            i++;
        if (i > nameStart)
            ColorRange(lineStart + nameStart, lineStart + i, _tagBrush);

        // Attributes until > or />
        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(text[i]))
                i++;

            if (i >= len)
                break;

            if (text[i] == '>')
            {
                ColorRange(lineStart + i, lineStart + i + 1, _punctuationBrush);
                return i + 1;
            }

            if (text[i] == '/' && i + 1 < len && text[i + 1] == '>')
            {
                ColorRange(lineStart + i, lineStart + i + 2, _punctuationBrush);
                return i + 2;
            }

            // Attribute name
            int attrStart = i;
            while (i < len && IsNameChar(text[i]))
                i++;
            if (i > attrStart)
            {
                ColorRange(lineStart + attrStart, lineStart + i, _attributeBrush);
            }
            else
            {
                i++;
                continue;
            }

            while (i < len && char.IsWhiteSpace(text[i]))
                i++;

            if (i < len && text[i] == '=')
            {
                ColorRange(lineStart + i, lineStart + i + 1, _punctuationBrush);
                i++;
            }

            while (i < len && char.IsWhiteSpace(text[i]))
                i++;

            if (i < len && (text[i] == '"' || text[i] == '\''))
            {
                char quote = text[i];
                int strStart = i++;
                while (i < len && text[i] != quote)
                    i++;
                if (i < len)
                    i++;
                ColorRange(lineStart + strStart, lineStart + i, _stringBrush);
            }
        }

        return i;
    }

    private void ColorRange(int startOffset, int endOffset, IBrush brush)
    {
        if (endOffset <= startOffset)
            return;

        ChangeLinePart(startOffset, endOffset, el => el.TextRunProperties.SetForegroundBrush(brush));
    }

    private enum MultiLineState { None, Comment, CData }

    private static MultiLineState GetInitialLineState(TextDocument doc, DocumentLine currentLine)
    {
        int startLineNum = Math.Max(1, currentLine.LineNumber - MaxBackscanLines);
        var state = MultiLineState.None;

        for (int ln = startLineNum; ln < currentLine.LineNumber; ln++)
        {
            var prevLine = doc.GetLineByNumber(ln);
            var text = doc.GetText(prevLine);
            int i = 0;

            while (i < text.Length)
            {
                if (state == MultiLineState.Comment)
                {
                    int close = text.IndexOf("-->", i, StringComparison.Ordinal);
                    if (close < 0)
                        break;
                    state = MultiLineState.None;
                    i = close + 3;
                }
                else if (state == MultiLineState.CData)
                {
                    int close = text.IndexOf("]]>", i, StringComparison.Ordinal);
                    if (close < 0)
                        break;
                    state = MultiLineState.None;
                    i = close + 3;
                }
                else
                {
                    int nextComment = text.IndexOf("<!--", i, StringComparison.Ordinal);
                    int nextCData = text.IndexOf("<![CDATA[", i, StringComparison.Ordinal);
                    if (nextComment < 0 && nextCData < 0)
                        break;

                    if (nextComment >= 0 && (nextCData < 0 || nextComment < nextCData))
                    {
                        state = MultiLineState.Comment;
                        i = nextComment + 4;
                    }
                    else
                    {
                        state = MultiLineState.CData;
                        i = nextCData + 9;
                    }
                }
            }
        }

        return state;
    }

    private static bool MatchesAt(string text, int index, string token) =>
        index + token.Length <= text.Length && text.AsSpan(index, token.Length).SequenceEqual(token.AsSpan());

    private static bool IsNameChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';

    private static bool IsValidEntityBody(ReadOnlySpan<char> body)
    {
        if (body.IsEmpty)
            return false;

        if (body[0] == '#')
        {
            if (body.Length < 2)
                return false;
            bool isHex = body[1] is 'x' or 'X';
            var digits = isHex ? body[2..] : body[1..];
            if (digits.IsEmpty)
                return false;
            foreach (var ch in digits)
            {
                bool ok = isHex
                    ? Uri.IsHexDigit(ch)
                    : char.IsDigit(ch);
                if (!ok)
                    return false;
            }
            return true;
        }

        foreach (var ch in body)
        {
            if (!char.IsLetterOrDigit(ch))
                return false;
        }
        return true;
    }
}
