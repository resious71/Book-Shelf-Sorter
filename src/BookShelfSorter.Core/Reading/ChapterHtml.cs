using System.Text;

namespace BookShelfSorter.Core.Reading;

/// <summary>EPUB의 XHTML을 브라우저가 너그럽게 읽는 HTML로 바꾼다. 문법이 틀린 책도 열 수 있다. 스크립트는 뺀다.</summary>
internal static class ChapterHtml
{
    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };

    public static string Clean(string text)
    {
        var html = new StringBuilder("<!DOCTYPE html>", text.Length + 1024);
        for (var i = 0; i < text.Length;)
        {
            var open = text.IndexOf('<', i);
            if (open < 0)
            {
                html.Append(text, i, text.Length - i);
                break;
            }
            html.Append(text, i, open - i);
            var rest = text.AsSpan(open);
            if (rest.StartsWith("<!--")) i = Copy(text, open, "-->", html);
            else if (rest.StartsWith("<![CDATA[")) i = Copy(text, open, "]]>", html);
            else if (rest.StartsWith("<?")) i = After(text, open, "?>");
            else if (rest.StartsWith("<!")) i = SkipDocType(text, open);
            else if (rest.Length > 1 && (char.IsAsciiLetter(rest[1]) || rest[1] == '/')) i = Tag(text, open, html);
            else
            {
                html.Append('<');
                i = open + 1;
            }
        }
        return html.ToString();
    }

    private static int Tag(string text, int open, StringBuilder html)
    {
        var isEnd = text[open + 1] == '/';
        var start = open + (isEnd ? 2 : 1);
        var nameEnd = start;
        while (nameEnd < text.Length && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is ':' or '-' or '_' or '.')) nameEnd++;
        var close = nameEnd;
        for (var quote = '\0'; close < text.Length && (quote != '\0' || text[close] != '>'); close++)
            if (quote != '\0') quote = text[close] == quote ? '\0' : quote;
            else if (text[close] is '"' or '\'') quote = text[close];
        if (close >= text.Length) // 닫히지 않은 따옴표. 가장 가까운 끝에서 자른다.
        {
            close = text.IndexOf('>', nameEnd);
            if (close < 0) return text.Length;
        }
        var name = text[start..nameEnd];
        if (name.IndexOf(':') is >= 0 and var colon) name = name[(colon + 1)..]; // svg:svg, html:p
        if (isEnd)
        {
            html.Append("</").Append(name).Append('>');
            return close + 1;
        }
        var isClosed = text[close - 1] == '/' && close - 1 >= nameEnd;
        var attributes = text.AsSpan(nameEnd, close - nameEnd - (isClosed ? 1 : 0));
        if (name.Equals("script", StringComparison.OrdinalIgnoreCase)) return isClosed ? close + 1 : After(text, close, "</script>");
        // 다른 주소로 보내거나 상대 주소의 기준을 바꾸는 것은 뺀다.
        if (name.Equals("base", StringComparison.OrdinalIgnoreCase) || name.Equals("meta", StringComparison.OrdinalIgnoreCase) && attributes.Contains("http-equiv", StringComparison.OrdinalIgnoreCase)) return close + 1;
        html.Append('<').Append(name).Append(attributes).Append('>');
        if (isClosed && !Void.Contains(name)) html.Append("</").Append(name).Append('>');
        return close + 1;
    }

    private static int After(string text, int from, string end) => text.IndexOf(end, from, StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? at + end.Length : text.Length;

    private static int Copy(string text, int from, string end, StringBuilder html)
    {
        var next = After(text, from, end);
        html.Append(text, from, next - from);
        return next;
    }

    private static int SkipDocType(string text, int from)
    {
        var close = text.IndexOf('>', from);
        var inner = text.IndexOf('[', from);
        if (inner >= 0 && inner < close) close = text.IndexOf("]>", inner, StringComparison.Ordinal) is >= 0 and var end ? end + 1 : close;
        return close < 0 ? text.Length : close + 1;
    }
}
