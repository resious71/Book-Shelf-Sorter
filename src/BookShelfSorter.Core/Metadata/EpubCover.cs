using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VersOne.Epub.Options;

namespace BookShelfSorter.Core.Metadata;

/// <summary>EPUB의 표지를 찾는다. 표지로 적힌 그림, 표지 쪽의 그림, 이름이 표지인 그림, 앞쪽의 그림 순서로 본다.</summary>
internal static partial class EpubCover
{
    private const int FrontPages = 3, PicturesInPage = 3;

    public static IEnumerable<CoverCandidate> Find(Stream stream)
    {
        foreach (var x in CoverReader.Safely(() => Marked(stream))) yield return x;
        stream.Position = 0;
        foreach (var x in CoverReader.Safely(() => Search(stream))) yield return x;
    }

    private static List<CoverCandidate> Marked(Stream stream)
    {
        using var book = VersOne.Epub.EpubReader.OpenBook(new KeepOpen(stream), new EpubReaderOptions(EpubReaderOptionsPreset.IGNORE_ALL_ERRORS));
        return book?.ReadCover() is { } data ? [new(data)] : [];
    }

    private static IEnumerable<CoverCandidate> Search(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var files = new Files(zip);
        XElement? root = null;
        var folder = "";
        try
        {
            if (EpubReader.FindOpf(zip) is { } opf)
            {
                using var text = opf.Open();
                root = SafeXml.Load(text).Root;
                folder = Files.FolderOf(opf.FullName);
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException) { } // 책 정보가 깨졌으면 파일 이름으로만 찾는다.

        IEnumerable<XElement> All(string name) => root?.Descendants().Where(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? [];
        static string Value(XElement x, string name) => x.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";
        var items = All("item").Select(x => (Id: Value(x, "id"), Href: Value(x, "href"), Properties: Value(x, "properties"))).Where(x => x.Href.Length > 0).ToList();

        var marks = All("meta").Where(x => Value(x, "name").Equals("cover", StringComparison.OrdinalIgnoreCase)).Select(x => Value(x, "content")).Where(x => x.Length > 0).ToList();
        var marked = items.Where(x => x.Properties.Split(' ').Contains("cover-image")).Select(x => x.Href)
            .Concat(items.Where(x => marks.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).Select(x => x.Href))
            .Concat(marks) // id 대신 파일 이름을 적은 책
            .Concat(All("reference").Where(x => Value(x, "type").Contains("cover", StringComparison.OrdinalIgnoreCase) && !Value(x, "type").Contains("back", StringComparison.OrdinalIgnoreCase)).Select(x => Value(x, "href")));
        foreach (var href in marked.Distinct())
            if (files.Find(folder, href) is { } file)
                foreach (var data in Pictures(files, file)) yield return new(data);

        var pages = All("itemref").Select(x => Value(x, "idref")).Take(FrontPages)
            .Select(id => items.FirstOrDefault(x => x.Id == id)).Where(x => x.Href is not null)
            .Select(x => (IsCover: IsCoverName(x.Id) || IsCoverName(Path.GetFileNameWithoutExtension(x.Href)), File: files.Find(folder, x.Href))).ToList();
        // 첫 쪽이 표지면 거기 보이는 그림이 진짜 표지다. 이름이 cover2인 속표지를 먼저 고르지 않게 한다.
        if (pages is [(true, { } front), ..])
            foreach (var data in Pictures(files, front)) yield return new(data);

        var named = items.Where(x => IsCoverName(x.Id) || IsCoverName(Path.GetFileNameWithoutExtension(x.Href))).Select(x => files.Find(folder, x.Href)).OfType<ZipArchiveEntry>()
            .Concat(zip.Entries.Where(x => IsCoverName(Path.GetFileNameWithoutExtension(x.FullName))))
            .Distinct().OrderBy(x => CoverReader.IsImageName(x.FullName) ? 0 : 1);
        foreach (var file in named)
            foreach (var data in Pictures(files, file)) yield return new(data);

        foreach (var page in pages.Select(x => x.File).OfType<ZipArchiveEntry>())
            foreach (var data in Pictures(files, page)) yield return new(data, IsGuess: true);
    }

    /// <summary>그림이면 그 그림, 쪽이나 SVG면 그 안에 보이는 그림.</summary>
    private static IEnumerable<byte[]> Pictures(Files files, ZipArchiveEntry file)
    {
        if (file.Length is 0 or > CoverReader.MaxImage) yield break;
        var data = Files.Read(file);
        if (CoverReader.IsImage(data)) yield return data;
        if (Path.GetExtension(file.FullName).ToLowerInvariant() is not (".xhtml" or ".html" or ".htm" or ".xml" or ".svg")) yield break;
        foreach (var match in PictureTag().Matches(Encoding.UTF8.GetString(data)).Take(PicturesInPage))
        {
            var link = WebUtility.HtmlDecode(match.Groups["link"].Value).Trim();
            if (link.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var text = link[(link.IndexOf(',') + 1)..];
                var bytes = new byte[text.Length];
                if (link.Contains(";base64,", StringComparison.OrdinalIgnoreCase) && Convert.TryFromBase64String(text, bytes, out var length)) yield return bytes[..length];
            }
            else if (files.Find(Files.FolderOf(file.FullName), link) is { Length: > 0 and <= CoverReader.MaxImage } picture) yield return Files.Read(picture);
        }
    }

    private static bool IsCoverName(string name) => CoverName().IsMatch(name) && !BackName().IsMatch(name);

    [GeneratedRegex(@"<(?:\w+:)?(?:img|image)\b[^>]*?\s(?:src|(?:\w+:)?href)\s*=\s*(?:""(?<link>[^""]*)""|'(?<link>[^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex PictureTag();
    [GeneratedRegex(@"(?<![a-z])(?:front|book)?cover|앞?표지", RegexOptions.IgnoreCase)]
    private static partial Regex CoverName();
    [GeneratedRegex(@"back|뒤|뒷", RegexOptions.IgnoreCase)]
    private static partial Regex BackName();

    /// <summary>책에 적힌 경로로 파일을 찾는다. 대소문자, 한글 자모 분리, % 표기가 달라도 찾는다.</summary>
    private sealed class Files
    {
        private readonly Dictionary<string, ZipArchiveEntry> _all = new(StringComparer.OrdinalIgnoreCase);

        public Files(ZipArchive zip)
        {
            foreach (var entry in zip.Entries) _all.TryAdd(Clean(entry.FullName), entry);
        }

        public static string FolderOf(string path) => path.Replace('\\', '/') is var name ? name[..(name.LastIndexOf('/') + 1)] : "";

        public ZipArchiveEntry? Find(string folder, string link)
        {
            var path = link.Split('#', '?')[0];
            if (path.Length == 0) return null;
            return _all.GetValueOrDefault(Clean(Join(folder, Uri.UnescapeDataString(path)))) ?? _all.GetValueOrDefault(Clean(Join(folder, path)));
        }

        public static byte[] Read(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static string Join(string folder, string path) => path.StartsWith('/') ? path : folder + path;

        private static string Clean(string path)
        {
            var parts = new List<string>();
            foreach (var part in path.Replace('\\', '/').Split('/'))
            {
                if (part is "" or ".") continue;
                if (part != "..") parts.Add(part);
                else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            var name = string.Join('/', parts);
            try { return name.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return name; } // 깨진 글자가 든 이름
        }
    }

    /// <summary>책을 닫아도 파일은 닫지 않아 이어서 읽을 수 있게 한다.</summary>
    private sealed class KeepOpen(Stream stream) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => stream.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => stream.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
