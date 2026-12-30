using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BookShelfSorter.Core.Models;
using SharpCompress.Archives;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace BookShelfSorter.Core.Metadata;

/// <param name="IsGuess">표지라고 적혀 있지 않아 앞쪽의 그림으로 짐작한 것. 로고나 장식일 수 있다.</param>
public sealed record CoverCandidate(byte[] Data, bool IsGuess = false);

/// <summary>책의 표지 그림을 읽는다(R61). 파일은 읽기 전용으로만 연다.
/// 표지를 잘못 적은 책이 많아, 있을 만한 곳을 차례로 보고 쓸 수 있는 첫 그림을 고른다.</summary>
public static class CoverReader
{
    internal const int MaxImage = 30 * 1024 * 1024;
    private const int MaxTries = 5;
    private static readonly string[] ImageTypes = [".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".avif"];

    static CoverReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // 옛 문자 코드로 적은 FB2

    /// <summary>표지가 없거나 읽을 수 없으면 null.</summary>
    /// <param name="accept">그림을 실제로 쓸 수 있는지 확인한다. 거절하면 다음 그림을 찾는다.</param>
    public static Task<byte[]?> ReadAsync(ScannedBook book, CancellationToken ct, Func<CoverCandidate, bool>? accept = null) => Task.Run(async () =>
    {
        // 클라우드에만 있거나 사용 중인 파일은 열지 않는다. 책 정보가 손상된 책도 표지는 남아 있을 수 있다.
        if (book.Status is BookStatus.CloudOnly or BookStatus.Inaccessible) return null;
        bool Accept(CoverCandidate x)
        {
            ct.ThrowIfCancellationRequested();
            return IsImage(x.Data) && (accept?.Invoke(x) ?? true);
        }

        var isSideChecked = false;
        CoverCandidate? Beside()
        {
            if (isSideChecked) return null;
            isSideChecked = true;
            return Safely(() => CoverFile.Find(book.FullPath)).FirstOrDefault(Accept);
        }

        try
        {
            using var stream = MetadataService.OpenShared(book.FullPath);
            var kind = KindOf(stream, book.Extension);
            if (kind == ".pdf" && await ReadPdfAsync(stream, ct).ConfigureAwait(false) is { } page && Accept(new(page))) return page;
            foreach (var candidate in Safely(() => Candidates(stream, kind)))
            {
                // 짐작한 그림보다 책 옆의 표지 파일이 확실하다.
                if (candidate.IsGuess && Beside() is { } side) return side.Data;
                if (Accept(candidate)) return candidate.Data;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 라이브러리마다 다른 예외를 낸다. 표지는 참고용이라 없는 것으로 본다.
        }
        return Beside()?.Data;
    }, ct);

    private static IEnumerable<CoverCandidate> Candidates(Stream stream, string kind) => kind switch
    {
        ".epub" => EpubCover.Find(stream),
        ".fb2" => ReadFb2(stream),
        ".mobi" => ReadMobi(stream),
        ".cbz" => ReadComic(stream),
        ".pdf" => ReadPdfPictures(stream),
        _ => [],
    };

    /// <summary>확장자와 내용이 다른 파일이 있어 내용을 먼저 본다.</summary>
    private static string KindOf(Stream stream, string extension)
    {
        var head = new byte[68];
        var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        var span = head.AsSpan(0, length);
        extension = extension.ToLowerInvariant();
        var isComic = extension is ".cbz" or ".cbr" or ".cb7";
        if (span.StartsWith("PK"u8)) return isComic ? ".cbz" : ".epub";
        if (span.StartsWith("Rar!"u8) || span.StartsWith("7z"u8)) return ".cbz";
        if (span.StartsWith("%PDF"u8)) return ".pdf";
        if (length == head.Length && span[60..].SequenceEqual("BOOKMOBI"u8)) return ".mobi";
        return isComic ? ".cbz" : extension is ".azw" or ".azw3" ? ".mobi" : extension;
    }

    /// <summary>중간에 읽지 못하면 그때까지 찾은 것만 쓴다.</summary>
    internal static IEnumerable<CoverCandidate> Safely(Func<IEnumerable<CoverCandidate>> find)
    {
        IEnumerator<CoverCandidate>? items = null;
        try
        {
            while (true)
            {
                try
                {
                    items ??= find().GetEnumerator();
                    if (!items.MoveNext()) yield break;
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    yield break;
                }
                yield return items.Current;
            }
        }
        finally { items?.Dispose(); }
    }

    internal static bool IsImageName(string name) => ImageTypes.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>암호로 잠겼거나 그림이 아닌 내용을 거른다.</summary>
    internal static bool IsImage(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])
        || data.StartsWith("GIF8"u8) || data.StartsWith("BM"u8) || data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8)
        || data.Length > 12 && (data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8) || data[4..].StartsWith("ftypavi"u8));

    private static List<CoverCandidate> ReadFb2(Stream stream)
    {
        string? id = null;
        CoverCandidate? first = null;
        try
        {
            using var reader = XmlReader.Create(stream, SafeXml.Settings);
            var isRead = false;
            while (isRead || reader.Read())
            {
                isRead = false;
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (reader.LocalName == "coverpage")
                {
                    id = ((XElement)XNode.ReadFrom(reader)).Descendants().Attributes().FirstOrDefault(x => x.Name.LocalName == "href")?.Value.TrimStart('#');
                    isRead = true; // ReadFrom이 다음 요소로 넘어가므로 이어서 확인한다.
                }
                else if (reader.LocalName == "binary")
                {
                    var isCover = id is not null && reader.GetAttribute("id") == id;
                    if (!isCover && first is not null) continue;
                    var text = reader.ReadElementContentAsString();
                    isRead = true;
                    var data = new byte[text.Length];
                    if (!Convert.TryFromBase64String(text, data, out var length) || !IsImage(data.AsSpan(0, length))) continue;
                    if (isCover) return [new(data[..length])];
                    first = new(data[..length], IsGuess: true);
                }
            }
        }
        catch (XmlException) { } // 뒷부분이 잘린 책
        return first is null ? [] : [first];
    }

    private static IEnumerable<CoverCandidate> ReadMobi(Stream stream)
    {
        var header = new byte[78];
        stream.ReadExactly(header);
        int records = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(76));
        var table = new byte[records * 8];
        stream.ReadExactly(table);
        long Offset(int i) => i < records ? BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 8)) : stream.Length;
        byte[]? Record(long i, bool onlyImage = true)
        {
            if (i < 0 || i >= records) return null;
            var size = Offset((int)i + 1) - Offset((int)i);
            if (size is <= 0 or > MaxImage) return null;
            stream.Position = Offset((int)i);
            var head = new byte[Math.Min(size, 16)];
            if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || onlyImage && !IsImage(head)) return null;
            var data = new byte[size];
            head.CopyTo(data, 0);
            return stream.ReadAtLeast(data.AsSpan(head.Length), data.Length - head.Length, throwOnEndOfStream: false) == data.Length - head.Length ? data : null;
        }

        if (Record(0, onlyImage: false) is not { Length: >= 112 } first || !first.AsSpan(16, 4).SequenceEqual("MOBI"u8)) yield break;
        int Int32(int at) => BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(at));
        var pictures = Int32(108) is > 0 and var at && at < records ? at : 1;
        const int coverOffset = 201, thumbnailOffset = 202;
        var marks = new Dictionary<int, int>();
        var start = 16L + Int32(20);
        if (start >= 16 && start + 12 <= first.Length && first.AsSpan((int)start, 4).SequenceEqual("EXTH"u8))
        {
            var position = start + 12;
            for (var i = Int32((int)start + 8); i > 0 && position + 12 <= first.Length; i--)
            {
                var size = Int32((int)position + 4);
                if (size < 8) break;
                if (size >= 12) marks.TryAdd(Int32((int)position), Int32((int)position + 8));
                position += size;
            }
        }
        foreach (var id in (int[])[coverOffset, thumbnailOffset])
            if (marks.TryGetValue(id, out var offset) && offset >= 0 && Record((long)pictures + offset) is { } marked) yield return new(marked);
        // 표지를 적지 않은 책은 대개 첫 그림이 표지다.
        for (int i = pictures, found = 0; i < records && found < MaxTries; i++)
        {
            if (Record(i) is not { } data) continue;
            found++;
            yield return new(data, IsGuess: true);
        }
    }

    private static IEnumerable<CoverCandidate> ReadComic(Stream stream)
    {
        using var archive = ArchiveFactory.Open(stream);
        var pages = archive.Entries.Where(x => !x.IsDirectory && x.Size is > 0 and <= MaxImage && x.Key is { } key && IsImageName(key) && !IsLeftover(key))
            .OrderBy(x => x.Key, StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering)).Take(MaxTries);
        foreach (var page in pages)
        {
            using var image = page.OpenEntryStream();
            using var buffer = new MemoryStream();
            image.CopyTo(buffer);
            yield return new(buffer.ToArray());
        }
    }

    /// <summary>Mac에서 압축하면 함께 들어가는, 이름만 그림인 파일.</summary>
    internal static bool IsLeftover(string key) => key.Replace('\\', '/') is var name
        && (name.Contains("__MACOSX/", StringComparison.OrdinalIgnoreCase) || name[(name.LastIndexOf('/') + 1)..].StartsWith("._", StringComparison.Ordinal));

    /// <summary>PDF에는 표지가 따로 없으므로 첫 쪽을 그린다.</summary>
    private static async Task<byte[]?> ReadPdfAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            var document = await PdfDocument.LoadFromStreamAsync(stream.AsRandomAccessStream()).AsTask(ct).ConfigureAwait(false);
            using var page = document.GetPage(0);
            using var output = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(output, new PdfPageRenderOptions { DestinationWidth = 400 }).AsTask(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            output.Seek(0);
            await output.AsStreamForRead().CopyToAsync(buffer, ct).ConfigureAwait(false);
            return buffer.ToArray();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Windows가 열지 못하는 PDF는 첫 쪽에 든 가장 큰 그림을 쓴다. 스캔한 책은 이것이 표지다.</summary>
    private static IEnumerable<CoverCandidate> ReadPdfPictures(Stream stream)
    {
        stream.Position = 0;
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        foreach (var image in document.GetPage(1).GetImages().OrderByDescending(x => (long)x.WidthInSamples * x.HeightInSamples).Take(MaxTries))
        {
            if (IsImage(image.RawBytes)) yield return new(image.RawBytes.ToArray(), IsGuess: true);
            else if (image.TryGetPng(out var png)) yield return new(png, IsGuess: true);
        }
    }
}
