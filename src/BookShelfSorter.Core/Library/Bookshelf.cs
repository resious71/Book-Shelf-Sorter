using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Library;

/// <summary>책장에서 같은 시리즈로 보는 기준. 한 칸에 모으는 책과 함께 옮기는 책이 같도록 여기서만 정한다.</summary>
/// <param name="Name">대문자로 맞춘 시리즈 이름.</param>
public readonly record struct SeriesKey(string Genre, string SubGenre, string Name, bool IsGuess);

/// <summary>책장에 꽂힌 책 한 권. 같은 책이라도 형식이 다르면 따로 꽂는다(R95).</summary>
/// <param name="Files">형식이 같은 파일. 띄어쓰기나 문장 부호만 다른 이름은 함께 둔다.</param>
/// <param name="IsGuess">장르 폴더에 있지 않아, 파일 정보로 짐작한 장르인지 여부.</param>
/// <param name="Folder">고른 폴더 기준 상대 경로. 바로 아래에 있으면 비어 있다.</param>
public sealed record ShelfBook(IReadOnlyList<StatBook> Files, string Genre, string SubGenre, string Series, bool IsGuess, string Folder)
{
    private TextSearch? _search;
    public StatBook Main => Files[0];
    /// <summary>제목. 파일명에서 읽은 제목처럼 권이 빠져 있으면 붙여, 시리즈의 권을 구분할 수 있게 한다.</summary>
    public string Title { get; } = Series.Length > 0 && Files[0] is { Volume.Length: > 0 } main && !NamesVolume(main.Title, main.Volume, Series) ? $"{main.Title} {main.Volume}" : Files[0].Title;
    public SeriesKey SeriesKey => new(Genre, SubGenre, Series.ToUpperInvariant(), IsGuess);
    public string Format => Main.Format;
    /// <summary>제목이 같은 다른 형식과 구분되는 이름.</summary>
    public string TitleWithFormat => $"{Title} ({Format})";
    public long Size => Files.Sum(x => x.Size);
    public TextSearch Search => _search ??= new TextSearch([.. Files.Select(x => x.FileName), Title, Main.Authors, Series, Genre, SubGenre, Format]);

