namespace BookShelfSorter.Core.Ocr;

/// <summary>그림에서 읽은 한 줄. 높이는 같은 쪽의 다른 줄과 비교할 때만 쓴다.</summary>
public sealed record OcrLine(string Text, double Top, double Height);

/// <summary>PC 안에서 PDF의 앞쪽을 그림으로 그려 글자를 읽는다. 읽은 글자는 저장하거나 외부로 보내지 않는다(R7).</summary>
public interface IOcrEngine
{
    /// <summary>한국어를 읽을 수 있는지 여부.</summary>
    bool IsAvailable { get; }
    IAsyncEnumerable<IReadOnlyList<OcrLine>> ReadPagesAsync(string path, int maxPages, CancellationToken ct);
}
