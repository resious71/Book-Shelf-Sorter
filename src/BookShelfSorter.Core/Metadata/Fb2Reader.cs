using System.Text;
using System.Xml;
using System.Xml.Linq;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

internal static class Fb2Reader
{
    static Fb2Reader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ReadResult Read(Stream stream)
    {
        using var reader = XmlReader.Create(stream, SafeXml.Settings);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "FictionBook")
            throw new DamagedBookException("FB2 형식이 아닌 파일");
        // 본문은 읽지 않고 앞쪽의 책 정보만 읽는다.
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "description")
                return new ReadResult(Parse((XElement)XNode.ReadFrom(reader)));
        }
        throw new DamagedBookException("책 정보가 없는 FB2");
    }

    private static BookMetadata Parse(XElement description)
    {
        var title = Child(description, "title-info");
        var publish = Child(description, "publish-info");
        var sequence = Child(title, "sequence") ?? Child(publish, "sequence");
        var series = MetadataText.Clean(sequence?.Attribute("name")?.Value);
        return new BookMetadata
        {
            Title = MetadataText.CleanTitle(Child(title, "book-title")?.Value),
            Authors = MetadataText.CleanAuthors(Children(title, "author").Select(Name)),
            Subjects = MetadataText.CleanList(Children(title, "genre").Select(x => x.Value)),
            Series = series,
            SeriesIndex = series is null ? null : MetadataText.Clean(sequence?.Attribute("number")?.Value),
            Isbn = MetadataText.FindIsbn(Child(publish, "isbn")?.Value),
            Publisher = MetadataText.Clean(Child(publish, "publisher")?.Value),
            Language = MetadataText.Clean(Child(title, "lang")?.Value),
        };
    }

    private static string? Name(XElement author)
    {
        var parts = new[] { "first-name", "middle-name", "last-name" }.Select(x => Child(author, x)?.Value.Trim());
        var name = string.Join(' ', parts.Where(x => !string.IsNullOrEmpty(x)));
        return name.Length > 0 ? name : Child(author, "nickname")?.Value;
    }

    private static IEnumerable<XElement> Children(XElement? parent, string name) =>
        parent?.Elements().Where(x => x.Name.LocalName == name) ?? [];

    private static XElement? Child(XElement? parent, string name) => Children(parent, name).FirstOrDefault();
}
