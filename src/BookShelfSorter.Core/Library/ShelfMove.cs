using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Library;

/// <summary>책장에서 고른 책을 다른 분류로 옮길 계획을 만든다(R83). 파일은 건드리지 않는다.</summary>
public static class ShelfMove
{
    /// <summary>시리즈는 나뉘지 않게 모든 권을 함께 고른다.</summary>
    public static IReadOnlyList<ShelfBook> WithSeries(IReadOnlyList<ShelfBook> chosen, IReadOnlyList<ShelfBook> all)
    {
        var series = chosen.Where(x => x.Series.Length > 0).Select(KeyOf).ToHashSet();
        var single = chosen.Where(x => x.Series.Length == 0).ToHashSet();
        return [.. all.Where(x => x.Series.Length == 0 ? single.Contains(x) : series.Contains(KeyOf(x)))];
    }

    private static (string, string, string, bool) KeyOf(ShelfBook x) => (x.Genre, x.SubGenre, x.Series.ToUpperInvariant(), x.IsGuess);

    /// <summary>장르 폴더를 만들 기준 폴더. 정리된 책은 대상 폴더 안에서, 그 밖의 책장은 책장 폴더 안에서 옮긴다.</summary>
    /// <returns>대상 폴더의 책과 그 밖의 책이 섞여 정할 수 없으면 null.</returns>
    public static string? FindRoot(string shelf, string target, IEnumerable<ShelfBook> books)
    {
        shelf = PathRules.Normalize(shelf);
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target.Trim()) || !Directory.Exists(target.Trim())) return shelf;
        target = PathRules.Normalize(target);
        if (books.SelectMany(x => x.Files).All(x => PathRules.IsSameOrInside(x.File.FullPath, target))) return target;
        return PathRules.IsSameOrInside(target, shelf) ? null : shelf;
    }

    /// <param name="library"><see cref="FindRoot"/>로 정한 폴더의 지금 상태.</param>
    public static MovePlan Plan(MovePlanner planner, TargetLibrary library, IReadOnlyList<ShelfBook> books, string genre, string? subGenre) =>
        planner.Relocate(library, books.SelectMany(x => x.Files.Select(y => (y.File, ShelfPath.For(genre, subGenre, x.Series.Length > 0 ? x.Series : null)))));

    /// <summary>고른 책을 시리즈 하나로 묶은 모습(R90). <see cref="Plan"/>과 <see cref="Groups"/>에 그대로 넘긴다.</summary>
    public static IReadOnlyList<ShelfBook> Bind(IReadOnlyList<ShelfBook> books, string name, string genre, string? subGenre) =>
        [.. books.Select(x => x with { Series = ShelfPath.CleanFolderName(name), Genre = genre, SubGenre = GenreCatalog.Show(subGenre), IsGuess = false })];

    /// <summary>고른 장르를 기억할 책. 시리즈는 새 권에도 적용되게 묶어서 돌려준다.</summary>
    public static IReadOnlyList<(IReadOnlyList<BookItem> Books, string? SeriesName)> Groups(IReadOnlyList<ShelfBook> books) =>
        [.. books.GroupBy(x => x.Series.Length > 0 ? (object)KeyOf(x) : x).Select(x =>
        {
            var name = x.First().Series is { Length: > 0 } series ? series : null;
            var place = name is null ? null : new ShelfLocation(x.First().Genre, null, name);
            return ((IReadOnlyList<BookItem>)[.. x.SelectMany(y => y.Files).Select(y => new BookItem(y.File, place))], name);
        })];
}
