using System.Buffers.Binary;
using System.Text;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

/// <summary>MOBI, AZW, AZW3, PDB가 함께 쓰는 Palm 데이터베이스의 머리말을 읽는다.</summary>
internal static class PalmReader
{
    private const int HeaderSize = 78;
    private const int MaxFirstRecord = 1024 * 1024;

    static PalmReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ReadResult Read(Stream stream)
    {
        var header = new byte[HeaderSize + 16];
        var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        // .azw 확장자로 저장된 다른 Kindle 형식
        if (SignatureReader.IsKfx(header.AsSpan(0, length))) return SignatureReader.ReadKfx(stream);
        if (length >= 3 && header.AsSpan(0, 3).SequenceEqual("TPZ"u8)) return new ReadResult(BookMetadata.Empty);
        if (length < HeaderSize + 8) throw new DamagedBookException("머리말이 잘린 파일");

        int records = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(76));
        if (records == 0) throw new DamagedBookException("내용이 없는 파일");
        long first = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(HeaderSize));
        if (first < HeaderSize || first >= stream.Length) throw new DamagedBookException("내용이 잘린 파일");
        EnsureLastRecordExists(stream, records);

        var type = Encoding.ASCII.GetString(header, 60, 8);
        if (type is not ("BOOKMOBI" or "TEXtREAd")) return new ReadResult(new BookMetadata { Title = DatabaseName(header) });

        long second = records > 1 ? BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(HeaderSize + 8)) : stream.Length;
        var size = Math.Clamp(second - first, 0, MaxFirstRecord);
        stream.Position = first;
        var record = new byte[size];
        stream.ReadExactly(record);
        if (record.Length < 16) throw new DamagedBookException("책 머리말이 잘린 파일");
        var protection = BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(12)) != 0 ? "DRM이 있는 책" : null;
        var metadata = record.Length >= 132 && record.AsSpan(16, 4).SequenceEqual("MOBI"u8)
            ? ReadMobi(record)
            : BookMetadata.Empty;
        return new ReadResult(metadata.Title is null ? metadata with { Title = DatabaseName(header) } : metadata, protection);
    }

    private static void EnsureLastRecordExists(Stream stream, int records)
    {
        Span<byte> entry = stackalloc byte[4];
        stream.Position = HeaderSize + 8L * (records - 1);
        stream.ReadExactly(entry);
        if (BinaryPrimitives.ReadUInt32BigEndian(entry) > stream.Length) throw new DamagedBookException("뒷부분이 잘린 파일");
    }

    private static BookMetadata ReadMobi(byte[] record)
    {
        int Int32(int offset) => BinaryPrimitives.ReadInt32BigEndian(record.AsSpan(offset));
        var headerLength = Int32(20);
        var encoding = Int32(28) == 65001 ? Encoding.UTF8 : Encoding.GetEncoding(Int32(28) is var page and > 0 and < 65536 ? page : 1252);
        string? Slice(int offset, int length) =>
            offset >= 0 && length > 0 && (long)offset + length <= record.Length ? encoding.GetString(record, offset, length) : null;

        var fullName = Slice(Int32(84), Int32(88));
        var extra = new Dictionary<int, List<string>>();
        var start = 16L + headerLength;
        const int hasExtra = 0x40;
        if ((Int32(128) & hasExtra) != 0 && headerLength > 0 && start + 12 <= record.Length && record.AsSpan((int)start, 4).SequenceEqual("EXTH"u8))
        {
            var count = Int32((int)start + 8);
            var position = (int)start + 12;
            for (var i = 0; i < count && position + 8 <= record.Length; i++)
            {
                var (id, size) = (Int32(position), Int32(position + 4));
                if (size < 8) break;
                if (Slice(position + 8, size - 8) is { } value)
                {
                    if (!extra.TryGetValue(id, out var list)) extra[id] = list = [];
                    list.Add(value);
                }
                position += size;
            }
        }
        List<string> Extra(int id) => extra.GetValueOrDefault(id) ?? [];
        return new BookMetadata
        {
            Title = MetadataText.CleanTitle(Extra(503).FirstOrDefault()) ?? MetadataText.CleanTitle(fullName),
            Authors = MetadataText.CleanAuthors(Extra(100)),
            Subjects = MetadataText.CleanList(Extra(105)),
            Isbn = Extra(104).Select(MetadataText.FindIsbn).FirstOrDefault(x => x is not null),
            Publisher = MetadataText.Clean(Extra(101).FirstOrDefault()),
            Language = MetadataText.Clean(Extra(524).FirstOrDefault()),
        };
    }

    /// <summary>파일 이름처럼 줄인 31바이트 값이라 한글이 깨진 경우는 버린다.</summary>
    private static string? DatabaseName(byte[] header)
    {
        var bytes = header.AsSpan(0, 32);
        var end = bytes.IndexOf((byte)0);
        var name = Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).Replace('_', ' ');
        return name.Contains('\uFFFD') ? null : MetadataText.CleanTitle(name);
    }
}
