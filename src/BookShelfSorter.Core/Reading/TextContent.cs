using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using UtfUnknown;

namespace BookShelfSorter.Core.Reading;

/// <summary>TXT를 장으로 나눈다. 장 제목으로 보이는 짧은 줄은 목차에 넣는다.</summary>
public sealed partial class TextContent : PreparedContent
{
    private const int MaxPage = 60_000, MinPage = 400, MaxHeading = 50;
    private const long MaxSize = 100L * 1024 * 1024;

    private protected override string Style => "p{margin:0 0 .5em;text-indent:1em}p.gap{height:.7em;margin:0}h2{margin:1.2em 0 1em;font-size:1.3em}";

    internal TextContent(Stream stream)
    {
        if (stream.Length > MaxSize) throw new UnreadableBookException("너무 큰 TXT 파일입니다.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        stream.Dispose(); // 모두 읽었으므로 파일을 붙잡지 않는다.
        var lines = Decode(data).ReplaceLineEndings("\n").Split('\n');
        var isHeading = lines.Select(x => x.Length <= MaxHeading * 2 && x.Trim() is { Length: > 0 and <= MaxHeading } line && Heading().IsMatch(line)).ToArray();
        if (isHeading.Count(x => x) < 2) Array.Clear(isHeading);
        var page = new StringBuilder();
        var letters = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (letters >= (isHeading[i] ? MinPage : MaxPage)) Flush();
            letters += line.Length;
            if (isHeading[i])
            {
                Headings.Add(new ReadHeading(line, 0, PathOf(Pages.Count), $"h{i}"));
                page.Append($"<h2 id=\"h{i}\">{WebUtility.HtmlEncode(line)}</h2>\n");
            }
            else page.Append(line.Length == 0 ? "<p class=\"gap\"></p>\n" : $"<p>{WebUtility.HtmlEncode(line)}</p>\n");
        }
        if (letters > 0) Flush();
        Kind = ReadKind.Flow;
        Chapters = [.. Pages.Select((x, i) => new ReadChapter(PathOf(i), Math.Max(1, x.Length)))];

        void Flush()
        {
            Pages.Add(page.ToString());
            page.Clear();
            letters = 0;
        }
    }

    internal static string Decode(byte[] data)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        // 표시가 없는 UTF-16은 띄어쓰기와 줄바꿈의 0이 한쪽 자리에만 나온다.
        int even = 0, odd = 0;
        for (var i = 0; i < Math.Min(data.Length, 64 * 1024); i++)
            if (data[i] == 0) _ = i % 2 == 0 ? even++ : odd++;
        if (even + odd > 0) return (even > odd ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(data);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); }
        catch (DecoderFallbackException) { }
        var found = CharsetDetector.DetectFromBytes(data, 0, Math.Min(data.Length, 1024 * 1024)).Detected;
        return (found is { Confidence: > 0.5f, Encoding: { } encoding } ? encoding : Encoding.GetEncoding(949)).GetString(data);
    }

    [GeneratedRegex(@"^(?:제\s*\d+\s*[장화부권편회막]|\d+\s*[장화부권편회막](?:$|[\s.:\-])|프롤로그|에필로그|외전(?:$|\s)|(?:chapter|part)\s+[\divxlc]+\b|prologue\b|epilogue\b|第.{1,6}[章話回])", RegexOptions.IgnoreCase)]
    private static partial Regex Heading();
}
