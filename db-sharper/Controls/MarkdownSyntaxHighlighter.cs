using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DbSharper.Theming;

namespace DbSharper.Controls;

/// <summary>
/// Lightweight, NativeAOT-compatible Markdown syntax highlighter for AvaloniaEdit.
/// </summary>
public sealed class MarkdownSyntaxHighlighter : DocumentColorizingTransformer
{
    private const int MaxBackscanLines = 2000;

    private IBrush _headingBrush;
    private IBrush _codeBrush;
    private IBrush _quoteBrush;
    private IBrush _operatorBrush;
    private IBrush _linkTextBrush;
    private IBrush _linkUrlBrush;
    private IBrush _ruleBrush;

    public MarkdownSyntaxHighlighter(ThemePalette palette)
    {
        _headingBrush = new SolidColorBrush(palette.SqlKeyword);
        _codeBrush = new SolidColorBrush(palette.SqlString);
        _quoteBrush = new SolidColorBrush(palette.SqlComment);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _linkTextBrush = new SolidColorBrush(palette.SqlFunction);
        _linkUrlBrush = new SolidColorBrush(palette.SqlIdentifier);
        _ruleBrush = new SolidColorBrush(palette.TextSecondary);
    }

    public void UpdatePalette(ThemePalette palette)
    {
        _headingBrush = new SolidColorBrush(palette.SqlKeyword);
        _codeBrush = new SolidColorBrush(palette.SqlString);
        _quoteBrush = new SolidColorBrush(palette.SqlComment);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _linkTextBrush = new SolidColorBrush(palette.SqlFunction);
        _linkUrlBrush = new SolidColorBrush(palette.SqlIdentifier);
        _ruleBrush = new SolidColorBrush(palette.TextSecondary);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var doc = CurrentContext.Document;
        var text = doc.GetText(line);
        if (string.IsNullOrEmpty(text))
            return;

        int lineStart = line.Offset;
        int len = text.Length;

        bool inFence = IsInsideCodeFence(doc, line, out char fenceChar);
        if (IsCodeFenceMarker(text, out char markerChar))
        {
            if (!inFence || markerChar == fenceChar)
            {
                ColorRange(lineStart, lineStart + len, _operatorBrush);
                return;
            }
        }

        if (inFence)
        {
            ColorRange(lineStart, lineStart + len, _codeBrush);
            return;
        }

        int i = 0;
        while (i < len && char.IsWhiteSpace(text[i]))
            i++;

        if (i >= len)
            return;

        // Horizontal rule: ---, ***, ___
        if (IsHorizontalRule(text.AsSpan(i)))
        {
            ColorRange(lineStart + i, lineStart + len, _ruleBrush);
            return;
        }

        // ATX Heading: # .. ######
        if (text[i] == '#')
        {
            int hashEnd = i;
            while (hashEnd < len && hashEnd - i < 6 && text[hashEnd] == '#')
                hashEnd++;
            if (hashEnd < len && char.IsWhiteSpace(text[hashEnd]))
            {
                ChangeLinePart(lineStart + i, lineStart + len, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_headingBrush);
                    var tf = el.TextRunProperties.Typeface;
                    el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeight.Bold));
                });
                return;
            }
        }

        // Blockquote: > ...
        if (text[i] == '>')
        {
            ColorRange(lineStart + i, lineStart + len, _quoteBrush);
            return;
        }

        // Unordered list marker: - , * , +
        if (text[i] is '-' or '*' or '+' && i + 1 < len && char.IsWhiteSpace(text[i + 1]))
        {
            ColorRange(lineStart + i, lineStart + i + 1, _operatorBrush);
            i += 2;
        }
        // Ordered list marker: 1.
        else if (char.IsDigit(text[i]))
        {
            int d = i;
            while (d < len && char.IsDigit(text[d]))
                d++;
            if (d + 1 < len && text[d] is '.' or ')' && char.IsWhiteSpace(text[d + 1]))
            {
                ColorRange(lineStart + i, lineStart + d + 1, _operatorBrush);
                i = d + 2;
            }
        }

        ColorizeInline(lineStart, text, i);
    }

    private void ColorizeInline(int lineStart, string text, int start)
    {
        int len = text.Length;
        int i = start;

        while (i < len)
        {
            char c = text[i];

            // Inline code `...`
            if (c == '`')
            {
                int tickCount = 0;
                int openStart = i;
                while (i < len && text[i] == '`') { tickCount++; i++; }

                int closeIdx = FindMatchingBackticks(text, i, tickCount);
                if (closeIdx >= 0)
                {
                    int end = closeIdx + tickCount;
                    ColorRange(lineStart + openStart, lineStart + end, _codeBrush);
                    i = end;
                    continue;
                }
                continue;
            }

            // Links / images: [label](url) or ![alt](url)
            if (c == '[' || (c == '!' && i + 1 < len && text[i + 1] == '['))
            {
                int labelOpen = c == '!' ? i + 1 : i;
                int labelClose = text.IndexOf(']', labelOpen + 1);
                if (labelClose > labelOpen && labelClose + 1 < len && text[labelClose + 1] == '(')
                {
                    int urlClose = text.IndexOf(')', labelClose + 2);
                    if (urlClose > labelClose + 1)
                    {
                        ColorRange(lineStart + i, lineStart + labelClose + 1, _linkTextBrush);
                        ColorRange(lineStart + labelClose + 1, lineStart + urlClose + 1, _linkUrlBrush);
                        i = urlClose + 1;
                        continue;
                    }
                }
            }

            // Bold **...** or __...__
            if ((c == '*' || c == '_') && i + 1 < len && text[i + 1] == c)
            {
                string delim = c == '*' ? "**" : "__";
                int closeIdx = text.IndexOf(delim, i + 2, StringComparison.Ordinal);
                if (closeIdx > i + 2)
                {
                    int end = closeIdx + 2;
                    ChangeLinePart(lineStart + i, lineStart + end, el =>
                    {
                        var tf = el.TextRunProperties.Typeface;
                        el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeight.Bold));
                    });
                    i = end;
                    continue;
                }
            }

            // Italic *...* or _..._
            if ((c == '*' || c == '_') && i + 1 < len && !char.IsWhiteSpace(text[i + 1]))
            {
                int closeIdx = text.IndexOf(c, i + 1);
                if (closeIdx > i + 1 && !char.IsWhiteSpace(text[closeIdx - 1]))
                {
                    int end = closeIdx + 1;
                    ChangeLinePart(lineStart + i, lineStart + end, el =>
                    {
                        var tf = el.TextRunProperties.Typeface;
                        el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, FontStyle.Italic, tf.Weight));
                    });
                    i = end;
                    continue;
                }
            }

            i++;
        }
    }

    private void ColorRange(int startOffset, int endOffset, IBrush brush)
    {
        if (endOffset <= startOffset)
            return;
        ChangeLinePart(startOffset, endOffset, el => el.TextRunProperties.SetForegroundBrush(brush));
    }

    private static int FindMatchingBackticks(string text, int start, int count)
    {
        for (int i = start; i <= text.Length - count; i++)
        {
            if (text[i] != '`')
                continue;

            int run = 0;
            while (i + run < text.Length && text[i + run] == '`')
                run++;

            if (run == count)
                return i;

            i += run - 1;
        }
        return -1;
    }

    private static bool IsInsideCodeFence(TextDocument doc, DocumentLine currentLine, out char fenceChar)
    {
        int startLineNum = Math.Max(1, currentLine.LineNumber - MaxBackscanLines);
        bool inFence = false;
        fenceChar = '\0';

        for (int ln = startLineNum; ln < currentLine.LineNumber; ln++)
        {
            var prev = doc.GetLineByNumber(ln);
            var text = doc.GetText(prev);
            if (!IsCodeFenceMarker(text, out char marker))
                continue;

            if (!inFence)
            {
                inFence = true;
                fenceChar = marker;
            }
            else if (marker == fenceChar)
            {
                inFence = false;
                fenceChar = '\0';
            }
        }

        return inFence;
    }

    private static bool IsCodeFenceMarker(string text, out char markerChar)
    {
        markerChar = '\0';
        int i = 0;
        while (i < text.Length && i < 3 && text[i] == ' ')
            i++;

        if (i + 2 >= text.Length)
            return false;

        char ch = text[i];
        if (ch is not ('`' or '~'))
            return false;

        if (text[i + 1] == ch && text[i + 2] == ch)
        {
            markerChar = ch;
            return true;
        }

        return false;
    }

    private static bool IsHorizontalRule(ReadOnlySpan<char> span)
    {
        char ruleChar = '\0';
        int count = 0;
        foreach (var ch in span)
        {
            if (char.IsWhiteSpace(ch))
                continue;
            if (ch is not ('-' or '*' or '_'))
                return false;
            if (ruleChar == '\0')
                ruleChar = ch;
            else if (ruleChar != ch)
                return false;
            count++;
        }
        return count >= 3;
    }
}
