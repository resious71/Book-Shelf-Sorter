using System.Text.RegularExpressions;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Ocr;

/// <summary>OCR로 찾은 정보. 읽은 글자 중 여기에 담긴 것만 PC에 저장하고, 제목과 ISBN만 온라인 조회에 쓴다.</summary>
/// <param name="Title">표지의 큰 글자. 없으면 빈 문자열.</param>
/// <param name="AuthorKeys">표지에서 저자일 수 있는 이름의 비교 값. 찾은 책이 맞는지 PC 안에서 비교할 때만 쓴다.</param>
public sealed record OcrFinding(string? Isbn, string Title, IReadOnlyList<string> AuthorKeys)
{
    public static readonly OcrFinding None = new(null, "", []);
    public bool IsEmpty => Isbn is null && Title.Length == 0;
}

public static partial class CoverText
{
    // 표지는 글자가 적다. 줄이 많거나 글자가 많으면 본문일 수 있으므로 제목을 고르지 않는다(R9).
    private const int MaxCoverLines = 14, MaxCoverLetters = 200, MaxTitleLength = 40;

    public static string? FindIsbn(IEnumerable<OcrLine> lines) => MetadataText.FindIsbn(Dash().Replace(string.Join('\n', lines.Select(x => x.Text)), "-"));

    /// <summary>표지에서 가장 큰 글자를 제목으로 본다. 본문처럼 보이면 고르지 않는다.</summary>
    public static (string Title, IReadOnlyList<string> AuthorKeys) ReadCover(IReadOnlyList<OcrLine> lines)
    {
        var useful = lines.Where(x => x.Text.Any(char.IsLetterOrDigit)).OrderBy(x => x.Top).ToList();
        if (useful.Count is 0 or > MaxCoverLines || useful.Sum(x => x.Text.Count(char.IsLetterOrDigit)) > MaxCoverLetters) return ("", []);
        var biggest = useful.Max(x => x.Height);
        var others = useful.Where(x => x.Height < biggest * 0.75).ToList();
        // 다른 줄보다 뚜렷이 커야 한다. 모두 비슷한 크기의 여러 줄은 문장일 수 있다.
        var title = useful.Except(others).ToList();
        if (title.Count > 2 || others.Count == 0 && useful.Count > 1) return ("", []);
        var text = string.Join(' ', title.Select(x => Join(x.Text)));
        if (text.Length > MaxTitleLength || text.Count(char.IsLetter) < 2 || text.Contains("ISBN", StringComparison.OrdinalIgnoreCase) || Sentence().IsMatch(text)) return ("", []);
        var authors = others.SelectMany(x => OnlineMatcher.SplitAuthors(Join(x.Text))).Select(TextKey.ForAuthor).Where(x => x.Length is >= 2 and <= 30).Distinct().ToList();
        return (text, authors);
    }

    /// <summary>한글이 한 자씩 떨어져 읽히면 붙인다. "코 스 모 스"</summary>
    private static string Join(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isSplit = words.Length > 2 && words.Count(x => x.Length == 1 && x[0] is >= '가' and <= '힣') * 2 > words.Length;
        return MisreadL().Replace(string.Join(isSplit ? "" : " ", words), "l");
    }

    // "CIean Code"처럼 소문자 l을 대문자 I로 읽은 것
    [GeneratedRegex(@"(?<=\b[A-Z])I(?=[a-z])")]
    private static partial Regex MisreadL();

    [GeneratedRegex(@"\s*[-\u2010-\u2015]\s*")]
    private static partial Regex Dash();

    [GeneratedRegex(@"(?:다|요|까|죠)[.?!]?\s*$|[.,]\s*$")]
    private static partial Regex Sentence();
}
