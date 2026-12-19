using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DbSharper.Theming;

namespace DbSharper.Controls;

/// <summary>
/// Lightweight, NativeAOT-compatible YAML syntax highlighter for AvaloniaEdit.
/// </summary>
public sealed class YamlSyntaxHighlighter : DocumentColorizingTransformer
{
    private IBrush _keyBrush;
    private IBrush _stringBrush;
    private IBrush _numberBrush;
    private IBrush _booleanBrush;
    private IBrush _nullBrush;
    private IBrush _commentBrush;
    private IBrush _operatorBrush;
    private IBrush _anchorBrush;

    public YamlSyntaxHighlighter(ThemePalette palette)
    {
        _keyBrush = new SolidColorBrush(palette.SqlKeyword);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _booleanBrush = new SolidColorBrush(palette.SqlFunction);
        _nullBrush = new SolidColorBrush(palette.GridNullFg);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _anchorBrush = new SolidColorBrush(palette.SqlIdentifier);
    }

    public void UpdatePalette(ThemePalette palette)
    {
        _keyBrush = new SolidColorBrush(palette.SqlKeyword);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _booleanBrush = new SolidColorBrush(palette.SqlFunction);
        _nullBrush = new SolidColorBrush(palette.GridNullFg);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
        _anchorBrush = new SolidColorBrush(palette.SqlIdentifier);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        if (string.IsNullOrEmpty(text))
            return;

        int lineStart = line.Offset;
        int len = text.Length;
        int i = 0;

        while (i < len && char.IsWhiteSpace(text[i]))
            i++;

        if (i >= len)
            return;

        // Full-line comment
        if (text[i] == '#')
        {
            ColorRange(lineStart + i, lineStart + len, _commentBrush);
            return;
        }

        // Document markers --- / ...
        if ((i == 0) && (IsDocumentMarker(text, "---") || IsDocumentMarker(text, "...")))
        {
            ColorRange(lineStart, lineStart + 3, _operatorBrush);
            int rest = 3;
            while (rest < len && char.IsWhiteSpace(text[rest]))
                rest++;
            if (rest < len && text[rest] == '#')
                ColorRange(lineStart + rest, lineStart + len, _commentBrush);
            return;
        }

        // List item prefix "- "
        if (text[i] == '-' && (i + 1 == len || char.IsWhiteSpace(text[i + 1])))
        {
            ColorRange(lineStart + i, lineStart + i + 1, _operatorBrush);
            i++;
            while (i < len && char.IsWhiteSpace(text[i]))
                i++;
            if (i >= len)
                return;
        }

        // Check for mapping key before ':'
        int colonIdx = FindMappingColon(text, i);
        if (colonIdx > i)
        {
            ColorRange(lineStart + i, lineStart + colonIdx, _keyBrush);
            ColorRange(lineStart + colonIdx, lineStart + colonIdx + 1, _operatorBrush);
            i = colonIdx + 1;
            while (i < len && char.IsWhiteSpace(text[i]))
                i++;
        }

        // Colorize value portion
        ColorizeValueSegment(lineStart, text, i);
    }

