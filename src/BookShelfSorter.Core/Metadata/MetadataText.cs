using System.Text.RegularExpressions;

namespace BookShelfSorter.Core.Metadata;

/// <summary>파일에서 읽은 글자를 다듬는다.</summary>
public static partial class MetadataText
{
    private const int MaxLength = 500;

    /// <summary>줄바꿈과 제어 문자를 정리한다. 의미 있는 글자가 없으면 null.</summary>
    public static string? Clean(string? value)
    {
        if (value is null) return null;
        var text = Whitespace().Replace(value, " ").Trim();
        if (text.Length > MaxLength) text = text[..MaxLength];
        return text.Any(char.IsLetterOrDigit) ? text : null;
    }

    /// <summary>파일을 만든 프로그램이 넣은 의미 없는 값은 버린다.</summary>
    public static string? CleanTitle(string? value) =>
        Clean(value) is { } text && !MeaninglessTitle().IsMatch(text) ? text : null;

    public static IReadOnlyList<string> CleanAuthors(IEnumerable<string?> values) =>
        CleanList(values).Where(x => !UnknownAuthor().IsMatch(x)).ToList();

    public static IReadOnlyList<string> CleanList(IEnumerable<string?> values) =>
        values.Select(Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<string> Split(string? value, params char[] separators) =>
        value is null ? [] : CleanList(value.Split(separators));

    /// <summary>글자 안에서 검사 숫자가 맞는 첫 ISBN을 찾아 13자리로 돌려준다.</summary>
    public static string? FindIsbn(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (Match match in IsbnCandidate().Matches(text))
        {
            var digits = new string(match.Value.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
            if (digits.Length == 13 && IsValid13(digits)) return digits;
            if (digits.Length == 10 && IsValid10(digits)) return To13(digits);
        }
        return null;
    }

    private static bool IsValid13(string d) =>
        d.All(char.IsAsciiDigit) && d.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10 == 0;

    private static bool IsValid10(string d)
    {
        if (!d[..9].All(char.IsAsciiDigit) || d.Distinct().Count() == 1) return false;
        var sum = d.Select((c, i) => (c == 'X' ? 10 : c - '0') * (10 - i)).Sum();
        return sum % 11 == 0;
    }

    private static string To13(string isbn10)
    {
        var body = "978" + isbn10[..9];
        var sum = body.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
        return body + (10 - sum % 10) % 10;
    }

    [GeneratedRegex(@"[\s\p{Cc}\p{Cf}]+")]
    private static partial Regex Whitespace();

    // 13자리는 그대로, 10자리는 전화번호 등과 헷갈리지 않도록 ISBN 표시가 있거나 값 전체일 때만 받는다.
    [GeneratedRegex(@"(?<!\d)97[89](?:[-\u2010-\u2013 ]?\d){10}(?!\d)|(?<=ISBN(?:-?10)?[\s:：]*)\d(?:[- ]?\d){8}[- ]?[\dXx](?![\d])|^\s*\d(?:-?\d){8}-?[\dXx]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex IsbnCandidate();

    [GeneratedRegex(@"^(untitled.*|제목\s*없음.*|unknown|microsoft word - .*|.*\.(docx?|hwpx?|indd|qxd|pdf|txt|xlsx?|pptx?)|(cover|표지|title|document|문서)\s*\d*)$", RegexOptions.IgnoreCase)]
    private static partial Regex MeaninglessTitle();

    [GeneratedRegex(@"^(unknown( author)?|미상|알\s*수\s*없음|user|admin|administrator|owner|사용자|calibre.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex UnknownAuthor();
}
