using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Series;

/// <summary>고른 책을 시리즈로 묶을 때 먼저 보여줄 이름(R87).</summary>
public static class SeriesName
{
    /// <param name="existing">고른 책이 이미 들어 있는 시리즈의 이름. 있으면 가장 많은 이름을 쓴다.</param>
    public static string Suggest(IEnumerable<string?> existing, IReadOnlyList<BookItem> books)
    {
        if (existing.Where(x => !string.IsNullOrWhiteSpace(x)).CountBy(x => x!).OrderByDescending(x => x.Value).Select(x => x.Key).FirstOrDefault() is { } name) return name;
        var titles = books.Select(x => x.SeriesTitle.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (titles.Count == 0) return "";
        var common = titles.Aggregate(CommonStart);
        // "해리 포터와 마"처럼 낱말 중간에서 갈라지면 앞 낱말까지만 쓴다.
        if (titles.Any(x => x.Length > common.Length && x[common.Length] != ' ') && !common.EndsWith(' '))
            common = common[..(common.LastIndexOf(' ') + 1)];
        common = common.Trim(' ', '-', ':', ',', '.');
        return common.Count(char.IsLetterOrDigit) >= 2 ? common : titles[0];
    }

    private static string CommonStart(string a, string b) => a[..a.Zip(b).TakeWhile(x => x.First == x.Second).Count()];
}
