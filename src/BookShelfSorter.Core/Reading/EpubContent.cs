using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using BookShelfSorter.Core.Metadata;

namespace BookShelfSorter.Core.Reading;

public sealed partial class EpubContent : BookContent
{
    private const long MaxFile = 200L * 1024 * 1024;
    private readonly ZipArchive _zip;
    private readonly SemaphoreSlim _lock = new(1);
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<ReadHeading> _headings;

    internal EpubContent(Stream stream)
    {
        _zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (EpubReader.FindProtection(_zip) is { } protection) throw new UnreadableBookException($"{protection}은 독서대에서 읽을 수 없습니다.");
        foreach (var entry in _zip.Entries) _entries.TryAdd(entry.FullName.Replace('\\', '/'), entry);
        var opf = EpubReader.FindOpf(_zip) ?? throw new DamagedBookException("책 정보가 없는 EPUB");
        var opfPath = opf.FullName.Replace('\\', '/');
        var root = Load(opf).Root!;
        var items = new Dictionary<string, (string Path, string Type, string Properties)>();
        foreach (var item in Find(root, "item"))
        {
            if (Value(item, "id") is not { } id || Value(item, "href") is not { } href) continue;
            var path = Resolve(opfPath, href).Path;
            items.TryAdd(id, (path, Value(item, "media-type") ?? "", Value(item, "properties") ?? ""));
            _types.TryAdd(path, Value(item, "media-type") ?? "");
        }
        var spine = Find(root, "spine").FirstOrDefault();
        var chapters = new List<ReadChapter>();
        // linear="no"인 쪽(미주 따위)도 링크로 갈 수 있게 뒤에 둔다.
        foreach (var isLinear in (bool[])[true, false])
            foreach (var reference in spine?.Elements().Where(x => x.Name.LocalName == "itemref") ?? [])
            {
                if (Value(reference, "linear") == "no" == isLinear || Value(reference, "idref") is not { } id || !items.TryGetValue(id, out var item)) continue;
                if (_entries.TryGetValue(item.Path, out var entry) && _pages.Add(item.Path)) chapters.Add(new ReadChapter(item.Path, Math.Max(1, entry.Length)));
            }
        Chapters = chapters;
        IsRightToLeft = spine is not null && Value(spine, "page-progression-direction") == "rtl";
        Kind = Find(root, "meta").Any(x => Value(x, "property") == "rendition:layout" && x.Value.Trim() == "pre-paginated") ? ReadKind.Fixed : ReadKind.Flow;
        _headings = ReadHeadings(items.Values.FirstOrDefault(x => x.Properties.Split(' ').Contains("nav")).Path,
            spine is not null && Value(spine, "toc") is { } toc && items.TryGetValue(toc, out var ncx) ? ncx.Path : items.Values.FirstOrDefault(x => x.Type == "application/x-dtbncx+xml").Path);
    }

    public override Task<IReadOnlyList<ReadHeading>> GetHeadingsAsync(CancellationToken ct) => Task.FromResult(_headings);

    public override async Task<ReadResource?> GetAsync(string path, int width, CancellationToken ct)
    {
        if (!_entries.TryGetValue(path, out var entry) || entry.Length > MaxFile) return null;
        await _lock.WaitAsync(ct).ConfigureAwait(false); // 압축 파일은 한 번에 하나씩만 읽을 수 있다.
        byte[] data;
        try { data = await Task.Run(() => ReadAll(entry), ct).ConfigureAwait(false); }
        finally { _lock.Release(); }
        var type = _types.GetValueOrDefault(path) is { Length: > 0 } known ? known : TypeByName(path);
        if (type.StartsWith("image/", StringComparison.Ordinal) && type != "image/svg+xml" && ImageType(data) is var real && real.StartsWith("image/", StringComparison.Ordinal)) type = real;
        if (!_pages.Contains(path)) return new ReadResource(data, type);
        // 그림이 바로 쪽인 책도 있다.
        if (type.StartsWith("image/", StringComparison.Ordinal) && width != Raw)
            return ReadResource.Page($"<!DOCTYPE html><html><body><img src=\"{Uri.EscapeDataString(Path.GetFileName(path))}?w={Raw}\"></body></html>");
        return type.StartsWith("image/", StringComparison.Ordinal) ? new ReadResource(data, type) : ReadResource.Page(ChapterHtml.Clean(Decode(data)));
    }

    /// <summary>쪽으로 감싸지 않은 그림 자체를 달라는 표시.</summary>
    private const int Raw = -1;