    private static bool NamesVolume(string title, string volume, string series)
    {
        if (title.Equals(series, StringComparison.OrdinalIgnoreCase)) return false;
        var numbers = new string([.. volume.Select(x => char.IsDigit(x) || x == '.' ? x : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return numbers.Length > 0 ? numbers.All(title.Contains) : title.Contains(volume, StringComparison.Ordinal);
    }

    public bool IsIn(string folder) => folder.Length == 0 || Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        Folder.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

/// <summary>고른 폴더의 책을 장르별로 꽂는다(R75). 파일은 건드리지 않는다.</summary>
public static class Bookshelf
{
    public static async Task<IReadOnlyList<ShelfBook>> BuildAsync(LibrarySnapshot library, AppSettings settings, ClassificationService classifier, CancellationToken ct)
    {
        var files = await Task.Run(() => LibraryStats.Build(library, settings.Genres).Books, ct).ConfigureAwait(false);
        var unknown = files.Where(x => x.State == LibraryStats.Elsewhere && x.File.CanBeOrganized).ToList();
        var results = await classifier.ClassifyAsync([.. unknown.Select(x => new BookItem(x.File))], settings, null, ct).ConfigureAwait(false);
        var guesses = results.ToDictionary(x => x.Item.Book.FullPath);
        var order = settings.Genres.Select((x, i) => (x.Name, i)).ToDictionary(x => x.Name, x => x.i);
        return await Task.Run(() => (IReadOnlyList<ShelfBook>)[.. files.GroupBy(x => x.Key).SelectMany(x => ByFormat(Make([.. x], library.Root, guesses)))
            .OrderBy(x => OrderOf(x.Genre, order)).ThenBy(x => x.SubGenre == GenreCatalog.Other).ThenBy(x => x.SubGenre, StringComparer.CurrentCulture)
            .ThenBy(x => x.Series.Length > 0 ? x.Series : x.Title, StringComparer.CurrentCulture).ThenBy(x => x.Main.VolumeOrder).ThenBy(x => x.Title, StringComparer.CurrentCulture)], ct).ConfigureAwait(false);
    }

    /// <summary>선반마다 책을 늘어놓는다(R112). 시리즈는 한 덩어리로 옮기고, 순서가 같은 책은 제목순으로 둔다.</summary>
    /// <param name="books"><see cref="BuildAsync"/>가 만든 순서(제목순)의 책.</param>
    /// <param name="timeOf">책을 추가하거나 읽은 때. 모르면 <see cref="DateTime.MinValue"/>.</param>
    public static IReadOnlyList<ShelfBook> Sort(IReadOnlyList<ShelfBook> books, ShelfOrder order, Func<ShelfBook, DateTime> timeOf)
    {
        if (order == ShelfOrder.Title) return books;
        var shelves = books.GroupBy(x => (x.Genre, x.SubGenre)).Select(shelf => shelf.GroupBy(x => x.Series.Length > 0 ? (object)x.SeriesKey : x));
        if (order == ShelfOrder.Author)
            return [.. shelves.SelectMany(shelf => shelf.Select(x => (Books: x, Author: x.Select(y => y.Main.Authors.Trim()).FirstOrDefault(y => y.Length > 0) ?? ""))
                .OrderBy(x => x.Author.Length == 0).ThenBy(x => x.Author, StringComparer.CurrentCulture).SelectMany(x => x.Books))];
        return [.. shelves.Select(shelf => shelf.Select(x => (Books: x, Time: x.Max(timeOf))).OrderByDescending(x => x.Time).ToList())
            .OrderByDescending(x => x[0].Time).SelectMany(x => x.SelectMany(y => y.Books))];
    }

    /// <summary>같은 시리즈의 책을 한 칸으로 모은다(R94). 한 권만 있으면 형식이 여럿이어도 책 그대로 두고, 시리즈의 폴더를 보고 있으면 모으지 않는다.</summary>
    /// <param name="folder">보고 있는 폴더. 맨 위면 비어 있다.</param>
    public static IReadOnlyList<IReadOnlyList<ShelfBook>> Stack(IReadOnlyList<ShelfBook> books, string folder)
    {
        var name = Path.GetFileName(folder);
        var tiles = new List<List<ShelfBook>>();
        var stacks = new Dictionary<SeriesKey, List<ShelfBook>>();
        foreach (var book in books)
        {
            if (book.Series.Length == 0 || book.Series.Equals(name, StringComparison.OrdinalIgnoreCase)) tiles.Add([book]);
            else if (stacks.TryGetValue(book.SeriesKey, out var stack)) stack.Add(book);
            else tiles.Add(stacks[book.SeriesKey] = [book]);
        }
        return [.. tiles.SelectMany(x => x.DistinctBy(y => y.Main.Key).Count() > 1 ? [x] : x.Select(y => new List<ShelfBook> { y }))];
    }

    /// <summary>책이 있는 장르를 장르 목록의 순서로 늘어놓는다. 미분류와 중복은 맨 뒤에 둔다.</summary>
    public static IReadOnlyList<(string Genre, int Count)> Genres(IEnumerable<ShelfBook> books) => [.. books.GroupBy(x => x.Genre).Select(x => (x.Key, x.Count()))];

    private static int OrderOf(string genre, Dictionary<string, int> order) => genre switch
    {
        GenreCatalog.Unclassified => int.MaxValue - 1,
        GenreCatalog.Duplicates => int.MaxValue,
        _ => order.GetValueOrDefault(genre, int.MaxValue - 2),
    };

    /// <summary>형식마다 한 권으로 나눈다(R95). 정보가 없는 형식도 같은 자리에 꽂히도록 장르와 제목을 정한 뒤에 나눈다.</summary>
    private static IEnumerable<ShelfBook> ByFormat(ShelfBook book) => book.Files.GroupBy(x => x.Format).Select(x => book with { Files = [.. x] });

    private static ShelfBook Make(IReadOnlyList<StatBook> files, string root, Dictionary<string, ClassifiedBook> guesses)
    {
        var main = files[0];
        var folder = Path.GetRelativePath(root, Path.GetDirectoryName(main.File.FullPath)!);
        if (folder == ".") folder = "";
        if (main.State == LibraryStats.Shelved) return new ShelfBook(files, main.Genre, main.SubGenre, main.Series, false, folder);
        // 형식마다 적힌 정보가 다를 수 있으므로 장르를 알아낸 파일을 따른다.
        var known = files.Select(x => guesses.GetValueOrDefault(x.File.FullPath)).OfType<ClassifiedBook>().OrderByDescending(x => x.Classification.Genre is not null).FirstOrDefault();
        return known?.Classification.Genre is { } genre
            ? new ShelfBook(files, genre, GenreCatalog.Show(known.Classification.SubGenre), known.Series ?? "", true, folder)
            : new ShelfBook(files, main.State == GenreCatalog.Duplicates ? GenreCatalog.Duplicates : GenreCatalog.Unclassified, "", known?.Series ?? "", false, folder);
    }
}
