using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Library;

/// <summary>대상 폴더에 정리된 책의 현황(R52, R66).</summary>
public static class LibraryStats
{
    public const string Summary = "요약", All = "전체", Shelved = "장르 폴더", Elsewhere = "그 밖의 폴더", SeriesTable = "시리즈";

    public static StatReport Build(LibrarySnapshot library, IReadOnlyList<GenreDefinition> genres)
    {
        var catalog = new GenreCatalog(genres);
        var rows = library.Books.AsParallel().AsOrdered().Select(x => Make(x, library.Root, catalog)).ToList();
        List<StatBook> all = [.. rows.Select(x => x.Book)];
        List<StatBook> shelved = [.. rows.Where(x => x.Item.Shelf is not null).Select(x => x.Book)];
        var total = StatRow.CountBooks(all);
        StatRow Row(string name) => new(name, name == All ? all : [.. all.Where(x => x.State == name)], total);
        const string basis = "장르 폴더에 정리된 책 기준입니다.";

        var series = rows.Where(x => x.Item.Shelf?.Series is not null)
            .GroupBy(x => (x.Book.Genre, x.Book.SubGenre, Series: x.Book.Series.ToUpperInvariant())).ToList();
        var inSeries = StatRow.CountBooks(series.SelectMany(x => x).Select(x => x.Book));
        return new StatReport("서재",
        [
            new StatTable(Summary, "대상 폴더의 모든 책 기준입니다.", [Row(All), Row(Shelved), Row(GenreCatalog.Unclassified), Row(GenreCatalog.Duplicates), Row(Elsewhere)]),
            StatTable.Genres(basis, shelved),
            StatTable.SubGenres(basis, shelved),
            StatTable.Details(basis, shelved),
            StatTable.Formats("대상 폴더의 모든 책 기준입니다.", all),
            new StatTable(SeriesTable, "시리즈 폴더에 있는 책 기준입니다. 빠진 권은 가진 권의 중간만 표시합니다.", [.. series.Select(x =>
                new StatRow(x.First().Book.Series, [.. x.Select(y => y.Book).OrderBy(y => y.VolumeOrder)], inSeries) { Missing = MissingVolumes.Describe(x.Select(y => y.Item)) })
                .OrderByDescending(x => x.Books).ThenBy(x => x.Name, StringComparer.CurrentCulture)]),
        ]) { Books = all };
    }

    private static (BookItem Item, StatBook Book) Make(ScannedBook file, string root, GenreCatalog catalog)
    {
        var relative = Path.GetRelativePath(root, file.FullPath);
        var folder = Path.GetDirectoryName(relative) ?? "";
        var item = new BookItem(file, TargetLibrary.Locate(relative, catalog));
        var top = relative.Split(Path.DirectorySeparatorChar) is [var first, _, ..] ? first : "";
        var state = item.Shelf is not null ? Shelved
            : top.Equals(GenreCatalog.Unclassified, StringComparison.OrdinalIgnoreCase) ? GenreCatalog.Unclassified
            : top.Equals(GenreCatalog.Duplicates, StringComparison.OrdinalIgnoreCase) ? GenreCatalog.Duplicates : Elsewhere;
        return (item, new StatBook(file, MovePlan.StemKey(folder, relative), item.Title, string.Join(", ", item.DisplayAuthors), item.Shelf?.Genre ?? "",
            item.Shelf is null ? "" : GenreCatalog.Show(item.Shelf.SubGenre), item.Shelf?.Series ?? "", item.Volume?.Text ?? "", state, folder.Length == 0 ? "(대상 폴더)" : folder,
            file.Status == BookStatus.Ready ? "" : file.Reason ?? Labels.Status(file.Status)) { VolumeOrder = item.Volume?.Order ?? -1 });
    }
}