    private IReadOnlyList<ReadHeading> ReadHeadings(string? nav, string? ncx)
    {
        try
        {
            if (nav is not null && _entries.TryGetValue(nav, out var page))
            {
                var root = Load(page).Root!;
                var list = Find(root, "nav").FirstOrDefault(x => x.Attributes().Any(a => a.Name.LocalName == "type" && a.Value.Contains("toc"))) ?? Find(root, "nav").FirstOrDefault();
                if (list is not null && FromNav(list, nav, 0).ToList() is { Count: > 0 } found) return found;
            }
        }
        catch (Exception e) when (e is XmlException or InvalidDataException) { } // 목차가 깨졌으면 다른 목차를 본다.
        try
        {
            if (ncx is not null && _entries.TryGetValue(ncx, out var map))
                return [.. Find(Load(map).Root!, "navMap").Take(1).SelectMany(x => FromNcx(x, ncx, 0))];
        }
        catch (Exception e) when (e is XmlException or InvalidDataException) { }
        return [];
    }

    private IEnumerable<ReadHeading> FromNav(XElement parent, string from, int level)
    {
        foreach (var item in parent.Elements().Where(x => x.Name.LocalName == "ol").SelectMany(x => x.Elements()).Where(x => x.Name.LocalName == "li"))
        {
            var label = item.Elements().FirstOrDefault(x => x.Name.LocalName is "a" or "span");
            if (label is not null && Make(label.Value, Value(label, "href"), from, level) is { } heading) yield return heading;
            foreach (var child in FromNav(item, from, level + 1)) yield return child;
        }
    }

    private IEnumerable<ReadHeading> FromNcx(XElement parent, string from, int level)
    {
        foreach (var point in parent.Elements().Where(x => x.Name.LocalName == "navPoint"))
        {
            var label = point.Elements().FirstOrDefault(x => x.Name.LocalName == "navLabel")?.Value ?? "";
            var href = point.Elements().FirstOrDefault(x => x.Name.LocalName == "content") is { } content ? Value(content, "src") : null;
            if (Make(label, href, from, level) is { } heading) yield return heading;
            foreach (var child in FromNcx(point, from, level + 1)) yield return child;
        }
    }

    private ReadHeading? Make(string title, string? href, string from, int level)
    {
        title = Space().Replace(title, " ").Trim();
        if (title.Length == 0) return null;
        var (path, fragment) = href is null ? ("", "") : Resolve(from, href);
        // 가리키는 곳이 없는 제목은 묶음 이름으로만 보여준다.
        return _pages.TryGetValue(path, out var known) ? new ReadHeading(title, level, known, fragment) : new ReadHeading(title, level, "", "");
    }

    /// <summary>책 안의 상대 주소를 압축 파일 안의 경로로 바꾼다.</summary>
    internal static (string Path, string Fragment) Resolve(string from, string href)
    {
        var parts = WebUtility.HtmlDecode(href).Split('#', 2);
        var fragment = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
        if (parts[0].Length == 0) return (from, fragment);
        var folders = parts[0].StartsWith('/') ? [] : from.Split('/')[..^1].ToList();
        foreach (var part in Uri.UnescapeDataString(parts[0].Split('?')[0]).Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (part == "..") folders.RemoveRange(Math.Max(0, folders.Count - 1), Math.Min(1, folders.Count));
            else if (part != ".") folders.Add(part);
        return (string.Join('/', folders), fragment);
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream((int)Math.Min(entry.Length, 16 * 1024 * 1024));
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>대개 UTF-8이고, 아니면 첫 줄에 적힌 인코딩을 따른다.</summary>
    private static string Decode(byte[] data)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.UTF8;
        if (XmlEncoding().Match(Encoding.ASCII.GetString(data, 0, Math.Min(200, data.Length))) is { Success: true } named)
        {
            try { encoding = Encoding.GetEncoding(named.Groups[1].Value); }
            catch (ArgumentException) { }
        }
        using var reader = new StreamReader(new MemoryStream(data), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return SafeXml.Load(stream);
    }

    private static IEnumerable<XElement> Find(XElement root, string name) => root.Descendants().Where(x => x.Name.LocalName == name);
    private static string? Value(XElement element, string name) => element.Attribute(name)?.Value;

    private static string TypeByName(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".css" => "text/css", ".svg" => "image/svg+xml", ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp",
        ".ttf" => "font/ttf", ".otf" => "font/otf", ".woff" => "font/woff", ".woff2" => "font/woff2", ".html" or ".xhtml" or ".htm" => "text/html", _ => "application/octet-stream",
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
    [GeneratedRegex("""^\W*<\?xml[^>]*encoding=["']([\w-]+)["']""")]
    private static partial Regex XmlEncoding();

    public override void Dispose()
    {
        _zip.Dispose();
    }
}
