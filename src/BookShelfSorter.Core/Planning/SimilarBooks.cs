using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Planning;

/// <summary>제목·저자·권수·형식은 같지만 내용이 다른 책 묶음(R64).</summary>
/// <param name="Books">이번 목록의 책과, 대상 폴더에 이미 있는 책.</param>
public sealed record SimilarGroup(string Title, IReadOnlyList<BookItem> Books);

/// <summary>유사 중복을 찾아 알리기만 한다. 무엇을 남길지는 사용자가 고른다.</summary>
public static class SimilarBooks
{
    /// <param name="duplicates">내용까지 같은 책. 이미 중복으로 처리하므로 뺀다.</param>
    public static IReadOnlyList<SimilarGroup> Find(IReadOnlyList<ClassifiedBook> books, IReadOnlyDictionary<string, string> duplicates)
    {
        var listed = books.Select(x => x.Item).ToHashSet();
        var all = listed.Concat(books.SelectMany(x => x.Group)).Distinct().Where(x => !duplicates.ContainsKey(x.Book.FullPath));
        var result = new List<SimilarGroup>();
        foreach (var bucket in all.GroupBy(x => (Title: TitleKey(x), x.Volume?.Identity, x.Book.Extension)))
        {
            if (bucket.Key.Title.Length == 0) continue;
            foreach (var same in SplitByAuthor([.. bucket]))
                if (same.Count > 1 && same.Any(listed.Contains))
                    result.Add(new SimilarGroup(same[0].Volume is { } volume ? $"{same[0].SeriesTitle} {volume.Text}" : same[0].Title, same));
        }
        return result;
    }

    /// <summary>"책.epub"과 "책 (1).epub"은 같은 제목으로 본다. 권수가 있으면 시리즈 이름으로 비교한다.</summary>
    private static string TitleKey(BookItem book) =>
        book.Volume is not null ? book.SeriesKey : book.Doubt == NumberDoubt.CopyNumber ? book.BaseKey : book.FileTitleKey;

    /// <summary>저자가 한 명이라도 겹치면 같은 책으로 본다. 저자를 모르는 책은, 다른 저자가 둘 이상이면 어느 쪽인지 알 수 없어 뺀다.</summary>
    private static List<List<BookItem>> SplitByAuthor(List<BookItem> books)
    {
        var groups = new List<(HashSet<string> Authors, List<BookItem> Books)>();
        foreach (var book in books.Where(x => x.AuthorKeys.Count > 0))
        {
            var (authors, members) = (new HashSet<string>(book.AuthorKeys), new List<BookItem> { book });
            foreach (var group in groups.Where(x => x.Authors.Overlaps(book.AuthorKeys)).ToList())
            {
                authors.UnionWith(group.Authors);
                members.InsertRange(0, group.Books);
                groups.Remove(group);
            }
            groups.Add((authors, members));
        }
        var unknown = books.Where(x => x.AuthorKeys.Count == 0).ToList();
        if (groups.Count == 0) return [unknown];
        if (groups.Count == 1) groups[0].Books.AddRange(unknown);
        return [.. groups.Select(x => x.Books)];
    }
}
