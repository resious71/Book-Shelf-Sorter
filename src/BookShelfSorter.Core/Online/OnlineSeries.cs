using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Online;

/// <param name="Review">사용자가 확인해야 하는 이유. 확실하면 null.</param>
public sealed record OnlineSeriesDecision(SeriesEdit Edit, string? Review);

/// <summary>파일명만으로 불확실했던 시리즈를 온라인 정보로 정한다(R18, R22).</summary>
public static class OnlineSeries
{
    public static IReadOnlyDictionary<BookItem, OnlineSeriesDecision> Decide(IReadOnlyList<BookItem> books, IReadOnlyDictionary<BookItem, SeriesHint> hints,
        IReadOnlyDictionary<BookItem, string> doubts, IReadOnlyDictionary<BookItem, SeriesEdit> edits)
    {
        var result = new Dictionary<BookItem, OnlineSeriesDecision>();
        if (hints.Count == 0) return result;

        // "1984"처럼 숫자까지 제목인 책
        foreach (var book in doubts.Keys)
            if (book.Doubt == NumberDoubt.WholeTitle && !edits.ContainsKey(book) && hints.TryGetValue(book, out var hint) && hint.IsTitle)
                result[book] = new OnlineSeriesDecision(new SeriesEdit(null, false, 0), null);

        // "미움받을 용기"와 "미움받을 용기 2": 제목 뒤의 숫자가 모두 실제로 있는 권수이면 묶는다.
        foreach (var group in books.Where(x => x.SeriesKey.Length > 0).GroupBy(x => x.SeriesKey))
        {
            var members = group.ToList();
            if (members.Count < 2 || !members.Any(doubts.ContainsKey) || members.Any(x => edits.ContainsKey(x) || result.ContainsKey(x) || x.Volume is null && x.Doubt != NumberDoubt.None)) continue;
            var numbers = members.Select(x => x.Volume).OfType<VolumeInfo>().ToList();
            var known = members.Select(hints.GetValueOrDefault).OfType<SeriesHint>().SelectMany(x => x.Volumes).ToHashSet();
            if (numbers.Count == 0 || !numbers.All(x => x is { Kind: VolumeKind.Number, Start: { } start } && known.Contains(start)) || !HaveCommonAuthor(members.Select(x => x.AuthorKeys))) continue;
            var name = members.GroupBy(x => x.SeriesTitle).MaxBy(x => x.Count())!.Key;
            foreach (var book in members) result[book] = new OnlineSeriesDecision(new SeriesEdit(name, false, 0), null);
        }

        // 제목은 다르지만 저자와 총서명이 같고 번호가 다른 책
        var named = books.Where(x => !edits.ContainsKey(x) && !result.ContainsKey(x) && x is { HasEmbeddedSeries: false, Volume: null, Shelf: null } && hints.GetValueOrDefault(x) is { Name: not null, Number: not null });
        foreach (var group in named.GroupBy(x => TextKey.ForTitle(hints[x].Name)))
        {
            var members = group.ToList();
            if (members.Select(x => x.SeriesKey).Distinct().Count() < 2 || members.Select(x => hints[x].Number).Distinct().Count() < 2) continue;
            var writers = members.Select(x => hints[x].AuthorKeys.ToHashSet()).ToList();
            if (writers.Any(x => x.Count == 0) || !HaveCommonAuthor(writers)) continue;
            var name = hints[members[0]].Name!;
            foreach (var book in members) result[book] = new OnlineSeriesDecision(new SeriesEdit(name, false, 0), $"온라인 도서 정보의 총서명 '{name}'(으)로 시리즈를 묶음");
        }
        return result;
    }

    /// <summary>저자를 모르는 책은 다른 저자로 보지 않는다.</summary>
    private static bool HaveCommonAuthor(IEnumerable<IReadOnlySet<string>> authors)
    {
        var known = authors.Where(x => x.Count > 0).ToList();
        return known.Count == 0 || known[0].Any(x => known.All(y => y.Contains(x)));
    }
}
