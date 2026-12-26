using BookShelfSorter.Core.Models;
using UtfUnknown;

namespace BookShelfSorter.Core.Metadata;

/// <summary>TXT는 인코딩과 손상 여부만 확인한다. 본문은 분류에 쓰지 않는다(R10).</summary>
internal static class PlainTextReader
{
    private const int SampleSize = 64 * 1024;

    public static ReadResult Read(Stream stream)
    {
        var sample = new byte[Math.Min(SampleSize, stream.Length)];
        var length = stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false);
        var bytes = sample.AsSpan(0, length);
        var detected = CharsetDetector.DetectFromBytes(sample, 0, length).Detected?.EncodingName;
        var utf16 = detected?.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase) == true || LooksLikeUtf16(bytes);
        if (!utf16 && bytes.Contains((byte)0)) throw new DamagedBookException("텍스트가 아닌 내용이 들어 있음");
        return new ReadResult(new BookMetadata { TextEncoding = utf16 ? "utf-16" : detected });
    }

    /// <summary>표시(BOM)가 없는 UTF-16은 줄바꿈이나 띄어쓰기에 0이 한쪽 자리에만 나온다.</summary>
    private static bool LooksLikeUtf16(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] + bytes[1] == 0xFE + 0xFF && bytes[0] is 0xFE or 0xFF) return true;
        int even = 0, odd = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            if (i % 2 == 0) even++; else odd++;
        }
        return Math.Max(even, odd) > bytes.Length / 50 && Math.Min(even, odd) == 0;
    }
}
