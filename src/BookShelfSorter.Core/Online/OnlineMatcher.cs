using System.Globalization;
using System.Text.RegularExpressions;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Online;

/// <summary>조회할 책. 같은 제목과 저자의 여러 권은 한 번만 조회한다.</summary>
/// <param name="Title">권수, 꼬리표, 부제목을 뺀 제목. 알 수 없으면 빈 문자열.</param>
/// <param name="Author">확실한 저자. 없으면 null.</param>
/// <param name="AuthorKeys">확실한 저자의 비교 값.</param>
/// <param name="PossibleAuthorKeys">저자일 수도 있는 이름까지 더한 비교 값. 맞을 때만 근거로 쓴다.</param>
public sealed record OnlineTarget(string Title, string? Author, IReadOnlySet<string> AuthorKeys, IReadOnlySet<string> PossibleAuthorKeys);

/// <summary>찾은 책이 정말 같은 책인지 확인한다. 확실하지 않으면 쓰지 않는다.</summary>
public static partial class OnlineMatcher
{
    private static readonly string[] CollectionWords =
        ["전집", "문고", "총서", "선집", "신서", "문학선", "세계문학", "시인선", "소설선", "산문선", "클래식", "classic", "라이브러리", "library", "시리즈", "series", "컬렉션", "collection", "북스", "books", "강의"];

    /// <returns>같은 책으로 볼 수 있는 책들과 그 정도. 없으면 None.</returns>
    public static (Confidence Level, string? By, IReadOnlyList<OnlineBook> Books) Find(OnlineTarget target, string? isbn, IReadOnlyList<OnlineBook> found)
    {
        if (isbn is not null)
        {
            var same = found.Where(x => x.Isbns.Any(i => MetadataText.FindIsbn(i) == isbn)).ToList();
            // 파일에 적힌 ISBN이 다른 책의 것일 수 있어, 제목이나 저자 중 하나는 맞아야 한다.
            var sure = same.Where(x => target.Title.Length == 0 || TitleLevel(target.Title, x) > 0 || IsSameAuthor(target, x) == true || !IsSameScript(target.Title, x.Title)).ToList();
            return sure.Count > 0 ? (Confidence.High, "ISBN", sure) : (Confidence.None, null, []);
        }
        var candidates = found.Select(x => (Book: x, Title: TitleLevel(target.Title, x), Author: IsSameAuthor(target, x))).Where(x => x.Title > 0 && x.Author != false).ToList();
        var exact = candidates.Where(x => x is { Title: 2, Author: true }).Select(x => x.Book).ToList();
        if (exact.Count > 0) return (Confidence.High, "제목과 저자", exact);
        var similar = candidates.Where(x => x.Author == true).Select(x => x.Book).ToList();
        if (similar.Count > 0) return (Confidence.Medium, "비슷한 제목과 저자", similar);

        // 저자를 확인할 수 없으면 제목이 완전히 같고, 그런 책의 저자가 하나뿐일 때만 쓴다.
        var titled = candidates.Where(x => x.Title == 2).Select(x => x.Book).ToList();
        var writers = titled.Select(x => AuthorKeysOf(x).Order(StringComparer.Ordinal).FirstOrDefault()).Distinct().Count();
        return titled.Count > 0 && writers == 1 && TextKey.ForTitle(target.Title).Length >= 2 ? (Confidence.Medium, "제목", titled) : (Confidence.None, null, []);
    }

    /// <returns>2: 같은 제목, 1: 한쪽에만 부제목이 붙은 비슷한 제목, 0: 다른 제목.</returns>
    private static int TitleLevel(string title, OnlineBook book)
    {
        var key = TextKey.ForTitle(title);
        if (key.Length == 0) return 0;
        var keys = TitleKeys(book.Title);
        if (keys.Contains(key)) return 2;
        return keys.Any(x => Math.Min(x.Length, key.Length) is >= 4 and var length && length * 2 >= Math.Max(x.Length, key.Length) &&
            (x.StartsWith(key, StringComparison.Ordinal) || key.StartsWith(x, StringComparison.Ordinal))) ? 1 : 0;
    }

    private static HashSet<string> TitleKeys(string title)
    {
        var main = MainTitle(title);
        return [.. new[] { title, main, FileNameParser.Parse(main, []).Title }.Select(TextKey.ForTitle).Where(x => x.Length > 0)];
    }

