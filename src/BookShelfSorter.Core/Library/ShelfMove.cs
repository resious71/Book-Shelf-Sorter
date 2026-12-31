using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Library;

/// <summary>책을 끌어다 놓을 수 있는 분류(R92).</summary>
/// <param name="SubGenre">'서브 장르\세부 장르'. '기타'이면 null.</param>
/// <param name="IsExact">'기타' 폴더나 선반처럼 그 분류만 가리켰는지 여부. 아니면 그 아래의 모든 분류를 포함한다.</param>
public sealed record ShelfPlace(string Genre, string? SubGenre, bool IsExact = false)
{
    public string Name => SubGenre is null ? IsExact ? $"{Genre} › {GenreCatalog.Other}" : Genre : $"{Genre} › {GenreCatalog.Show(SubGenre)}";

    /// <summary>이미 이 분류 안에 정리되어 있는지. 장르만 짐작한 책은 아직 그 자리에 있지 않다.</summary>
    public bool Holds(ShelfBook book)
    {
        if (book.IsGuess || !book.Genre.Equals(Genre, StringComparison.OrdinalIgnoreCase)) return false;
        if (SubGenre is null && !IsExact) return true;
        var shown = GenreCatalog.Show(SubGenre);
        return book.SubGenre.Equals(shown, StringComparison.OrdinalIgnoreCase) || !IsExact && book.SubGenre.StartsWith(shown + " › ", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>책장에 있는 시리즈 하나(R93).</summary>
/// <param name="SubGenre">'서브 장르\세부 장르'. '기타'이면 null.</param>
public sealed record ShelfSeries(string Name, string Genre, string? SubGenre, IReadOnlyList<ShelfBook> Books)
{
    public string Place => $"{Genre} › {GenreCatalog.Show(SubGenre)}";
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => $"{Name}, {Place}";
}

/// <summary>책장에서 고른 책을 다른 분류로 옮길 계획을 만든다(R83). 파일은 건드리지 않는다.</summary>
public static class ShelfMove
{
    /// <summary>시리즈는 나뉘지 않게 모든 권을 함께 고른다.</summary>
    public static IReadOnlyList<ShelfBook> WithSeries(IReadOnlyList<ShelfBook> chosen, IReadOnlyList<ShelfBook> all)
    {
        var series = chosen.Where(x => x.Series.Length > 0).Select(x => x.SeriesKey).ToHashSet();
        // 책장을 다시 읽으면 같은 책도 새로 만들어지므로 파일로 비교한다.
        var single = chosen.Where(x => x.Series.Length == 0).Select(x => x.Main.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. all.Where(x => x.Series.Length == 0 ? single.Contains(x.Main.File.FullPath) : series.Contains(x.SeriesKey))];
    }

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

    /// <summary>폴더가 나타내는 분류. 장르 목록에 없는 폴더나 시리즈 폴더면 null.</summary>
    /// <param name="root"><see cref="FindRoot"/>로 정한 폴더.</param>
    public static ShelfPlace? PlaceAt(string folder, string root, IReadOnlyList<GenreDefinition> genres)
    {
        folder = PathRules.Normalize(folder);
        if (!PathRules.IsSameOrInside(folder, root)) return null;
        var parts = Path.GetRelativePath(root, folder).Split(Path.DirectorySeparatorChar);
        static string? Match(IEnumerable<string> names, string name) => names.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (genres.FirstOrDefault(x => x.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) is not { } genre) return null;
        if (parts.Length == 1) return new(genre.Name, null);
        if (parts.Length == 2 && parts[1] == GenreCatalog.Other) return new(genre.Name, null, IsExact: true);
        if (parts.Length > 3 || Match(genre.Parents, parts[1]) is not { } parent) return null;
        if (parts.Length == 2) return new(genre.Name, parent);
        if (parts[2] == GenreCatalog.Other) return new(genre.Name, parent, IsExact: true);
        return Match(genre.DetailsOf(parent), parts[2]) is { } detail ? new(genre.Name, $"{parent}{GenreCatalog.Separator}{detail}") : null;
    }

    /// <summary>책장의 선반이 나타내는 분류. 미분류나 중복처럼 장르 목록에 없으면 null.</summary>
    /// <param name="subGenre">화면에 보이는 '서브 장르 › 세부 장르'.</param>
    public static ShelfPlace? PlaceOfShelf(string genre, string subGenre, IReadOnlyList<GenreDefinition> genres)
    {
        if (genres.FirstOrDefault(x => x.Name == genre) is not { } found) return null;
        if (subGenre == GenreCatalog.Other) return new(genre, null, IsExact: true);
        return found.SubGenres.FirstOrDefault(x => GenreCatalog.Show(x) == subGenre) is { } sub ? new(genre, sub, IsExact: true) : null;
    }

    /// <param name="library"><see cref="FindRoot"/>로 정한 폴더의 지금 상태.</param>
    public static MovePlan Plan(MovePlanner planner, TargetLibrary library, IReadOnlyList<ShelfBook> books, string genre, string? subGenre) =>
        planner.Relocate(library, books.SelectMany(x => x.Files.Select(y => (y.File, ShelfPath.For(genre, subGenre, x.Series.Length > 0 ? x.Series : null)))));

    /// <summary>고른 책을 시리즈 하나로 묶은 모습(R90). <see cref="Plan"/>과 <see cref="Groups"/>에 그대로 넘긴다.</summary>
    public static IReadOnlyList<ShelfBook> Bind(IReadOnlyList<ShelfBook> books, string name, string genre, string? subGenre) =>
        [.. books.Select(x => x with { Series = ShelfPath.CleanFolderName(name), Genre = genre, SubGenre = GenreCatalog.Show(subGenre), IsGuess = false })];

    /// <summary>책을 넣을 수 있는 시리즈(R93). 장르 목록에 없는 곳의 시리즈와, 옮길 책이 이미 들어 있는 시리즈는 뺀다.</summary>
    public static IReadOnlyList<ShelfSeries> SeriesFor(IReadOnlyList<ShelfBook> moving, IReadOnlyList<ShelfBook> all, IReadOnlyList<GenreDefinition> genres)
    {
        var own = moving.Where(x => x.Series.Length > 0).Select(x => x.SeriesKey).ToHashSet();
        return [.. all.Where(x => x.Series.Length > 0 && genres.Any(y => y.Name == x.Genre)).GroupBy(x => x.SeriesKey).Where(x => !own.Contains(x.Key)).Select(x =>
        {
            var first = x.First();
            return new ShelfSeries(first.Series, first.Genre, SubGenreOf(first), [.. x]);
        }).OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Place, StringComparer.CurrentCulture)];
    }

    /// <summary>시리즈에 책을 더한 모습(R93). 시리즈의 원래 권도 함께 넘겨, 옛 2단계 폴더에 있던 권과 나뉘지 않게 한다.</summary>
    public static IReadOnlyList<ShelfBook> AddTo(ShelfSeries series, IReadOnlyList<ShelfBook> books) => Bind([.. books, .. series.Books], series.Name, series.Genre, series.SubGenre);

    /// <summary>화면에 보이는 '서브 장르 › 세부 장르'를 저장하는 모양으로 바꾼다. '기타'이면 null.</summary>
    private static string? SubGenreOf(ShelfBook book) => book.SubGenre is "" or GenreCatalog.Other ? null : book.SubGenre.Replace(" › ", GenreCatalog.Separator.ToString());

    // ── 시리즈 풀기 (R110) ──

    /// <summary>시리즈에서 풀 책. 고른 권과, 같은 권의 다른 형식이다.</summary>
    public static IReadOnlyList<ShelfBook> ToUnbind(IReadOnlyList<ShelfBook> chosen, IReadOnlyList<ShelfBook> all)
    {
        var keys = chosen.Where(x => x.Series.Length > 0).Select(x => (x.SeriesKey, x.Main.Key)).ToHashSet();
        return [.. all.Where(x => keys.Contains((x.SeriesKey, x.Main.Key)))];
    }

    /// <summary>시리즈 폴더에 있어, 풀려면 옮겨야 하는 책인지. 아니면 이름으로만 묶인 책이다.</summary>
    public static bool IsInSeriesFolder(ShelfBook book) => book.Series.Length > 0 && book.Main.State == LibraryStats.Shelved;

    /// <summary>시리즈 폴더의 책을 그 장르의 폴더로 꺼내는 계획. 장르는 바꾸지 않는다.</summary>
    public static MovePlan Unbind(MovePlanner planner, TargetLibrary library, IReadOnlyList<ShelfBook> books) =>
        planner.Relocate(library, books.Where(IsInSeriesFolder).SelectMany(x => x.Files.Select(y => (y.File, ShelfPath.For(x.Genre, SubGenreOf(x), null)))));

    /// <summary>푼 책을 기억해, 재분류할 때 다시 묶이거나 다른 장르로 가지 않게 한다. 남은 권과 새 권이 따르는 시리즈의 장르는 그대로 둔다.</summary>
    public static void RememberUnbound(CorrectionStore corrections, IReadOnlyList<ShelfBook> books)
    {
        static IReadOnlyList<BookItem> Items(IEnumerable<ShelfBook> books) => [.. books.SelectMany(x => x.Files).Select(x => new BookItem(x.File))];
        foreach (var place in books.Where(IsInSeriesFolder).GroupBy(x => (x.Genre, Sub: SubGenreOf(x)))) corrections.Save([(Items(place), null)], place.Key.Genre, place.Key.Sub, keepSeries: true);
        corrections.SaveSeries(Items(books), null, isRename: false);
    }

    /// <summary>고른 장르를 기억할 책. 시리즈는 새 권에도 적용되게 묶어서 돌려준다.</summary>
    public static IReadOnlyList<(IReadOnlyList<BookItem> Books, string? SeriesName)> Groups(IReadOnlyList<ShelfBook> books) =>
        [.. books.GroupBy(x => x.Series.Length > 0 ? (object)x.SeriesKey : x).Select(x =>
        {
            var name = x.First().Series is { Length: > 0 } series ? series : null;
            var place = name is null ? null : new ShelfLocation(x.First().Genre, null, name);
            return ((IReadOnlyList<BookItem>)[.. x.SelectMany(y => y.Files).Select(y => new BookItem(y.File, place))], name);
        })];
}
