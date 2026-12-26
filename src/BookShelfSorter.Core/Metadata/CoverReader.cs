using System.Buffers.Binary;
using System.Xml;
using System.Xml.Linq;
using BookShelfSorter.Core.Models;
using SharpCompress.Archives;
using VersOne.Epub.Options;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace BookShelfSorter.Core.Metadata;

/// <summary>책의 표지 그림을 읽는다(R61). 파일은 읽기 전용으로만 연다.</summary>
public static class CoverReader
{
    private const int MaxImage = 30 * 1024 * 1024;
    private static readonly string[] ImageTypes = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"];

    /// <summary>표지가 없거나 읽을 수 없으면 null.</summary>
    public static Task<byte[]?> ReadAsync(ScannedBook book, CancellationToken ct) => Task.Run(async () =>
    {
        if (!book.CanBeOrganized) return null; // 손상되었거나 클라우드에만 있는 파일은 열지 않는다.
        try
        {
            using var stream = MetadataService.OpenShared(book.FullPath);
            return book.Extension switch
            {
                ".epub" => ReadEpub(stream),
                ".fb2" => ReadFb2(stream),
                ".mobi" or ".azw" or ".azw3" => ReadMobi(stream),
                ".cbz" or ".cbr" or ".cb7" => ReadComic(stream),
                ".pdf" => await ReadPdfAsync(stream, ct).ConfigureAwait(false),
                _ => null,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 라이브러리마다 다른 예외를 낸다. 표지는 참고용이라 없는 것으로 본다.
            return null;
        }
    }, ct);

    private static byte[]? ReadEpub(Stream stream)
    {
        using var book = VersOne.Epub.EpubReader.OpenBook(stream, new EpubReaderOptions(EpubReaderOptionsPreset.IGNORE_ALL_ERRORS));
        return book?.ReadCover();
    }

    private static byte[]? ReadFb2(Stream stream)
    {
        using var reader = XmlReader.Create(stream, SafeXml.Settings);
        string? id = null;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "coverpage")
                id = ((XElement)XNode.ReadFrom(reader)).Descendants().Attributes().FirstOrDefault(x => x.Name.LocalName == "href")?.Value.TrimStart('#');
            // ReadFrom이 다음 요소로 넘어가므로 이어서 확인한다.
            if (id is not null && reader.NodeType == XmlNodeType.Element && reader.LocalName == "binary" && reader.GetAttribute("id") == id)
                return Convert.FromBase64String(reader.ReadElementContentAsString());
        }
        return null;
    }

    private static byte[]? ReadMobi(Stream stream)
    {
        var header = new byte[78];
        stream.ReadExactly(header);
        int records = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(76));
        var table = new byte[records * 8];
        stream.ReadExactly(table);
        long Offset(int i) => i < records ? BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 8)) : stream.Length;
        byte[]? Record(long i)
        {
            if (i < 0 || i >= records) return null;
            var size = Offset((int)i + 1) - Offset((int)i);
            if (size is <= 0 or > MaxImage) return null;
            stream.Position = Offset((int)i);
            var data = new byte[size];
            stream.ReadExactly(data);
            return data;
        }

        if (Record(0) is not { Length: >= 132 } first || !first.AsSpan(16, 4).SequenceEqual("MOBI"u8)) return null;
        int Int32(int at) => BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(at));
        const int coverOffset = 201;
        var start = 16 + Int32(20);
        if (start + 12 > first.Length || !first.AsSpan(start, 4).SequenceEqual("EXTH"u8)) return null;
        var position = start + 12;
        for (var i = Int32(start + 8); i > 0 && position + 12 <= first.Length; i--)
        {
            var size = Int32(position + 4);
            if (size < 8) break;
            if (Int32(position) == coverOffset) return Record((long)Int32(108) + Int32(position + 8));
            position += size;
        }
        return null;
    }

    private static byte[]? ReadComic(Stream stream)
    {
        using var archive = ArchiveFactory.Open(stream);
        var first = archive.Entries.Where(x => !x.IsDirectory && x.Size is > 0 and <= MaxImage && ImageTypes.Contains(Path.GetExtension(x.Key ?? "").ToLowerInvariant()))
            .OrderBy(x => x.Key, StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.NumericOrdering))
            .FirstOrDefault();
        if (first is null) return null;
        using var image = first.OpenEntryStream();
        using var buffer = new MemoryStream();
        image.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>PDF에는 표지가 따로 없으므로 첫 쪽을 그린다.</summary>
    private static async Task<byte[]?> ReadPdfAsync(Stream stream, CancellationToken ct)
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
}
