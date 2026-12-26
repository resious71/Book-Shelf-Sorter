using System.Xml.Linq;
using BookShelfSorter.Core.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace BookShelfSorter.Core.Metadata;

/// <summary>만화책 압축 파일을 읽는다. 확장자와 실제 압축 방식이 다른 파일이 많아 내용으로 방식을 판단한다.</summary>
internal static class ComicReader
{
    public static ReadResult Read(Stream stream)
    {
        const string locked = "암호가 있는 만화책";
        try
        {
            using var archive = ArchiveFactory.Open(stream);
            var files = archive.Entries.Where(x => !x.IsDirectory).ToList();
            if (files.Count == 0) throw new DamagedBookException("내용이 없는 만화책");
            if (files.Any(x => x.IsEncrypted)) return new ReadResult(BookMetadata.Empty, locked);
            var info = files.FirstOrDefault(x => Path.GetFileName(x.Key ?? "").Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
            if (info is null) return new ReadResult(BookMetadata.Empty);
            using var entry = info.OpenEntryStream();
            return new ReadResult(Parse(SafeXml.Load(entry)));
        }
        catch (CryptographicException)
        {
            return new ReadResult(BookMetadata.Empty, locked);
        }
    }

    private static BookMetadata Parse(XDocument document)
    {
        string? Value(string name) => MetadataText.Clean(document.Root?.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value);
        var series = Value("Series");
        return new BookMetadata
        {
            Title = MetadataText.CleanTitle(Value("Title")) ?? series,
            Authors = MetadataText.CleanAuthors(MetadataText.Split(Value("Writer") ?? Value("Penciller"), ',')),
            Subjects = MetadataText.Split(Value("Genre"), ','),
            Series = series,
            SeriesIndex = series is null ? null : Value("Number") ?? Value("Volume"),
            Isbn = MetadataText.FindIsbn(Value("GTIN")),
            Publisher = Value("Publisher"),
            Language = Value("LanguageISO"),
        };
    }
}