    /// <summary>부제목을 뺀다. "미움받을 용기 :자유롭고 행복한 삶"</summary>
    public static string MainTitle(string title)
    {
        var main = Subtitle().Split(title.Trim(), 2)[0].Trim();
        return main.Any(char.IsLetterOrDigit) ? main : title.Trim();
    }

    /// <returns>한쪽의 저자를 모르거나, 한글과 로마자라서 비교할 수 없으면 null.</returns>
    private static bool? IsSameAuthor(OnlineTarget target, OnlineBook book)
    {
        var theirs = AuthorKeysOf(book);
        if (theirs.Count == 0) return null;
        if (target.PossibleAuthorKeys.Any(x => theirs.Any(y => IsSameName(x, y)))) return true;
        if (target.AuthorKeys.Count == 0) return null;
        return target.AuthorKeys.Any(x => theirs.Any(y => IsHangul(x) == IsHangul(y))) ? false : null;
    }

    // "오웰"과 "조지 오웰"
    private static bool IsSameName(string a, string b) => a == b ||
        IsHangul(a) && IsHangul(b) && Math.Min(a.Length, b.Length) >= 2 && Math.Max(a.Length, b.Length) >= 4 && (a.EndsWith(b, StringComparison.Ordinal) || b.EndsWith(a, StringComparison.Ordinal));

    private static bool IsHangul(string value) => value.Any(x => x is >= '가' and <= '힣');
    private static bool IsSameScript(string a, string b) => IsHangul(a) == IsHangul(b);

    private static HashSet<string> AuthorKeysOf(OnlineBook book) => [.. book.Authors.Select(TextKey.ForAuthor).Where(x => x.Length > 0)];

    /// <summary>"지은이: 조지 오웰 ;옮긴이: 정회성", "조지 오웰 지음 ; 정회성 옮김"에서 지은이만 고른다.</summary>
    public static IReadOnlyList<string> SplitAuthors(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var authors = new List<string>();
        foreach (var part in text.Split(';', '/', '|'))
        {
            var role = Role().Match(part);
            var name = role.Success ? part[role.Length..] : part;
            if (NotAuthor().IsMatch(role.Success ? role.Value : part)) continue;
            authors.AddRange(name.Split(',', '·').Select(x => WrittenBy().Replace(x, "").Trim()).Where(x => x.Any(char.IsLetter)));
        }
        return authors;
    }

    internal static decimal? VolumeOf(OnlineBook book) => ReadNumber(book.Volume) ?? FileNameParser.Parse(MainTitle(book.Title), []).Volume?.Start;

    public static SeriesHint? ReadSeries(OnlineTarget target, IReadOnlyList<OnlineBook> books)
    {
        var volumes = books.Select(VolumeOf).OfType<decimal>().Distinct().Order().ToList();
        var isTitle = books.Any(x => x.Volume is not { Length: > 0 } && TextKey.ForTitle(MainTitle(x.Title)) == TextKey.ForTitle(target.Title));
        var series = books.FirstOrDefault(x => IsAuthorSeries(x.Series) && ReadNumber(x.SeriesNumber) is > 0 and <= 60);
        return volumes.Count == 0 && !isTitle && series is null ? null
            : new SeriesHint(volumes, isTitle, series is null ? null : MainTitle(series.Series!), ReadNumber(series?.SeriesNumber), [.. books.SelectMany(AuthorKeysOf).Distinct()]);
    }

    /// <summary>"세계문학전집"처럼 서로 관계없는 책을 모은 총서는 시리즈로 보지 않는다.</summary>
    private static bool IsAuthorSeries(string? name) => name is not null && TextKey.ForTitle(name) is { Length: >= 2 } key && !CollectionWords.Any(key.Contains);

    private static decimal? ReadNumber(string? text) =>
        text is not null && Number().Match(text) is { Success: true } match && decimal.TryParse(match.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;

    [GeneratedRegex(@"\s*[:=;]\s*|\s+/\s+|\s+-\s+")]
    private static partial Regex Subtitle();

    // 지은이: / 글·그림:
    [GeneratedRegex(@"^\s*[가-힣·,\s]{1,12}:\s*")]
    private static partial Regex Role();

    [GeneratedRegex(@"옮긴|옮김|번역|역자|(?<=\s)역\s*$|감수|그린이|(?<!글[·,\s]*)그림|편집|해설|엮은|엮음")]
    private static partial Regex NotAuthor();

    [GeneratedRegex(@"\s*[\[(]?(?:지음|지은이|저자|원작|글|저|씀)[\])]?\s*$|\s*\[[^\]]*\]\s*$")]
    private static partial Regex WrittenBy();

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Number();
}
