using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Library;

/// <summary>책장에 꽂힌 책 한 권. 같은 책의 여러 형식은 함께 꽂는다(R19).</summary>
/// <param name="IsGuess">장르 폴더에 있지 않아, 파일 정보로 짐작한 장르인지 여부.</param>
/// <param name="Folder">고른 폴더 기준 상대 경로. 바로 아래에 있으면 비어 있다.</param>
public sealed record ShelfBook(IReadOnlyList<StatBook> Files, string Genre, string SubGenre, string Series, bool IsGuess, string Folder)
{
    private TextSearch? _search;
    public StatBook Main => Files[0];
    public string Title => Main.Title;
    public string Formats => string.Join(" · ", Files.Select(x => x.Format).Distinct());
    public long Size => Files.Sum(x => x.Size);
    public TextSearch Search => _search ??= new TextSearch([.. Files.Select(x => x.FileName), Title, Main.Authors, Series, Genre, SubGenre, Formats]);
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
        return await Task.Run(() => (IReadOnlyList<ShelfBook>)[.. files.GroupBy(x => x.Key).Select(x => Make([.. x], library.Root, guesses))
            .OrderBy(x => OrderOf(x.Genre, order)).ThenBy(x => x.SubGenre == GenreCatalog.Other).ThenBy(x => x.SubGenre, StringComparer.CurrentCulture)
            .ThenBy(x => x.Series.Length > 0 ? x.Series : x.Title, StringComparer.CurrentCulture).ThenBy(x => x.Main.VolumeOrder).ThenBy(x => x.Title, StringComparer.CurrentCulture)], ct).ConfigureAwait(false);
    }

    /// <summary>책이 있는 장르를 장르 목록의 순서로 늘어놓는다. 미분류와 중복은 맨 뒤에 둔다.</summary>
    public static IReadOnlyList<(string Genre, int Count)> Genres(IEnumerable<ShelfBook> books) => [.. books.GroupBy(x => x.Genre).Select(x => (x.Key, x.Count()))];

    private static int OrderOf(string genre, Dictionary<string, int> order) => genre switch
    {
        GenreCatalog.Unclassified => int.MaxValue - 1,
        GenreCatalog.Duplicates => int.MaxValue,
        _ => order.GetValueOrDefault(genre, int.MaxValue - 2),
    };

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
