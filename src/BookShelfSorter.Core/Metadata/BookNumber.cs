using System.Text.RegularExpressions;

namespace BookShelfSorter.Core.Metadata;

/// <summary>책에 적힌 ISBN과 그 옆의 부가기호(R79).</summary>
/// <param name="AddCode">독자, 형태, 내용을 나타내는 다섯 자리. 한국 책에만 있고, 없으면 null.</param>
public sealed partial record BookNumber(string Isbn, string? AddCode)
{
    /// <summary>판권면의 글에서 이 책의 번호를 찾는다. 세트 번호보다 낱권의 번호를 먼저 쓴다.</summary>
    public static BookNumber? Find(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        BookNumber? set = null;
        foreach (Match match in Candidate().Matches(text))
        {
            if (MetadataText.FindIsbn(match.Groups["isbn"].Value) is not { } isbn) continue;
            var isKorean = isbn.StartsWith("97889", StringComparison.Ordinal) || isbn.StartsWith("97911", StringComparison.Ordinal);
            var found = new BookNumber(isbn, isKorean && match.Groups["code"] is { Success: true } code ? code.Value : null);
            if (!match.Groups["set"].Success) return found;
            set ??= found;
        }
        return set;
    }

    /// <summary>파일명에 적힌 ISBN. 날짜 같은 다른 숫자와 헷갈리지 않도록 13자리만 본다.</summary>
    public static string? InFileName(string name) => FileNameIsbn().Matches(name).Select(x => MetadataText.FindIsbn(x.Value)).FirstOrDefault(x => x is not null);

    /// <summary>파일명에서 ISBN을 뺀 나머지. 남는 글자가 없으면 그대로 돌려준다.</summary>
    public static string RemoveFrom(string name)
    {
        if (InFileName(name) is null) return name;
        var rest = FileNameIsbn().Replace(name, x => MetadataText.FindIsbn(x.Value) is null ? x.Value : " ");
        rest = EmptyBrackets().Replace(rest, " ").Trim(' ', '-', '_', '.', ',');
        return rest.Any(char.IsLetter) ? rest : name;
    }

    // PDF에서는 ISBN과 부가기호가 붙어 나오기도 한다. 뒤에 '원'이 있으면 부가기호가 아니라 가격이다.
    [GeneratedRegex("""
        (?<!\d)(?<isbn>97[89](?:[-\u2010-\u2013\s]?\d){10}|(?<=ISBN(?:-?10)?[\s:：]*)\d(?:[-\s]?\d){8}[-\s]?[\dXx])
        (?:[\s(\[<|/·,-]{0,6}(?:부가\s*기호)?[\s:：]{0,3}(?<code>\d{5})(?!\d|\s*원|,\d))?
        (?!\d{6})
        (?<set>[\s()\[\]]{0,4}(?:세트|(?:전|총)\s*\d+\s*권|set\b))?
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Candidate();

    [GeneratedRegex(@"(?:ISBN(?:-?13)?[\s:_-]*)?(?<!\d)97[89](?:[-\u2010-\u2013 ]?\d){10}(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex FileNameIsbn();

    [GeneratedRegex(@"[(\[{]\s*[)\]}]")]
    private static partial Regex EmptyBrackets();
}
