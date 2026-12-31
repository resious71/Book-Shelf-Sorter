using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Reading;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>책장 탭(R75).</summary>
public sealed class BookshelfTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Book(string path, string title, string subject = "", string author = "김하나") =>
        _temp.Write(path, SampleBooks.Epub($"<dc:title>{title}</dc:title><dc:creator>{author}</dc:creator>{(subject.Length > 0 ? $"<dc:subject>{subject}</dc:subject>" : "")}", ("a.txt", path)));

    private async Task<IReadOnlyList<ShelfBook>> Read()
    {
        var store = new LibraryStore(_temp.At("data"));
        await store.RefreshAsync(_temp.At("books"), null, Ct);
        return await Bookshelf.BuildAsync(store.Load(_temp.At("books")), new AppSettings(), new ClassificationService(new CorrectionStore(_temp.At("data")), [new FileInfoStage()]), Ct);
    }

    [Fact]
    public async Task Books_are_shelved_by_folder_and_guessed_when_not_organized()
    {
        Book("books/소설/판타지/용의 숲/용의 숲 2.epub", "용의 숲 2");
        Book("books/소설/판타지/용의 숲/용의 숲 1.epub", "용의 숲 1");
        _temp.Write("books/소설/판타지/용의 숲/용의 숲 1.pdf", SampleBooks.Pdf(60));
        Book("books/미분류/모르는 책.epub", "모르는 책");
        Book("books/중복/용의 숲 1.epub", "용의 숲 1");
        Book("books/받은 책/새 폴더/코드 읽기.epub", "코드 읽기", "Computers");
        Book("books/바로 아래.epub", "바로 아래");
        var before = Directory.GetFileSystemEntries(_temp.At("books"), "*", SearchOption.AllDirectories);

        var books = await Read();

        Assert.Equal(before, Directory.GetFileSystemEntries(_temp.At("books"), "*", SearchOption.AllDirectories));
        Assert.Equal([("소설", 3), ("IT", 1), ("미분류", 2), ("중복", 1)], Bookshelf.Genres(books));
        Assert.Equal(["용의 숲 1 (EPUB)", "용의 숲 1 (PDF)", "용의 숲 2 (EPUB)"], books.Take(3).Select(x => x.TitleWithFormat));
        var guess = Assert.Single(books, x => x.IsGuess);
        Assert.Equal(("IT", Path.Combine("받은 책", "새 폴더")), (guess.Genre, guess.Folder));
        Assert.Equal("", books.Single(x => x.Title == "바로 아래").Folder);
    }

    [Fact]
    public async Task Folders_narrow_the_shelf_step_by_step_and_search_works_inside()
    {
        Book("books/소설/판타지/용의 숲.epub", "용의 숲");
        Book("books/소설/판타지 모음/용의 바다.epub", "용의 바다");
        Book("books/소설/추리/빈 방.epub", "빈 방");
        var books = await Read();
        List<string> In(string folder, string search = "") => [.. books.Where(x => x.IsIn(folder) && x.Search.Matches(search)).Select(x => x.Title).Order()];
        Assert.Equal(3, In("").Count);
        Assert.Equal(3, In("소설").Count);
        Assert.Equal(["용의 숲"], In(@"소설\판타지")); // 이름이 비슷한 옆 폴더는 들어가지 않는다.
        Assert.Equal(["용의 바다", "용의 숲"], In("소설", "용의"));
        Assert.Empty(In(@"소설\추리", "용의"));

        var tree = ShelfTree.Build(books.Where(x => x.Search.Matches("용의")).Select(x => (x.Folder, (object)x)), @"소설\추리");
        var novel = Assert.Single(tree.Children);
        Assert.Equal(("소설", 2), (novel.Name, novel.Books));
        Assert.Equal((@"소설\추리", 0), novel.Children.Where(x => x.Name == "추리").Select(x => (x.Path, x.Books)).Single()); // 고른 폴더는 찾은 책이 없어도 남는다.
    }

    [Fact]
    public async Task Each_format_of_a_book_has_its_own_place()
    {
        Book("books/소설/판타지/기타/빛의 문.epub", "빛의 문");
        _temp.Write("books/소설/판타지/기타/빛의 문.pdf", SampleBooks.Pdf(60));
        Book("books/받은 책/코드 읽기.epub", "코드 읽기", "Computers");
        _temp.Write("books/받은 책/코드_읽기.pdf", SampleBooks.Pdf(60));
        var (before, all) = (Files(), await Read());

        // 책마다 형식은 하나이고, 정보가 없는 PDF도 EPUB과 같은 자리에 같은 제목으로 꽂힌다.
        Assert.Equal(["빛의 문 (EPUB)", "빛의 문 (PDF)", "코드 읽기 (EPUB)", "코드 읽기 (PDF)"], all.Select(x => x.TitleWithFormat));
        Assert.All(all, x => Assert.Single(x.Files));
        Assert.Equal([("소설", 2), ("IT", 2)], Bookshelf.Genres(all));
        Assert.Equal(["빛의 문 (PDF)"], all.Where(x => x.Search.Matches("빛의 pdf")).Select(x => x.TitleWithFormat));

        // 하나만 골라 옮기면 다른 형식은 그대로 있다.
        var pdf = ShelfMove.WithSeries([.. all.Where(x => x is { Title: "빛의 문", Format: "PDF" })], all);
        var job = Runner().Run(Runner().Create(Move(pdf, "소설", "SF"), false, true), new RunControl(), null);
        Assert.Equal(1, job.Done);
        Assert.Contains("소설/SF/기타/빛의 문.pdf", Files());
        Assert.Contains("소설/판타지/기타/빛의 문.epub", Files());
        Assert.Equal(1, Runner().Undo(job.Id, new RunControl(), null).Undone);
        Assert.Equal(before, Files());
    }

    // ── 끌어다 놓을 곳 (R92) ──

    [Theory]
    [InlineData("소설", "소설", null, false)]
    [InlineData(@"소설\기타", "소설", null, true)]
    [InlineData(@"소설\판타지", "소설", "판타지", false)]
    [InlineData(@"소설\판타지\기타", "소설", "판타지", true)]
    [InlineData(@"만화\소년·액션\배틀·모험", "만화", @"소년·액션\배틀·모험", false)]
    public void Folder_shows_which_genre_it_holds(string folder, string genre, string? sub, bool isExact) =>
        Assert.Equal(new ShelfPlace(genre, sub, isExact), ShelfMove.PlaceAt(_temp.At(@"books\" + folder), _temp.At("books"), new AppSettings().Genres));

    [Theory]
    [InlineData("")]
    [InlineData("미분류")]
    [InlineData("중복")]
    [InlineData("내 폴더")]
    [InlineData(@"소설\판타지\용의 숲")]
    [InlineData(@"소설\판타지\기타\용의 숲")]
    [InlineData(@"..\밖\소설")]
    public void Other_folders_are_not_a_genre(string folder) => Assert.Null(ShelfMove.PlaceAt(_temp.At(@"books\" + folder), _temp.At("books"), new AppSettings().Genres));

    [Fact]
    public async Task Books_already_in_the_genre_are_not_moved_by_dropping()
    {
        Book("books/만화/소년·액션/배틀·모험/가.epub", "가");
        Book("books/만화/소년·액션/기타/나.epub", "나");
        Book("books/만화/기타/다.epub", "다");
        Book("books/받은 책/라.epub", "라", "만화");
        var books = await Read();
        string In(ShelfPlace place) => string.Concat(books.Where(place.Holds).Select(x => x.Title).Order());
        Assert.True(books.Single(x => x.Title == "라") is { Genre: "만화", IsGuess: true }); // 장르만 짐작한 책은 옮길 수 있어야 한다.
        Assert.Equal("가나다", In(new("만화", null)));
        Assert.Equal("다", In(new("만화", null, IsExact: true)));
        Assert.Equal("가나", In(new("만화", "소년·액션")));
        Assert.Equal("나", In(new("만화", "소년·액션", IsExact: true)));
        Assert.Equal("가", In(new("만화", @"소년·액션\배틀·모험")));
        Assert.Equal("", In(new("소설", null)));
    }

    [Fact]
    public async Task Each_shelf_is_a_place_to_drop_books()
    {
        Book("books/소설/판타지/정통 판타지/가.epub", "가");
        Book("books/소설/판타지/기타/나.epub", "나");
        Book("books/소설/기타/다.epub", "다");
        Book("books/미분류/라.epub", "라");
        var (books, genres) = (await Read(), new AppSettings().Genres);
        ShelfPlace? Of(string title) => books.Single(x => x.Title == title) is var x ? ShelfMove.PlaceOfShelf(x.Genre, x.SubGenre, genres) : null;
        Assert.Equal(new ShelfPlace("소설", @"판타지\정통 판타지", true), Of("가"));
        Assert.Equal(new ShelfPlace("소설", "판타지", true), Of("나"));
        Assert.Equal(new ShelfPlace("소설", null, true), Of("다"));
        Assert.Null(Of("라"));
        Assert.Null(ShelfMove.PlaceOfShelf("중복", "", genres));
        Assert.Null(ShelfMove.PlaceOfShelf("소설", "없는 장르", genres));
        // 선반은 그 분류만 뜻한다. 세부 장르에 있는 책도 서브 장르의 선반으로 옮길 수 있다.
        foreach (var title in new[] { "가", "나", "다" }) Assert.Equal(title, Assert.Single(books, Of(title)!.Holds).Title);
    }

    // ── 다른 분류로 이동 (R83) ──

    private WorkRunner Runner() => new(_temp.At("data"));
    private List<string> Files() => [.. Directory.EnumerateFiles(_temp.At("books"), "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(_temp.At("books"), x).Replace('\\', '/')).Order(StringComparer.Ordinal)];
    private MovePlan Move(IReadOnlyList<ShelfBook> books, string genre, string? sub) =>
        ShelfMove.Plan(new MovePlanner(new ContentComparer()), TargetLibrary.Read(_temp.At("books"), null, Ct), books, genre, sub);

    [Fact]
    public async Task Books_chosen_before_the_shelf_was_read_again_are_still_found()
    {
        Book("books/소설/판타지/기타/용의 숲/용의 숲 1.epub", "용의 숲 1");
        Book("books/소설/판타지/기타/다른 책.epub", "다른 책");
        var chosen = await Read();
        Assert.Equal(["다른 책", "용의 숲 1"], ShelfMove.WithSeries(chosen, await Read()).Select(x => x.Title).Order());
    }

    [Fact]
    public async Task Chosen_volume_moves_with_its_series_and_can_be_undone()
    {
        Book("books/소설/판타지/기타/용의 숲/용의 숲 1.epub", "용의 숲 1");
        Book("books/소설/판타지/기타/용의 숲/용의 숲 2.epub", "용의 숲 2");
        _temp.Write("books/소설/판타지/기타/용의 숲/용의 숲 2.pdf", SampleBooks.Pdf(60));
        Book("books/소설/판타지/기타/다른 책.epub", "다른 책");
        var (before, all) = (Files(), await Read());

        var moving = ShelfMove.WithSeries([all.Single(x => x.Title == "용의 숲 1")], all);
        Assert.Equal(["용의 숲 1 (EPUB)", "용의 숲 2 (EPUB)", "용의 숲 2 (PDF)"], moving.Select(x => x.TitleWithFormat));
        var plan = Move(moving, "만화", @"소년·액션\배틀·모험");
        Assert.Equal(before, Files()); // 계획만으로는 옮기지 않는다.

        var corrections = new CorrectionStore(_temp.At("data"));
        corrections.Save(ShelfMove.Groups(moving), "만화", @"소년·액션\배틀·모험");
        var job = Runner().Run(Runner().Create(plan, false, true), new RunControl(), null);
        Assert.Equal(3, job.Done);
        Assert.Equal(["만화/소년·액션/배틀·모험/용의 숲/용의 숲 1.epub", "만화/소년·액션/배틀·모험/용의 숲/용의 숲 2.epub", "만화/소년·액션/배틀·모험/용의 숲/용의 숲 2.pdf", "소설/판타지/기타/다른 책.epub"], Files().Order(StringComparer.Ordinal));

        // 재분류하거나 새 권이 들어와도 고른 장르를 따른다.
        Book("new/용의 숲 3.epub", "용의 숲 3", "판타지");
        foreach (var (folder, name) in new[] { ("books", "용의 숲 1.epub"), ("new", "용의 숲 3.epub") })
        {
            var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At(folder) }, null, null, Ct);
            var item = new BookItem(scan.Books.Single(x => x.FileName == name));
            Assert.Equal(("만화", @"소년·액션\배틀·모험"), corrections.Find([item], Ct).Values.Select(x => (x.Genre, x.SubGenre)).Single());
        }

        Assert.Equal(3, Runner().Undo(job.Id, new RunControl(), null).Undone);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Chosen_books_become_one_series_that_survives_reclassifying()
    {
        Book("books/소설/판타지/기타/빛의 문.epub", "빛의 문", author: "김하나");
        Book("books/소설/SF/기타/어둠의 문.epub", "어둠의 문", author: "이두리");
        Book("books/소설/SF/기타/그대로.epub", "그대로");
        var (before, all) = (Files(), await Read());

        var bound = ShelfMove.Bind([.. all.Where(x => x.Title.EndsWith('문'))], "문: 연작", "소설", "판타지");
        var corrections = new CorrectionStore(_temp.At("data"));
        var group = Assert.Single(ShelfMove.Groups(bound));
        Assert.Equal((2, "문 연작"), (group.Books.Count, group.SeriesName));
        corrections.Save([group], "소설", "판타지");
        corrections.SaveSeries(group.Books, group.SeriesName, isRename: false);
        var job = Runner().Run(Runner().Create(Move(bound, "소설", "판타지"), false, true), new RunControl(), null);
        Assert.Equal(2, job.Done);
        Assert.Equal(["소설/SF/기타/그대로.epub", "소설/판타지/기타/문 연작/빛의 문.epub", "소설/판타지/기타/문 연작/어둠의 문.epub"], Files());

        // 저자가 달라도 다시 분류할 때 나뉘지 않는다.
        var shelf = (await Read()).Where(x => x.Series == "문 연작").SelectMany(x => x.Files).Select(x => new BookItem(x.File, new ShelfLocation("소설", "판타지", "문 연작"), @"소설\판타지\기타\문 연작")).ToList();
        Assert.Equal(2, shelf.Count);
        var series = Assert.Single(SeriesGrouper.Group(shelf, corrections.FindSeriesEdits(shelf, Ct)).Groups);
        Assert.Equal(("문 연작", 2), (series.Name, series.Books.Count));

        Assert.Equal(2, Runner().Undo(job.Id, new RunControl(), null).Undone);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Book_joins_an_existing_series_and_stays_after_reclassifying()
    {
        Book("books/소설/판타지/용의 숲/용의 숲 1.epub", "용의 숲 1"); // 옛 2단계 폴더
        Book("books/소설/판타지/용의 숲/용의 숲 2.epub", "용의 숲 2");
        Book("books/만화/기타/별 이야기/별 이야기 1.epub", "별 이야기 1");
        Book("books/만화/기타/별 이야기/별 이야기 2.epub", "별 이야기 2");
        Book("books/미분류/숲의 비밀.epub", "숲의 비밀", author: "이두리");
        var (before, all) = (Files(), await Read());
        var moving = ShelfMove.WithSeries([all.Single(x => x.Title == "숲의 비밀")], all);
        var genres = new AppSettings().Genres;

        var series = ShelfMove.SeriesFor(moving, all, genres);
        Assert.Equal([("별 이야기", "만화 › 기타", 2), ("용의 숲", "소설 › 판타지", 2)], series.Select(x => (x.Name, x.Place, x.Books.Count)));
        // 자기 시리즈는 고를 수 없다.
        Assert.Equal(["별 이야기"], ShelfMove.SeriesFor([.. all.Where(x => x.Series == "용의 숲")], all, genres).Select(x => x.Name));

        var bound = ShelfMove.AddTo(series[1], moving);
        var group = Assert.Single(ShelfMove.Groups(bound));
        var corrections = new CorrectionStore(_temp.At("data"));
        corrections.Save([group], "소설", "판타지");
        corrections.SaveSeries(group.Books, group.SeriesName, isRename: false);
        var job = Runner().Run(Runner().Create(Move(bound, "소설", "판타지"), false, true), new RunControl(), null);
        Assert.Equal(3, job.Done); // 원래 권도 같은 폴더로 모인다.
        Assert.Equal(["소설/판타지/기타/용의 숲/숲의 비밀.epub", "소설/판타지/기타/용의 숲/용의 숲 1.epub", "소설/판타지/기타/용의 숲/용의 숲 2.epub"], Files().Where(x => x.StartsWith("소설")));

        var shelf = (await Read()).Where(x => x.Series == "용의 숲").SelectMany(x => x.Files).Select(x => new BookItem(x.File, new ShelfLocation("소설", "판타지", "용의 숲"), @"소설\판타지\기타\용의 숲")).ToList();
        Assert.Equal(3, Assert.Single(SeriesGrouper.Group(shelf, corrections.FindSeriesEdits(shelf, Ct)).Groups).Books.Count);

        // 제자리에 있는 시리즈에 넣을 때는 새 책만 옮긴다.
        all = await Read();
        var one = all.Where(x => x.Title == "별 이야기 1").ToList();
        Assert.Single(Move(ShelfMove.AddTo(ShelfMove.SeriesFor([], all, genres).Single(x => x.Name == "용의 숲"), one), "소설", "판타지").Movable);

        Assert.Equal(3, Runner().Undo(job.Id, new RunControl(), null).Undone);
        Assert.Equal(before, Files());
    }

    // ── 시리즈 풀기 (R110) ──

    [Fact]
    public async Task Unbound_series_becomes_separate_books_that_stay_apart()
    {
        Book("books/소설/판타지/기타/용의 숲/용의 숲 1.epub", "용의 숲 1");
        Book("books/소설/판타지/기타/용의 숲/용의 숲 2.epub", "용의 숲 2");
        _temp.Write("books/소설/판타지/기타/용의 숲/용의 숲 2.pdf", SampleBooks.Pdf(60));
        Book("books/소설/판타지/용의 숲/용의 숲 3.epub", "용의 숲 3"); // 옛 2단계 폴더
        Book("books/소설/판타지/기타/용의 숲 1.epub", "이름만 같은 책", author: "이두리");
        var (before, all) = (Files(), await Read());
        var corrections = new CorrectionStore(_temp.At("data"));

        var books = ShelfMove.ToUnbind([.. all.Where(x => x.Series == "용의 숲")], all);
        Assert.Equal(4, books.Count);
        var plan = ShelfMove.Unbind(new MovePlanner(new ContentComparer()), TargetLibrary.Read(_temp.At("books"), null, Ct), books);
        Assert.Equal(before, Files()); // 계획만으로는 옮기지 않는다.
        ShelfMove.RememberUnbound(corrections, books);
        var job = Runner().Run(Runner().Create(plan, false, true), new RunControl(), null);
        Assert.Equal(4, job.Done);
        // 장르는 그대로이고, 이름이 겹치면 덮어쓰지 않고 번호를 붙인다.
        Assert.Equal(new[] { "용의 숲 1 [2].epub", "용의 숲 1.epub", "용의 숲 2.epub", "용의 숲 2.pdf", "용의 숲 3.epub" }.Select(x => "소설/판타지/기타/" + x).Order(StringComparer.Ordinal), Files());
        Assert.False(Directory.Exists(_temp.At("books/소설/판타지/기타/용의 숲")));
        all = await Read();
        Assert.All(all, x => Assert.Equal(("소설", "판타지", ""), (x.Genre, x.SubGenre, x.Series)));

        // 다시 분류해도 묶이지 않고 장르도 그대로다.
        var items = all.SelectMany(x => x.Files).Where(x => x.Title.StartsWith("용의 숲", StringComparison.Ordinal)).Select(x => new BookItem(x.File, new ShelfLocation("소설", "판타지", null), @"소설\판타지\기타")).ToList();
        Assert.Equal(4, items.Count);
        Assert.All(SeriesGrouper.Group(items, corrections.FindSeriesEdits(items, Ct)).Groups, x => Assert.Null(x.Name));
        Assert.All(corrections.Find(items, Ct).Values, x => Assert.Equal(("소설", "판타지"), (x.Genre, x.SubGenre)));
        Assert.Equal(4, corrections.Find(items, Ct).Count);

        Assert.Equal(4, Runner().Undo(job.Id, new RunControl(), null).Undone);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Only_the_chosen_volume_leaves_the_series_with_all_its_formats()
    {
        foreach (var x in new[] { "용의 숲 1", "용의 숲 2", "용의 숲 3" }) Book($"books/소설/판타지/기타/용의 숲/{x}.epub", x);
        _temp.Write("books/소설/판타지/기타/용의 숲/용의 숲 2.pdf", SampleBooks.Pdf(60));
        Book("books/소설/판타지/기타/다른 책.epub", "다른 책");
        var all = await Read();
        var corrections = new CorrectionStore(_temp.At("data"));
        corrections.Save(ShelfMove.Groups([.. all.Where(x => x.Series.Length > 0)]), "소설", "판타지");

        // 시리즈가 아닌 책은 함께 골라도 풀 것이 없다.
        var books = ShelfMove.ToUnbind([.. all.Where(x => x.Title == "다른 책" || x is { Title: "용의 숲 2", Format: "EPUB" })], all);
        Assert.Equal(["용의 숲 2 (EPUB)", "용의 숲 2 (PDF)"], books.Select(x => x.TitleWithFormat));
        ShelfMove.RememberUnbound(corrections, books);
        var plan = ShelfMove.Unbind(new MovePlanner(new ContentComparer()), TargetLibrary.Read(_temp.At("books"), null, Ct), books);
        Assert.Equal(2, Runner().Run(Runner().Create(plan, false, true), new RunControl(), null).Done);
        Assert.Equal(["용의 숲 1", "용의 숲 3"], (await Read()).Where(x => x.Series == "용의 숲").Select(x => x.Title));

        // 남은 시리즈에 새 권이 들어오면 전처럼 시리즈의 장르를 따른다.
        Book("new/용의 숲 4.epub", "용의 숲 4");
        var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At("new") }, null, null, Ct);
        Assert.Equal("소설", Assert.Single(corrections.Find([new BookItem(scan.Books.Single())], Ct).Values).Genre);
    }

    [Fact]
    public async Task Books_grouped_only_by_name_are_unbound_without_moving()
    {
        Book("books/받은 책/용의 숲 1.epub", "용의 숲 1", "판타지");
        Book("books/받은 책/용의 숲 2.epub", "용의 숲 2", "판타지");
        var (before, all) = (Files(), await Read());
        Assert.All(all, x => Assert.Equal("용의 숲", x.Series));
        var books = ShelfMove.ToUnbind(all, all);
        Assert.DoesNotContain(books, ShelfMove.IsInSeriesFolder);
        Assert.Empty(ShelfMove.Unbind(new MovePlanner(new ContentComparer()), TargetLibrary.Read(_temp.At("books"), null, Ct), books).Moves);
        ShelfMove.RememberUnbound(new CorrectionStore(_temp.At("data")), books);
        Assert.All(await Read(), x => Assert.Equal("", x.Series));
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Volumes_can_be_told_apart_without_book_information()
    {
        foreach (var x in new[] { "끝없는 길 1.txt", "끝없는 길 2.txt", "끝없는 길 10.txt" }) _temp.Write($"books/만화/기타/끝없는 길/{x}", System.Text.Encoding.UTF8.GetBytes(x));
        Book("books/만화/기타/별 이야기/별 이야기 1.epub", "별 이야기 1");
        Book("books/만화/기타/별 이야기/별 이야기 2.epub", "별 이야기 2");
        Book("books/만화/기타/긴 노래/긴 노래 2부 3권.epub", "긴 노래 2부 3권");
        Assert.Equal(["긴 노래 2부 3권", "끝없는 길 1권", "끝없는 길 2권", "끝없는 길 10권", "별 이야기 1", "별 이야기 2"], (await Read()).Select(x => x.Title));
    }

    [Fact]
    public async Task Series_takes_one_place_on_the_shelf()
    {
        foreach (var x in new[] { "용의 숲 1", "용의 숲 2", "용의 숲 3" }) Book($"books/소설/판타지/기타/용의 숲/{x}.epub", x);
        Book("books/소설/판타지/기타/혼자/혼자 1.epub", "혼자 1");
        Book("books/소설/판타지/기타/다른 책.epub", "다른 책");
        Book("books/만화/기타/용의 숲/용의 숲 1.epub", "용의 숲 1", author: "이두리");
        Book("books/만화/기타/용의 숲/용의 숲 2.epub", "용의 숲 2", author: "이두리");
        var all = await Read();
        static string[] Tiles(IReadOnlyList<ShelfBook> books, string folder) => [.. Bookshelf.Stack(books, folder).Select(x => $"{x[0].Genre} {x[0].Title} {x.Count}").Order(StringComparer.Ordinal)];

        // 장르가 다르면 이름이 같아도 다른 시리즈이고, 한 권뿐인 시리즈는 책 그대로 둔다.
        Assert.Equal(["만화 용의 숲 1 2", "소설 다른 책 1", "소설 용의 숲 1 3", "소설 혼자 1 1"], Tiles(all, ""));
        Assert.Equal(all.Count, Bookshelf.Stack(all, "").Sum(x => x.Count));
        // 시리즈의 폴더를 고르면 모든 권을 보여준다.
        var folder = @"소설\판타지\기타\용의 숲";
        Assert.Equal(["소설 용의 숲 1 1", "소설 용의 숲 2 1", "소설 용의 숲 3 1"], Tiles([.. all.Where(x => x.IsIn(folder))], folder));
        // 형식만 다른 한 권은 모으지 않는다. 검색에서 한 권만 찾았을 때도 같다.
        _temp.Write("books/소설/판타지/기타/혼자/혼자 1.pdf", SampleBooks.Pdf(60));
        _temp.Write("books/소설/판타지/기타/용의 숲/용의 숲 2.pdf", SampleBooks.Pdf(60));
        all = await Read();
        Assert.Equal(["만화 용의 숲 1 2", "소설 다른 책 1", "소설 용의 숲 1 4", "소설 혼자 1 1", "소설 혼자 1 1"], Tiles(all, ""));
        Assert.Equal(["소설 용의 숲 2 1", "소설 용의 숲 2 1"], Tiles([.. all.Where(x => x is { Genre: "소설", Title: "용의 숲 2" })], ""));
        // 한 칸에 모은 책과 함께 옮기는 책이 같다.
        foreach (var stack in Bookshelf.Stack(all, "").Where(x => x.Count > 1)) Assert.Equal(stack, ShelfMove.WithSeries([stack[0]], all));
    }

    [Fact]
    public async Task Reading_progress_of_a_series_is_the_average_of_its_volumes()
    {
        foreach (var x in new[] { "용의 숲 1", "용의 숲 2" }) Book($"books/소설/판타지/기타/용의 숲/{x}.epub", x);
        _temp.Write("books/소설/판타지/기타/용의 숲/용의 숲 2.pdf", SampleBooks.Pdf(60));
        var all = await Read();
        ShelfReading Of(IReadOnlyList<ShelfBook> books, params (string File, double Progress, bool IsReading)[] log) => ShelfReading.Of(books, path => log.Where(x => path.EndsWith(x.File, StringComparison.Ordinal))
            .Select(x => new ReadingBook(1, path, 1, "", "", "", x.Progress, default, default, null, x.IsReading, null, default)).FirstOrDefault());

        Assert.Equal((3, 0.0, "", false, 2), (all.Count, Of(all).Progress, Of(all).Text, Of(all).IsFinished, Of(all).Volumes));
        var some = Of(all, ("1.epub", 0.3, false), ("2.epub", 0.1, true), ("2.pdf", 0.5, true)); // 다 읽음으로 바꾼 책은 1로 본다.
        Assert.Equal((0.75, "75%", 1, false), (some.Progress, some.Text, some.Finished, some.IsFinished));
        Assert.Equal("다 읽음", Of(all, ("1.epub", 1, false), ("2.pdf", 1, false)).Text);
        // 끝까지 넘겼어도 다 읽음이 아니면 100%로 적지 않는다.
        Assert.Equal("99%", Of([all[0]], ("1.epub", 1, true)).Text);
        Assert.Equal("0%", Of([all[0]], ("1.epub", 0, true)).Text);
    }

    [Fact]
    public async Task Shelves_can_be_sorted_without_splitting_a_series()
    {
        foreach (var x in new[] { "용의 숲 1", "용의 숲 2", "용의 숲 3" }) Book($"books/소설/판타지/기타/용의 숲/{x}.epub", x, author: "나");
        Book("books/소설/판타지/기타/가.epub", "가", author: "다");
        Book("books/소설/판타지/기타/하.epub", "하", author: "가");
        Book("books/소설/판타지/기타/마.epub", "마", author: "");
        Book("books/역사/기타/옛날.epub", "옛날", author: "라");
        var all = await Read();
        string[] Titles(ShelfOrder order, params (string Title, int Day)[] times) =>
            [.. Bookshelf.Sort(all, order, x => times.Where(y => y.Title == x.Title).Select(y => new DateTime(2026, 1, y.Day)).FirstOrDefault()).Select(x => x.Title)];

        Assert.Equal(["가", "마", "용의 숲 1", "용의 숲 2", "용의 숲 3", "하", "옛날"], Titles(ShelfOrder.Title));
        Assert.Equal(["하", "용의 숲 1", "용의 숲 2", "용의 숲 3", "가", "마", "옛날"], Titles(ShelfOrder.Author)); // 저자를 모르는 책은 뒤에 둔다.
        // 시리즈는 가장 최근 권의 때를 따르고 권 순서는 그대로다. 가장 최근의 책이 있는 선반이 앞에 온다.
        Assert.Equal(["옛날", "용의 숲 1", "용의 숲 2", "용의 숲 3", "하", "가", "마"], Titles(ShelfOrder.Read, ("옛날", 9), ("용의 숲 2", 5), ("하", 3)));
        Assert.Equal(["하", "가", "용의 숲 1", "용의 숲 2", "용의 숲 3", "마", "옛날"], Titles(ShelfOrder.Added, ("하", 9), ("가", 8), ("용의 숲 1", 7), ("마", 2), ("옛날", 1)));
        Assert.Equal(4, Bookshelf.Stack(Bookshelf.Sort([.. all.Where(x => x.Genre == "소설")], ShelfOrder.Added, _ => default), "").Count);
    }

    [Theory]
    [InlineData("해리 포터와", "해리 포터와 마법사의 돌", "해리 포터와 비밀의 방")]
    [InlineData("용의 숲", "용의 숲 1", "용의 숲 2")]
    [InlineData("바다", "바다", "바람")]
    public void Series_name_starts_from_what_the_titles_share(string expected, params string[] names)
    {
        List<BookItem> books = [.. names.Select(x => new BookItem(new ScannedBook { FullPath = $@"C:\b\{x}.epub", Extension = ".epub", Size = 1, LastWriteTimeUtc = default, Status = BookStatus.Ready }))];
        Assert.Equal(expected, SeriesName.Suggest([], books));
        Assert.Equal("이미 있는 시리즈", SeriesName.Suggest([null, "", "이미 있는 시리즈"], books));
    }

    [Fact]
    public async Task Moving_never_overwrites_and_leaves_books_already_in_place()
    {
        Book("books/소설/무협/기타/검.epub", "검");
        Book("books/소설/SF/기타/검.epub", "검");
        var all = await Read();
        Assert.Equal(MoveKind.Keep, Assert.Single(Move([.. all.Where(x => x.SubGenre == "SF")], "소설", "SF").Moves).Kind);
        var plan = Move([.. all.Where(x => x.SubGenre == "SF")], "소설", "무협");
        Assert.True(Assert.Single(plan.Moves).IsRenamed);
        Runner().Run(Runner().Create(plan, false, false), new RunControl(), null);
        Assert.Equal(["소설/무협/기타/검 [2].epub", "소설/무협/기타/검.epub"], Files());
    }

    [Fact]
    public async Task Root_is_the_target_folder_unless_the_shelf_is_somewhere_else()
    {
        Book("books/정리/소설/SF/기타/안.epub", "안");
        Book("books/밖.epub", "밖");
        _temp.Folder("other");
        var all = await Read();
        var (shelf, target) = (_temp.At("books"), _temp.At("books/정리"));
        List<ShelfBook> inside = [.. all.Where(x => x.Title == "안")];
        Assert.Equal(Path.GetFullPath(target), ShelfMove.FindRoot(shelf, target, inside));
        Assert.Equal(Path.GetFullPath(target), ShelfMove.FindRoot(_temp.At("books/정리/소설"), target, inside)); // 하위 폴더를 책장으로 열어도 그 안에 장르 폴더를 또 만들지 않는다.
        Assert.Null(ShelfMove.FindRoot(shelf, target, all));
        Assert.Equal(Path.GetFullPath(shelf), ShelfMove.FindRoot(shelf, _temp.At("other"), all));
        Assert.Equal(Path.GetFullPath(shelf), ShelfMove.FindRoot(shelf, "", all));
    }
}
