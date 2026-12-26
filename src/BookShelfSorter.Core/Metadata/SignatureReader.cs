using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

/// <summary>내용을 해석하지 않는 형식은 파일 앞부분의 표시만 확인한다.</summary>
internal static class SignatureReader
{
    private static ReadOnlySpan<byte> KfxContainer => "CONT"u8;
    private static ReadOnlySpan<byte> KfxDrm => [0xEA, (byte)'D', (byte)'R', (byte)'M', (byte)'I', (byte)'O', (byte)'N', 0xEE];
    private static ReadOnlySpan<byte> Zip => "PK\x03\x04"u8;

    public static bool IsKfx(ReadOnlySpan<byte> head) => head.StartsWith(KfxContainer) || head.StartsWith(KfxDrm);

    public static ReadResult ReadKfx(Stream stream)
    {
        var head = Head(stream);
        if (head.AsSpan().StartsWith(KfxDrm)) return new ReadResult(BookMetadata.Empty, "DRM이 있는 책");
        return head.AsSpan().StartsWith(KfxContainer) || head.AsSpan().StartsWith(Zip)
            ? new ReadResult(BookMetadata.Empty)
            : throw new DamagedBookException("KFX 형식이 아닌 파일");
    }

    public static ReadResult ReadLit(Stream stream) => Head(stream).AsSpan().StartsWith("ITOLITLS"u8)
        ? new ReadResult(BookMetadata.Empty)
        : throw new DamagedBookException("LIT 형식이 아닌 파일");

    public static ReadResult ReadDjvu(Stream stream) => Head(stream).AsSpan().StartsWith("AT&TFORM"u8)
        ? new ReadResult(BookMetadata.Empty)
        : throw new DamagedBookException("DJVU 형식이 아닌 파일");

    private static byte[] Head(Stream stream)
    {
        stream.Position = 0;
        var head = new byte[16];
        var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return head[..length];
    }
}