    private void ColorizeValueSegment(int lineStart, string text, int start)
    {
        int len = text.Length;
        int i = start;
        if (i >= len)
            return;

        // Comment immediately after key:
        if (text[i] == '#')
        {
            ColorRange(lineStart + i, lineStart + len, _commentBrush);
            return;
        }

        // Block scalar indicator (| or >)
        if (text[i] is '|' or '>')
        {
            int indicatorEnd = i + 1;
            if (indicatorEnd < len && text[indicatorEnd] is '-' or '+')
                indicatorEnd++;
            if (indicatorEnd == len || char.IsWhiteSpace(text[indicatorEnd]))
            {
                ColorRange(lineStart + i, lineStart + indicatorEnd, _operatorBrush);
                int commentIdx = FindTrailingComment(text, indicatorEnd);
                if (commentIdx >= 0)
                    ColorRange(lineStart + commentIdx, lineStart + len, _commentBrush);
                return;
            }
        }

        // Scan inline tokens (quoted strings, anchors/aliases, comments, literals)
        int commentStart = FindTrailingComment(text, i);
        int valueEnd = commentStart >= 0 ? commentStart : len;

        while (i < valueEnd)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                int strStart = i++;
                while (i < valueEnd)
                {
                    if (c == '"' && text[i] == '\\' && i + 1 < valueEnd)
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == c)
                    {
                        if (c == '\'' && i + 1 < valueEnd && text[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                ColorRange(lineStart + strStart, lineStart + i, _stringBrush);
                continue;
            }

            if (c is '&' or '*')
            {
                int anchorStart = i++;
                while (i < valueEnd && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or ']' or '}'))
                    i++;
                ColorRange(lineStart + anchorStart, lineStart + i, _anchorBrush);
                continue;
            }

            if (c is '[' or ']' or '{' or '}' or ',')
            {
                ColorRange(lineStart + i, lineStart + i + 1, _operatorBrush);
                i++;
                continue;
            }

            // Plain scalar token up to delimiter
            int tokStart = i;
            while (i < valueEnd && text[i] is not (',' or ']' or '}'))
                i++;

            int tokEnd = i;
            while (tokEnd > tokStart && char.IsWhiteSpace(text[tokEnd - 1]))
                tokEnd--;

            if (tokEnd > tokStart)
            {
                var token = text.AsSpan(tokStart, tokEnd - tokStart);
                if (IsNullLiteral(token))
                {
                    ChangeLinePart(lineStart + tokStart, lineStart + tokEnd, el =>
                    {
                        el.TextRunProperties.SetForegroundBrush(_nullBrush);
                        var tf = el.TextRunProperties.Typeface;
                        el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, FontStyle.Italic, tf.Weight));
                    });
                }
                else if (IsBoolLiteral(token))
                {
                    ColorRange(lineStart + tokStart, lineStart + tokEnd, _booleanBrush);
                }
                else if (IsNumberLiteral(token))
                {
                    ColorRange(lineStart + tokStart, lineStart + tokEnd, _numberBrush);
                }
                else
                {
                    ColorRange(lineStart + tokStart, lineStart + tokEnd, _stringBrush);
                }
            }
        }

        if (commentStart >= 0)
            ColorRange(lineStart + commentStart, lineStart + len, _commentBrush);
    }

    private void ColorRange(int startOffset, int endOffset, IBrush brush)
    {
        if (endOffset <= startOffset)
            return;
        ChangeLinePart(startOffset, endOffset, el => el.TextRunProperties.SetForegroundBrush(brush));
    }

    private static bool IsDocumentMarker(string text, string marker)
    {
        if (!text.StartsWith(marker, StringComparison.Ordinal))
            return false;
        return text.Length == marker.Length || char.IsWhiteSpace(text[marker.Length]);
    }

    private static int FindMappingColon(string text, int start)
    {
        bool inSingle = false;
        bool inDouble = false;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inDouble)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (c == '"')
                    inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (c == '\'')
                    inSingle = false;
                continue;
            }

            if (c == '"') { inDouble = true; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                return -1;
            if (c == ':' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
                return i;
        }

        return -1;
    }

    private static int FindTrailingComment(string text, int start)
    {
        bool inSingle = false;
        bool inDouble = false;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inDouble)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                continue;
            }

            if (c == '"') { inDouble = true; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '#' && (i == start || char.IsWhiteSpace(text[i - 1])))
                return i;
        }

        return -1;
    }

    private static bool IsNullLiteral(ReadOnlySpan<char> token) =>
        token.Equals("null", StringComparison.OrdinalIgnoreCase)
        || token.Equals("~", StringComparison.Ordinal);

    private static bool IsBoolLiteral(ReadOnlySpan<char> token) =>
        token.Equals("true", StringComparison.OrdinalIgnoreCase)
        || token.Equals("false", StringComparison.OrdinalIgnoreCase)
        || token.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || token.Equals("no", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumberLiteral(ReadOnlySpan<char> token)
    {
        if (token.IsEmpty)
            return false;

        int i = 0;
        if (token[i] is '-' or '+')
            i++;
        if (i >= token.Length || !char.IsDigit(token[i]))
            return false;

        while (i < token.Length && (char.IsDigit(token[i]) || token[i] == '_'))
            i++;

        if (i < token.Length && token[i] == '.')
        {
            i++;
            if (i >= token.Length || !char.IsDigit(token[i]))
                return false;
            while (i < token.Length && (char.IsDigit(token[i]) || token[i] == '_'))
                i++;
        }

        if (i < token.Length && token[i] is 'e' or 'E')
        {
            i++;
            if (i < token.Length && token[i] is '+' or '-')
                i++;
            if (i >= token.Length || !char.IsDigit(token[i]))
                return false;
            while (i < token.Length && char.IsDigit(token[i]))
                i++;
        }

        return i == token.Length;
    }
}
