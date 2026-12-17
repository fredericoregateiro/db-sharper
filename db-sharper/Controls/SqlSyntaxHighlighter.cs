using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DbSharper.Theming;

namespace DbSharper.Controls;

public sealed class SqlSyntaxHighlighter : DocumentColorizingTransformer
{
    private static readonly HashSet<string> Keywords =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "SELECT", "DISTINCT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS", "NULL",
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "USING",
        "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "LIMIT", "OFFSET", "FETCH",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "REPLACE",
        "CREATE", "ALTER", "DROP", "TRUNCATE", "TABLE", "VIEW", "INDEX", "TRIGGER",
        "PRIMARY", "KEY", "FOREIGN", "REFERENCES", "UNIQUE", "CHECK", "DEFAULT", "CONSTRAINT",
        "AS", "CASE", "WHEN", "THEN", "ELSE", "END", "EXISTS", "BETWEEN", "LIKE", "ILIKE",
        "UNION", "ALL", "INTERSECT", "EXCEPT", "WITH", "RECURSIVE",
        "EXPLAIN", "ANALYZE", "QUERY", "PLAN", "FORMAT", "JSON", "BUFFERS",
        "BEGIN", "COMMIT", "ROLLBACK", "TRANSACTION", "PRAGMA", "SHOW", "DESCRIBE", "GRANT", "REVOKE",
        "TRUE", "FALSE", "RETURNING", "CASCADE", "IF", "AUTOINCREMENT"
    ];

    private static readonly HashSet<string> Functions =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "NULLIF", "IFNULL",
        "LOWER", "UPPER", "LENGTH", "TRIM", "LTRIM", "RTRIM", "SUBSTR", "SUBSTRING",
        "REPLACE", "CONCAT", "CAST", "ROUND", "ABS", "FLOOR", "CEIL",
        "NOW", "CURRENT_TIMESTAMP", "CURRENT_DATE", "DATE", "DATETIME", "STRFTIME", "JSON_EXTRACT"
    ];

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KeywordLookup =
        Keywords.GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> FunctionLookup =
        Functions.GetAlternateLookup<ReadOnlySpan<char>>();

    private IBrush _keywordBrush;
    private IBrush _functionBrush;
    private IBrush _stringBrush;
    private IBrush _numberBrush;
    private IBrush _commentBrush;
    private IBrush _identifierBrush;
    private IBrush _operatorBrush;
    private FontFamily? _cachedBaseFamily;
    private Typeface? _cachedKeywordTypeface;

    public SqlSyntaxHighlighter(ThemePalette palette)
    {
        _keywordBrush = new SolidColorBrush(palette.SqlKeyword);
        _functionBrush = new SolidColorBrush(palette.SqlFunction);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _identifierBrush = new SolidColorBrush(palette.SqlIdentifier);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
    }

    public void UpdatePalette(ThemePalette palette)
    {
        _keywordBrush = new SolidColorBrush(palette.SqlKeyword);
        _functionBrush = new SolidColorBrush(palette.SqlFunction);
        _stringBrush = new SolidColorBrush(palette.SqlString);
        _numberBrush = new SolidColorBrush(palette.SqlNumber);
        _commentBrush = new SolidColorBrush(palette.SqlComment);
        _identifierBrush = new SolidColorBrush(palette.SqlIdentifier);
        _operatorBrush = new SolidColorBrush(palette.SqlOperator);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        if (string.IsNullOrEmpty(text))
            return;

        int lineStart = line.Offset;
        int len = text.Length;
        int i = 0;

        // Check if line starts inside a multi-line /* ... */ block comment
        if (IsInsideBlockComment(CurrentContext.Document, lineStart))
        {
            int endIdx = text.IndexOf("*/", StringComparison.Ordinal);
            if (endIdx < 0)
            {
                ChangeLinePart(lineStart, lineStart + len, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_commentBrush);
                });
                return;
            }
            int closeEnd = endIdx + 2;
            ChangeLinePart(lineStart, lineStart + closeEnd, el =>
            {
                el.TextRunProperties.SetForegroundBrush(_commentBrush);
            });
            i = closeEnd;
        }

        while (i < len)
        {
            char c = text[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // Line comment --
            if (c == '-' && i + 1 < len && text[i + 1] == '-')
            {
                ChangeLinePart(lineStart + i, lineStart + len, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_commentBrush);
                });
                return;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                int start = i;
                int closeIdx = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = closeIdx >= 0 ? closeIdx + 2 : len;
                ChangeLinePart(lineStart + start, lineStart + end, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_commentBrush);
                });
                i = end;
                continue;
            }

            // Single-quoted string
            if (c == '\'')
            {
                int start = i++;
                while (i < len)
                {
                    if (text[i] == '\'')
                    {
                        i++;
                        if (i < len && text[i] == '\'') { i++; continue; }
                        break;
                    }
                    i++;
                }
                ChangeLinePart(lineStart + start, lineStart + i, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_stringBrush);
                });
                continue;
            }

            // Quoted identifier "..." or `...`
            if (c is '"' or '`')
            {
                int start = i++;
                while (i < len)
                {
                    if (text[i] == c)
                    {
                        i++;
                        if (i < len && text[i] == c) { i++; continue; }
                        break;
                    }
                    i++;
                }
                ChangeLinePart(lineStart + start, lineStart + i, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_identifierBrush);
                });
                continue;
            }

            // Numbers
            if (char.IsDigit(c))
            {
                int start = i++;
                while (i < len && (char.IsDigit(text[i]) || text[i] == '.'))
                    i++;
                ChangeLinePart(lineStart + start, lineStart + i, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_numberBrush);
                });
                continue;
            }

            // Words (keywords, functions, identifiers)
            if (char.IsLetter(c) || c == '_')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i++;

                var wordSpan = text.AsSpan(start, i - start);
                if (KeywordLookup.Contains(wordSpan))
                {
                    ChangeLinePart(lineStart + start, lineStart + i, el =>
                    {
                        el.TextRunProperties.SetForegroundBrush(_keywordBrush);
                        var family = el.TextRunProperties.Typeface.FontFamily;
                        if (_cachedKeywordTypeface is null || !Equals(_cachedBaseFamily, family))
                        {
                            _cachedBaseFamily = family;
                            _cachedKeywordTypeface = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
                        }
                        el.TextRunProperties.SetTypeface(_cachedKeywordTypeface.Value);
                    });
                }
                else if (FunctionLookup.Contains(wordSpan))
                {
                    ChangeLinePart(lineStart + start, lineStart + i, el =>
                    {
                        el.TextRunProperties.SetForegroundBrush(_functionBrush);
                    });
                }
                continue;
            }

            // Operators
            if (c is '=' or '<' or '>' or '!' or '+' or '-' or '*' or '/' or '%')
            {
                ChangeLinePart(lineStart + i, lineStart + i + 1, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(_operatorBrush);
                });
            }

            i++;
        }
    }

    private static bool IsInsideBlockComment(TextDocument doc, int offset)
    {
        if (offset <= 0)
            return false;

        int searchStart = Math.Max(0, offset - 4096);
        var slice = doc.GetText(searchStart, offset - searchStart);
        int lastOpen = slice.LastIndexOf("/*", StringComparison.Ordinal);
        if (lastOpen < 0)
            return false;

        int lastClose = slice.LastIndexOf("*/", StringComparison.Ordinal);
        return lastOpen > lastClose;
    }
}
