using System.Net;
using System.Text;
using System.Xml.Linq;
using BookShelfSorter.Core.Metadata;

namespace BookShelfSorter.Core.Reading;

/// <summary>FB2의 맨 위 section 하나를 장 하나로 보여준다.</summary>
public sealed class Fb2Content : PreparedContent
{
    private int _titles;

    private protected override string Style => "p{margin:0 0 .5em;text-indent:1em}h1,h2,h3{text-align:center}h1 p,h2 p,h3 p{text-indent:0;margin:0}cite,.epigraph{display:block;margin:1em 2em}.poem{margin:1em 2em}.poem p,td p{text-indent:0}img{display:block;margin:1em auto}";

    static Fb2Content() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal Fb2Content(Stream stream)
    {
        var root = SafeXml.Load(stream).Root!;
        stream.Dispose();
        if (root.Name.LocalName != "FictionBook") throw new DamagedBookException("FB2 형식이 아닌 파일");
        foreach (var binary in root.Elements().Where(x => x.Name.LocalName == "binary"))
        {
            var data = new byte[binary.Value.Length];
            if (binary.Attribute("id")?.Value is { } id && Convert.TryFromBase64String(binary.Value, data, out var length)) Images.TryAdd(id, data[..length]);
        }
        foreach (var body in root.Elements().Where(x => x.Name.LocalName == "body"))
        {
            var front = new StringBuilder();
            foreach (var part in body.Elements())
            {
                if (part.Name.LocalName != "section")
                {
                    Write(part, front, 0);
                    continue;
                }
                Flush(front);
                var page = new StringBuilder();
                Write(part, page, 0);
                Flush(page);
            }
            Flush(front);
        }
        Kind = ReadKind.Flow;
        Chapters = [.. Pages.Select((x, i) => new ReadChapter(PathOf(i), Math.Max(1, x.Length)))];
    }

    private void Flush(StringBuilder page)
    {
        if (page.Length > 0) Pages.Add(page.ToString());
        page.Clear();
    }

    private void Write(XElement element, StringBuilder html, int level)
    {
        var id = element.Attribute("id")?.Value is { } name ? $" id=\"{WebUtility.HtmlEncode(name)}\"" : "";
        switch (element.Name.LocalName)
        {
            case "section":
                Wrap("div", level + 1);
                break;
            case "title":
                var mark = $"t{_titles++}";
                var title = string.Join(' ', element.Elements().Select(x => x.Value.Trim()).Where(x => x.Length > 0));
                if (title.Length > 0) Headings.Add(new ReadHeading(title, Math.Max(0, level - 1), PathOf(Pages.Count), mark));
                id = $" id=\"{mark}\"";
                Wrap($"h{Math.Clamp(level, 1, 3)}", level);
                break;
            case "image":
                var href = element.Attributes().FirstOrDefault(x => x.Name.LocalName == "href")?.Value.TrimStart('#');
                if (href is not null && Images.ContainsKey(href)) html.Append($"<img{id} src=\"../i/{Uri.EscapeDataString(href)}\">");
                break;
            case "a":
                var to = element.Attributes().FirstOrDefault(x => x.Name.LocalName == "href")?.Value ?? "";
                id += $" href=\"{WebUtility.HtmlEncode(to)}\"";
                Wrap("a", level);
                break;
            case "empty-line": html.Append("<p>&nbsp;</p>"); break;
            case "p" or "v" or "subtitle" or "text-author" or "date": Wrap("p", level); break;
            case "emphasis": Wrap("em", level); break;
            case "strong" or "table" or "tr" or "td" or "th" or "sub" or "sup" or "code" or "cite": Wrap(element.Name.LocalName, level); break;
            case "strikethrough": Wrap("s", level); break;
            case "poem" or "epigraph": id += $" class=\"{element.Name.LocalName}\""; Wrap("div", level); break;
            default: Wrap("div", level); break;
        }

        void Wrap(string tag, int inner)
        {
            html.Append($"<{tag}{id}>");
            foreach (var node in element.Nodes())
                if (node is XText text) html.Append(WebUtility.HtmlEncode(text.Value));
                else if (node is XElement child) Write(child, html, inner);
            html.Append($"</{tag}>");
        }
    }
}
