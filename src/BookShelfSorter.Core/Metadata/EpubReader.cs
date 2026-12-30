using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BookShelfSorter.Core.Metadata;

internal static partial class EpubReader
{
    // 판권면은 앞쪽이나 맨 뒤에 있다. 본문을 모두 읽지 않도록 글의 처음과 끝만 본다(R79).
    private const int FrontPages = 6, BackPages = 4, MaxPageBytes = 2 * 1024 * 1024, EdgeLetters = 20_000;

    public static ReadResult Read(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var opf = FindOpf(zip) ?? throw new DamagedBookException("책 정보가 없는 EPUB");
        var protection = FindProtection(zip);
        using var opfStream = opf.Open();
        var metadata = OpfParser.Parse(opfStream);
        if (protection is null && FindNumber(zip, opf) is { } number) metadata = metadata with { Isbn = metadata.Isbn ?? number.Isbn, AddCode = number.AddCode };
        return new ReadResult(metadata, protection);
    }

    /// <summary>판권면에서 ISBN과 부가기호만 찾는다. 읽은 글은 저장하지 않는다.</summary>
    private static BookNumber? FindNumber(ZipArchive zip, ZipArchiveEntry opf)
    {
        BookNumber? first = null;
        try
        {
            foreach (var page in EdgePages(zip, opf))
            {
                if (page.Length > MaxPageBytes || Read(page) is not { } text || !text.Contains("ISBN", StringComparison.OrdinalIgnoreCase)) continue;
                var found = BookNumber.Find(text);
                if (found?.AddCode is not null) return found;
                first ??= found;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException && !MetadataService.IsAccessError(e))
        {
            // 판권면을 읽지 못해도 책 전체를 손상된 것으로 보지 않는다.
        }
        return first;
    }

    private static IEnumerable<ZipArchiveEntry> EdgePages(ZipArchive zip, ZipArchiveEntry opf)
    {
        using var stream = opf.Open();
        var root = SafeXml.Load(stream).Root!;
        var folder = opf.FullName.Replace('\\', '/') is var name && name.LastIndexOf('/') is >= 0 and var at ? name[..(at + 1)] : "";
        var hrefs = new Dictionary<string, string>();
        foreach (var item in root.Descendants().Where(x => x.Name.LocalName == "item"))
            if (item.Attribute("id")?.Value is { } id && item.Attribute("href")?.Value is { } href) hrefs.TryAdd(id, Uri.UnescapeDataString(href.Split('#')[0]));
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries) entries.TryAdd(entry.FullName.Replace('\\', '/'), entry);
        var pages = root.Descendants().Where(x => x.Name.LocalName == "itemref").Select(x => x.Attribute("idref")?.Value).OfType<string>()
            .Select(x => hrefs.TryGetValue(x, out var href) ? entries.GetValueOrDefault(folder + href) : null).OfType<ZipArchiveEntry>().ToList();
        // 이름으로 판권면인 것을 알 수 있으면 먼저 본다.
        return pages.Where(x => CopyrightName().IsMatch(x.FullName)).Concat(pages.Take(FrontPages)).Concat(pages.TakeLast(BackPages).Reverse()).Distinct().ToList();
    }

    private static string Read(ZipArchiveEntry page)
    {
        using var reader = new StreamReader(page.Open(), Encoding.UTF8);
        var html = reader.ReadToEnd();
        // 줄을 나누는 태그만 띄우고 나머지는 붙여, 태그로 나뉜 번호를 잇는다.
        var text = WebUtility.HtmlDecode(Tag().Replace(BlockTag().Replace(html, "\n"), ""));
        return text.Length <= EdgeLetters * 2 ? text : text[..EdgeLetters] + "\n\n" + text[^EdgeLetters..];
    }

    [GeneratedRegex(@"copyright|colophon|판권|imprint", RegexOptions.IgnoreCase)]
    private static partial Regex CopyrightName();
    [GeneratedRegex(@"<(?:/?(?:p|div|br|td|tr|li|h\d|table|title)\b[^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTag();
    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tag();

    internal static ZipArchiveEntry? FindOpf(ZipArchive zip)
    {
        if (Find(zip, "META-INF/container.xml") is { } container)
        {
            using var stream = container.Open();
            var path = SafeXml.Load(stream).Descendants().FirstOrDefault(x => x.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
            if (path is not null && Find(zip, Uri.UnescapeDataString(path)) is { } opf) return opf;
        }
        return zip.Entries.FirstOrDefault(x => x.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>글꼴만 암호화한 책은 읽을 수 있으므로 보호된 책으로 보지 않는다.</summary>
    internal static string? FindProtection(ZipArchive zip)
    {
        if (Find(zip, "META-INF/rights.xml") is not null || Find(zip, "META-INF/license.lcpl") is not null) return "DRM이 있는 책";
        if (Find(zip, "META-INF/encryption.xml") is not { } entry) return null;
        using var stream = entry.Open();
        var locked = SafeXml.Load(stream).Descendants()
            .Where(x => x.Name.LocalName == "EncryptedData")
            .Any(x => !IsFontObfuscation(x));
        return locked ? "DRM이 있는 책" : null;
    }

    private static bool IsFontObfuscation(XElement data)
    {
        var algorithm = data.Elements().FirstOrDefault(x => x.Name.LocalName == "EncryptionMethod")?.Attribute("Algorithm")?.Value;
        return algorithm is "http://www.idpf.org/2008/embedding" or "http://ns.adobe.com/pdf/enc#RC";
    }

    private static ZipArchiveEntry? Find(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
}
