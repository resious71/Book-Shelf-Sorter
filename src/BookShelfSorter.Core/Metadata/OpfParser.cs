using System.Xml;
using System.Xml.Linq;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

/// <summary>EPUB과 calibre가 함께 쓰는 OPF 형식을 읽는다.</summary>
public static class OpfParser
{
    public static BookMetadata Parse(Stream stream)
    {
        var root = SafeXml.Load(stream).Root ?? throw new DamagedBookException("책 정보가 비어 있음");
        // 잘못된 이름 공간을 쓰는 파일이 많아 요소 이름만 비교한다.
        var meta = root.Descendants().FirstOrDefault(x => x.Name.LocalName == "metadata") ?? root;
        List<XElement> Named(string name) =>
            meta.Descendants().Where(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        var metas = Named("meta");

        string? Named3(string property, string? refines = null) => metas
            .FirstOrDefault(x => Attribute(x, "property") == property && (refines is null || Attribute(x, "refines") == "#" + refines))?.Value;
        string? Named2(string name) => metas.Select(x => Attribute(x, "name") == name ? Attribute(x, "content") : null).FirstOrDefault(x => x is not null);

        var series = MetadataText.Clean(Named2("calibre:series"));
        var index = Named2("calibre:series_index");
        if (series is null && metas.FirstOrDefault(x => Attribute(x, "property") == "belongs-to-collection") is { } collection)
        {
            series = MetadataText.Clean(collection.Value);
            index = Attribute(collection, "id") is { } id ? Named3("group-position", id) : null;
        }

        var creators = Named("creator");
        var authors = creators.Where(x => IsAuthor(x, metas)).ToList();
        return new BookMetadata
        {
            Title = MetadataText.CleanTitle(Named("title").FirstOrDefault()?.Value),
            Authors = MetadataText.CleanAuthors((authors.Count > 0 ? authors : creators).Select(x => x.Value)),
            Subjects = MetadataText.CleanList(Named("subject").Select(x => x.Value)),
            Series = series,
            SeriesIndex = series is null ? null : CleanIndex(index),
            Isbn = Named("identifier").Select(x => MetadataText.FindIsbn(x.Value.Replace("urn:isbn:", "", StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(x => x is not null),
            Publisher = MetadataText.Clean(Named("publisher").FirstOrDefault()?.Value),
            Language = MetadataText.Clean(Named("language").FirstOrDefault()?.Value),
        };
    }

    /// <summary>calibre는 1권을 "1.0"으로 적는다.</summary>
    public static string? CleanIndex(string? value)
    {
        var text = MetadataText.Clean(value);
        return text is not null && text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;
    }

    /// <summary>역할이 적혀 있으면 지은이(aut)만 고른다. 옮긴이나 그린이를 저자로 쓰지 않기 위해서다.</summary>
    private static bool IsAuthor(XElement creator, List<XElement> metas)
    {
        var id = Attribute(creator, "id");
        var role = Attribute(creator, "role") ?? (id is null ? null : metas
            .FirstOrDefault(x => Attribute(x, "property") == "role" && Attribute(x, "refines") == "#" + id)?.Value.Trim());
        return role is null or "" or "aut";
    }

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(x => x.Name.LocalName == localName)?.Value;
}

public static class SafeXml
{
    /// <summary>외부 파일을 불러오거나 내용을 부풀리는 XML을 막는다.</summary>
    public static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = 50_000_000,
        CheckCharacters = false,
    };

    public static XDocument Load(Stream stream)
    {
        using var reader = XmlReader.Create(stream, Settings);
        return XDocument.Load(reader);
    }
}
