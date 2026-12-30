using System.Text.RegularExpressions;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Online;

/// <summary>예스24가 준 분야, 저자, 링크를 읽는다(R97).</summary>
public static partial class Yes24Reader
{
    /// <param name="IsRough">소설의 종류를 몰라 나라로만 나눴다.</param>
    /// <param name="Conflict">여러 장르가 섞인 분야이거나, 같은 책의 분야가 서로 다르면 그 내용.</param>
    public sealed record Yes24Genre(string Genre, string? SubGenre, bool IsRough, string? Conflict, string? Link = null);

    // 다른 서비스에는 없는 예스24의 분야 이름. 나머지는 GenreMapper의 표를 쓴다.
    private static readonly Dictionary<string, string> Names = new()
    {
        ["건강취미"] = "취미", ["국어외국어사전"] = "외국어", ["중고등참고서"] = "외국어", ["중등참고서"] = "외국어", ["고등참고서"] = "외국어",
    };

    /// <summary>"국내도서-소설/시/희곡"처럼 적힌 분야를 우리 장르로 바꾼다. 가장 자세한 단계부터 본다.</summary>
    /// <param name="isKorean">한국 작가의 책인지 여부. 소설을 나라로 나눌 때 쓴다.</param>
    public static Yes24Genre? MapCategory(string? category, bool isKorean, GenreCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        foreach (var level in category.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Reverse())
        {
            var name = Names.GetValueOrDefault(TextKey.ForTitle(level), level);
            var whole = GenreMapper.Map([name], catalog, out _);
            GenreMatch[] matches = whole is not null ? [whole] : [.. level.Split('/').Select(x => GenreMapper.Map([x], catalog, out _)).OfType<GenreMatch>()];
            if (matches.Length == 0) continue;
            var first = matches[0];
            var others = matches.Where(x => x.Genre != first.Genre).Select(x => x.SubGenre is null ? x.Genre : $"{x.Genre}\\{x.SubGenre}").Distinct().ToList();
            // "판타지/무협"처럼 한 장르 안에서 갈리면 장르까지만 안다.
            var sub = matches.Where(x => x.Genre == first.Genre).Select(x => x.SubGenre).Distinct().Count() == 1 ? first.SubGenre : null;
            var isRough = first.Genre == "소설" && sub is null;
            if (isRough) sub = isKorean ? "한국소설" : "외국소설";
            return new Yes24Genre(first.Genre, sub, isRough, others.Count == 0 ? null : string.Join(", ", others.Prepend(first.Genre)));
        }
        return null;
    }

    /// <summary>찾은 책들의 분야를 하나로 정한다. 섞이지 않은 분야를 먼저 쓴다.</summary>
    public static Yes24Genre? PickGenre(IReadOnlyList<OnlineBook> books, GenreCatalog catalog)
    {
        var found = books.Select(x => MapCategory(x.Categories.FirstOrDefault(), x.Language == "ko", catalog) is { } genre ? genre with { Link = x.Link } : null).OfType<Yes24Genre>().ToList();
        if (found.Count == 0) return null;
        var clear = found.Where(x => x.Conflict is null).ToList();
        if (clear.Count == 0) return found[0];
        var genres = clear.Select(x => x.Genre).Distinct().ToList();
        var best = clear.Where(x => x.Genre == genres[0]).OrderBy(x => x.IsRough).ThenBy(x => x.SubGenre is null).First();
        return genres.Count == 1 ? best : best with { Conflict = string.Join(", ", genres) };
    }

    /// <summary>"유발 하라리 저/조현욱 역"에서 지은이만 고른다.</summary>
    public static (IReadOnlyList<string> Authors, bool IsTranslated) ReadAuthors(string? text)
    {
        var authors = new List<string>();
        var isTranslated = false;
        foreach (var part in (text ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Translator().IsMatch(part)) isTranslated = true;
            else if (!Helper().IsMatch(part)) authors.AddRange(Writer().Replace(part, "").Split(',', StringSplitOptions.TrimEntries).Where(x => x.Any(char.IsLetter)));
        }
        return (authors, isTranslated);
    }

    /// <returns>예스24의 https 주소. 다른 곳의 주소이면 null.</returns>
    public static string? ReadLink(string? link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return null;
        if (uri.Host != "yes24.com" && !uri.Host.EndsWith(".yes24.com", StringComparison.Ordinal)) return null;
        return $"https://{uri.Host}{uri.PathAndQuery}";
    }

    [GeneratedRegex(@"\s(?:공역|편역|번역|역|옮김)$")]
    private static partial Regex Translator();

    [GeneratedRegex(@"(?<!글\s*[,·]?\s*)그림$|\s(?:감수|사진|해제|해설|기획|편집부|엮음|편|낭독)$")]
    private static partial Regex Helper();

    [GeneratedRegex(@"\s+(?:글\s*[,·]?\s*그림|등저|공저|원저|편저|원작|등글|지음|저|글)$")]
    private static partial Regex Writer();
}
