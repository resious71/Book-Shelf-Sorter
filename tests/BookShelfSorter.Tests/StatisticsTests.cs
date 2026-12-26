using System.Diagnostics;
using System.Globalization;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>통계(R50~R54), 서재 현황과 검색(R52, R68), 빠진 권(R66).</summary>
public sealed class StatisticsTests : IDisposable
{
    private const string Fantasy = "<dc:subject>판타지</dc:subject>", Physics = "<dc:subject>물리학</dc:subject>";
    private readonly TempFolder _temp = new();
    private readonly CorrectionStore _corrections;
    private readonly AppSettings _settings = new();

    public StatisticsTests()
    {
        _corrections = new CorrectionStore(_temp.At("data"));
        _temp.Folder("src");
        _temp.Folder("dst");
    }

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Source => _temp.At("src");
    private string Target => _temp.At("dst");
    private LibraryStore Store() => new(_temp.At("data"));
    private string Epub(string path, string metadata = "", string? body = null) => Path.GetFullPath(_temp.Write(path, SampleBooks.Epub(metadata, ("body.txt", body ?? path))));

    private async Task<MovePlan> Plan()
    {
        var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = Source }, null, null, Ct);
        var library = TargetLibrary.Read(Target, null, Ct);
        var books = await new ClassificationService(_corrections, [new FileInfoStage()]).ClassifyAsync([.. scan.Books.Where(x => x.IncludedByDefault).Select(x => new BookItem(x))], _settings, null, Ct, library);
        return new MovePlanner(new ContentComparer()).Build(Source, library, books, [.. scan.Books.Where(x => !x.IncludedByDefault)], null, Ct);
    }

    private void AddBooks()
    {
        Epub("src/왕좌의 게임 1.epub", Fantasy);
        Epub("src/왕좌의 게임 2.epub", Fantasy);
        _temp.Write("src/왕좌의 게임 2.pdf", SampleBooks.Pdf(60));
        Epub("src/코스모스.epub", Physics, "같음");
        Epub("src/사본/코스모스.epub", Physics, "같음");
        Epub("src/알 수 없는 책.epub");
        _temp.Write("src/빈 책.epub", []);
    }

    private static List<string[]> Csv(StatReport report)
    {
        using var stream = new MemoryStream();
        report.WriteCsv(stream);
        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), stream.ToArray()[..3]);
        return [.. Encoding.UTF8.GetString(stream.ToArray()[3..]).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => x.Trim('\r').Split(','))];
    }

    /// <summary>표의 숫자가 책 목록, CSV와 같은지 모든 줄에서 확인한다. 차트는 표의 줄을 그대로 그린다.</summary>
    private static void AssertConsistent(StatReport report)
    {
        var csv = Csv(report);
        var rows = report.Tables.SelectMany(t => t.Rows.Select(r => (Table: t, Row: r))).ToList();
        Assert.Equal(rows.Count, csv.Count);
        foreach (var ((table, row), line) in rows.Zip(csv))
        {
            Assert.Equal([table.Name, row.Name], line[1..3]);
            Assert.Equal(row.Items.Select(x => x.Key).Distinct().Count(), row.Books);
            Assert.Equal((row.Books, row.Items.Count, row.Items.Sum(x => x.File.Size)), (int.Parse(line[3]), int.Parse(line[4]), long.Parse(line[6])));
            Assert.Equal(row.Expected?.ToString(CultureInfo.InvariantCulture) ?? "", line[7]);
        }
    }

    private static Dictionary<string, int> Books(StatTable table) => table.Rows.ToDictionary(x => x.Name, x => x.Books);

    [Fact]
    public async Task Simulation_numbers_agree_everywhere()
    {
        AddBooks();
        var plan = await Plan();
        var report = SimulationStats.Build(plan);
        AssertConsistent(report);

        var summary = Books(report["요약"]);
        Assert.Equal(new Dictionary<string, int> { ["전체"] = 6, ["장르 폴더로 정리"] = 3, ["미분류"] = 1, ["중복"] = 1, ["제외"] = 1, ["확인 필요"] = summary["확인 필요"] }, summary);
        Assert.Equal(7, report["요약"].Rows[0].Files);
        Assert.Equal(plan.Moves.Sum(x => x.File.Size), report["요약"].Rows[0].Size);
        // 화면 위쪽의 요약과도 같다.
        Assert.Equal(plan.CountBooks(x => x.Kind == MoveKind.Shelve), summary["장르 폴더로 정리"] + summary["미분류"]);
        foreach (var name in new[] { "장르", "서브 장르", "분류 방법", "신뢰도" })
        {
            Assert.Equal(4, report[name].Rows.Sum(x => x.Books));
            Assert.Equal(1, report[name].Rows.Sum(x => x.Share), 6);
            Assert.Equal("미분류", report[name].Rows[^1].Name);
        }
        Assert.Equal(new Dictionary<string, int> { ["EPUB"] = 6, ["PDF"] = 1 }, Books(report["형식"]));
        var series = Assert.Single(report["시리즈"].Rows);
        Assert.Equal(("왕좌의 게임", 2, 3), (series.Name, series.Books, series.Files));
        Assert.Single(SimulationStats.SeriesGroups(plan));
    }

    [Fact]
    public async Task Correcting_a_genre_changes_the_statistics()
    {
        AddBooks();
        var plan = await Plan();
        Assert.Equal(1, Books(SimulationStats.Build(plan)["장르"])["미분류"]);
        var unknown = plan.Moves.Single(x => x.File.FileName == "알 수 없는 책.epub").Book!;
        _corrections.Save([(unknown.Group, null)], "역사", "한국사");
        var report = SimulationStats.Build(await Plan());
        Assert.False(Books(report["장르"]).ContainsKey("미분류"));
        Assert.Equal(1, Books(report["장르"])["역사"]);
        Assert.Equal(1, Books(report["분류 방법"])["직접 수정"]);
    }

    [Fact]
    public async Task Work_statistics_compare_the_plan_with_the_result()
    {
        AddBooks();
        var plan = await Plan();
        var expected = SimulationStats.Build(plan);
        File.AppendAllText(_temp.At("src/왕좌의 게임 1.epub"), "바뀜"); // 계획한 뒤에 바뀐 파일은 건너뛴다.
        var runner = new WorkRunner(_temp.At("data"), new WorkOptions { Recycle = File.Delete });
        WorkJob job;
        using (new FileStream(_temp.At("src/알 수 없는 책.epub"), FileMode.Open, FileAccess.Read, FileShare.Read)) // 다른 프로그램이 쓰는 중
            job = runner.Run(runner.Create(plan, false, false), new RunControl(), null);
        var items = runner.Journal.Items(job.Id);
        var report = WorkStats.Build(job, items);
        AssertConsistent(report);

        var results = report["예상과 실제"].Rows.ToDictionary(x => x.Name);
        Assert.Equal((3, 2), (results["성공"].Expected, results["성공"].Books));
        Assert.Equal((1, 0), (results["미분류"].Expected, results["미분류"].Books));
        Assert.Equal((0, 1), (results["실패"].Expected, results["실패"].Books));
        Assert.Equal((1, 2), (results["건너뜀"].Expected, results["건너뜀"].Books));
        Assert.Equal((1, 1), (results["중복"].Expected, results["중복"].Books));
        // 예상은 시뮬레이션과, 실제는 결과 화면과 같다.
        Assert.Equal(expected["요약"].Rows.Single(x => x.Name == "장르 폴더로 정리").Books, results["성공"].Expected);
        foreach (var (kind, books, files) in WorkResults.Count(job, items)) Assert.Equal((books, files), (results[WorkResults.Label(kind)].Books, results[WorkResults.Label(kind)].Files));
        foreach (var genre in report["장르별 예상과 실제"].Rows) Assert.Equal(Books(expected["장르"])[genre.Name], genre.Expected);

        var causes = Books(report["실패 원인"]);
        Assert.Equal(1, causes["그사이 바뀐 파일"]);
        Assert.Equal(1, causes["다른 프로그램에서 사용 중"]);
        Assert.Equal(2, causes.Count);
        Assert.True(WorkStats.Duration(job) >= TimeSpan.Zero);

        var undone = runner.Undo(job.Id, new RunControl(), null);
        var after = WorkStats.Build(undone, runner.Journal.Items(job.Id));
        AssertConsistent(after);
        Assert.Equal(3, after["예상과 실제"].Rows.Single(x => x.Name == "되돌림").Books);
        Assert.All(after["장르별 예상과 실제"].Rows, x => Assert.Equal(0, x.Books));
    }

    [Fact]
    public async Task Library_reads_only_what_changed()
    {
        var first = Epub("dst/소설/판타지/용의 노래.epub", "<dc:title>용의 노래</dc:title><dc:creator>김하나</dc:creator>");
        Epub("dst/과학/물리/코스모스.epub");
        Epub("dst/미분류/모름.epub");
        var before = Directory.GetFiles(Target, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.GetLastWriteTimeUtc);
        Assert.Equal((3, 0), await Refresh());
        Assert.Equal((0, 0), await Refresh());
        Assert.Equal(before, Directory.GetFiles(Target, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.GetLastWriteTimeUtc));
        var loaded = Store().Load(Target);
        Assert.NotNull(loaded.CheckedAt);
        Assert.Equal(["김하나"], loaded.Books.Single(x => Path.GetFullPath(x.FullPath) == first).Metadata.Authors);

        Epub("dst/소설/판타지/용의 노래.epub", "<dc:title>용의 노래</dc:title><dc:creator>이두리</dc:creator>", "더 긴 새 내용입니다");
        File.Move(_temp.At("dst/미분류/모름.epub"), _temp.At("dst/과학/물리/모름.epub"));
        Assert.Equal((2, 1), await Refresh());
        loaded = Store().Load(Target);
        Assert.Equal(3, loaded.Books.Count);
        Assert.Equal(["이두리"], loaded.Books.Single(x => x.FileName == "용의 노래.epub").Metadata.Authors);

        // 대상 폴더가 사라지면(드라이브 분리) 저장한 현황을 지우지 않는다.
        Directory.Move(Target, _temp.At("away"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Store().RefreshAsync(Target, null, Ct));
        Assert.Equal(3, Store().Load(Target).Books.Count);
        Assert.Empty(Store().Load(_temp.At("other")).Books);

        async Task<(int, int)> Refresh() => await Store().RefreshAsync(Target, null, Ct) is var x ? (x.Read, x.Removed) : default;
    }

    [Fact]
    public async Task Library_statistics_match_the_shelf_tree()
    {
        AddBooks();
        var runner = new WorkRunner(_temp.At("data"));
        runner.Run(runner.Create(await Plan(), false, false), new RunControl(), null);
        Epub("dst/소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 5.epub");
        Epub("dst/내 폴더/메모.epub");
        await Store().RefreshAsync(Target, null, Ct);
        var report = LibraryStats.Build(Store().Load(Target), _settings.Genres);
        AssertConsistent(report);
        Assert.Equal(new Dictionary<string, int> { ["전체"] = 7, ["장르 폴더"] = 4, ["미분류"] = 1, ["중복"] = 1, ["그 밖의 폴더"] = 1 }, Books(report["요약"]));
        var tree = ShelfTree.Build(new MovePlan(Source, Target, [], new SpaceCheck(0, null)), TargetLibrary.Read(Target, null, Ct));
        Assert.Equal(tree.Books, report["요약"].Rows[0].Books);
        foreach (var genre in report["장르"].Rows) Assert.Equal(tree.Children.Single(x => x.Name == genre.Name).Books, genre.Books);
        Assert.Equal("3-4권", Assert.Single(report["시리즈"].Rows).Missing);

        string[] Find(string search) => [.. report.Books.Where(x => x.Search.Matches(search)).Select(x => x.FileName).Order()];
        Assert.Equal(4, Find("왕좌의게임").Length); // 띄어쓰기가 달라도 찾는다.
        Assert.Equal(["왕좌의 게임 2.pdf"], Find("왕좌 pdf"));
        Assert.Equal(["코스모스.epub"], Find("과학 물리"));
        Assert.Empty(Find("세상에 없는 책"));
    }

    [Theory]
    [InlineData("3권", "묵향 1권", "묵향 2권", "묵향 4권")]
    [InlineData("2권, 5-7권", "묵향 1권", "묵향 3권", "묵향 4권", "묵향 8권")]
    [InlineData("", "묵향 1-10(완결)")]
    [InlineData("", "묵향 1-10(완결)", "묵향 11권", "묵향 12권")]
    [InlineData("11권", "묵향 1-10(완결)", "묵향 12권")]
    [InlineData("4권", "묵향 1~3권", "묵향 5-8권", "묵향 9권")]
    [InlineData("", "묵향 상", "묵향 하")]
    [InlineData("", "묵향 (상)", "묵향 (중)", "묵향 (하)")]
    [InlineData("", "묵향 하", "묵향 상권")]
    [InlineData("", "묵향 1권", "묵향 2권", "묵향 외전")]
    [InlineData("", "묵향 1권", "묵향 2권", "묵향 외전 4")]
    [InlineData("", "묵향 1권", "묵향 2권", "묵향 외전 1", "묵향 외전 3")]
    [InlineData("", "묵향 1-100화", "묵향 101-200화 완", "묵향 외전 1-20")]
    [InlineData("", "묵향 3권", "묵향 4권")] // 앞 권은 중간이 아니다.
    [InlineData("", "묵향 7권")]
    [InlineData("", "묵향 1권", "묵향 1.5권", "묵향 2권")]
    [InlineData("1부 2권", "묵향 1부 1권", "묵향 1부 3권", "묵향 2부 1권", "묵향 2부 2권")]
    [InlineData("2부", "묵향 1부 1권", "묵향 3부 1권")]
    [InlineData("", "묵향 1권", "묵향 2부 2권", "묵향 3권")]
    [InlineData("", "묵향", "묵향 1권", "묵향 2권")]
    public void Finds_only_volumes_missing_in_the_middle(string expected, params string[] names) =>
        Assert.Equal(expected, MissingVolumes.Describe(names.Select(x => Shelved(x))));

    [Fact]
    public void Collection_with_only_the_first_volume_in_metadata_is_not_missing_volumes()
    {
        var all = Shelved("묵향 1-10(완결)", new BookMetadata { Series = "묵향", SeriesIndex = "1" });
        Assert.Equal("", MissingVolumes.Describe([all, Shelved("묵향 11권")]));
        var inner = Shelved("묵향 합본", new BookMetadata { Title = "묵향 1-10", Series = "묵향", SeriesIndex = "1" });
        Assert.Equal("", MissingVolumes.Describe([inner, Shelved("묵향 11권")]));
        Assert.Equal("", MissingVolumes.Describe([Shelved("묵향 1권"), Shelved("기념판", new BookMetadata { Series = "묵향", SeriesIndex = "2024" })]));
    }

    private static BookItem Shelved(string name, BookMetadata? metadata = null) =>
        new(new ScannedBook { FullPath = $@"C:\책\소설\무협\묵향\{name}.epub", Extension = ".epub", Size = 1, LastWriteTimeUtc = default, Status = BookStatus.Ready, Metadata = metadata ?? BookMetadata.Empty },
            new ShelfLocation("소설", "무협", "묵향"));

    [Fact]
    public void Ten_thousand_books_are_searched_within_a_second()
    {
        var files = Enumerable.Range(0, 10_000).Select(i => new ScannedBook
        {
            FullPath = $@"C:\서재\소설\판타지\이야기 {i / 5}\이야기 {i / 5} {i % 5 + 1}권.epub", Extension = ".epub", Size = i, LastWriteTimeUtc = default, Status = BookStatus.Ready,
            Metadata = new BookMetadata { Title = $"이야기 {i / 5} {i % 5 + 1}권", Authors = [$"저자{i / 5}"] },
        }).ToList();
        var books = LibraryStats.Build(new LibrarySnapshot(@"C:\서재", null, files), _settings.Genres).Books;
        var clock = Stopwatch.StartNew();
        foreach (var search in new[] { "이야기1234", "저자77", "없는말" }) // 처음 검색도 포함한다.
        {
            clock.Restart();
            var query = new TextSearch.Query(search);
            var found = books.Count(x => x.Search.Matches(query));
            Assert.True(clock.ElapsedMilliseconds < 1000, $"{search}: {clock.ElapsedMilliseconds}ms");
            Assert.Equal(search == "없는말", found == 0);
        }
    }
}
