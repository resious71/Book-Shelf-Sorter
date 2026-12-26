using System.Text;
using System.Security.Cryptography;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>재분류(R4), 유사 중복(R64), 나눠서 실행(R31). 모두 임시 폴더에서 실제로 옮겨 본다.</summary>
public sealed class ReorganizeTests : IDisposable
{
    private const string Fantasy = "<dc:subject>판타지</dc:subject>", Physics = "<dc:subject>물리학</dc:subject>";
    private readonly TempFolder _temp = new();
    private readonly CorrectionStore _corrections;
    private readonly HashSet<string> _toDuplicates = new(StringComparer.OrdinalIgnoreCase);
    private AppSettings _settings = new();

    public ReorganizeTests()
    {
        _corrections = new CorrectionStore(_temp.At("data"));
        _temp.Folder("src");
        _temp.Folder("dst");
    }

    private bool _classifiedOnly;

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private WorkRunner Runner() => new(_temp.At("data"), new WorkOptions { Recycle = File.Delete });
    private RemainingStore Remaining() => new(_temp.At("data"));

    private string Epub(string path, string metadata = "", string body = "") => _temp.Write(path, SampleBooks.Epub(metadata, ("body.txt", path + body)));
    private static string By(string author) => $"<dc:creator>{author}</dc:creator>";

    private sealed record Outcome(MovePlan Plan, TargetLibrary Library, IReadOnlyList<ClassifiedBook> Books, IReadOnlyList<ScannedBook> Skipped)
    {
        public PlannedMove this[string name] => Plan.Moves.Single(x => x.File.FileName == name);
        public int Moving => Plan.Movable.Count();
    }

    private async Task<Outcome> Classify(ScanOptions options, string source, Func<ScannedBook, BookItem> make, Func<ScannedBook, bool>? include = null)
    {
        var scan = await new BookScanner(new MetadataService()).ScanAsync(options, null, null, Ct);
        var library = TargetLibrary.Read(_temp.At("dst"), null, Ct);
        if (source == _temp.At("dst")) library.Listed = scan.Books.Select(x => x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsIn(ScannedBook x) => x.IncludedByDefault && include?.Invoke(x) != false;
        var books = await new ClassificationService(_corrections, [new FileInfoStage()]).ClassifyAsync([.. scan.Books.Where(IsIn).Select(make)], _settings, null, Ct, library);
        List<ScannedBook> skipped = [.. scan.Books.Where(x => !IsIn(x))];
        return new Outcome(new MovePlanner(new ContentComparer()).Build(source, library, books, skipped, null, Ct, _toDuplicates, _classifiedOnly), library, books, skipped);
    }

    private Task<Outcome> Sort(Func<ScannedBook, bool>? include = null) =>
        Classify(new ScanOptions { Source = _temp.At("src") }, _temp.At("src"), x => new BookItem(x), include);

    private Task<Outcome> Reclassify(ReclassifyScope? scope = null)
    {
        var catalog = new GenreCatalog(_settings.Genres);
        return Classify(Reclassification.Options(_temp.At("dst"), scope ?? ReclassifyScope.All), _temp.At("dst"), x => Reclassification.MakeItem(x, _temp.At("dst"), catalog));
    }

    private WorkJob Run(MovePlan plan, bool copy = false, bool removeEmpty = false, RunControl? control = null)
    {
        var runner = Runner();
        return runner.Run(runner.Create(plan, copy, removeEmpty), control ?? new RunControl(), null);
    }

    private WorkJob UndoLast() => Runner().Undo(Runner().Journal.FindUndoable()!.Id, new RunControl(), null);

    /// <summary>먼저 옮길 책만 담은 계획. 화면과 같이, 옮기기 전에 목록 전체를 저장한다.</summary>
    private MovePlan Split(Outcome all)
    {
        Remaining().Save(new SimulationResult(_temp.At("src"), _temp.At("dst"), all.Books, all.Skipped, new Dictionary<string, string>()) { ToDuplicates = [.. _toDuplicates] });
        return new MovePlanner(new ContentComparer()).Build(_temp.At("src"), all.Library, all.Plan.FindSettled(_toDuplicates), [], null, Ct, _toDuplicates);
    }

    private List<string> Files(string folder) => [.. Directory.EnumerateFiles(_temp.At(folder), "*", SearchOption.AllDirectories)
        .Select(x => Path.GetRelativePath(_temp.At(folder), x).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private List<string> State() => [.. new[] { "src", "dst" }.SelectMany(x => new DirectoryInfo(_temp.At(x)).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        .Select(x => Path.GetRelativePath(_temp.Root, x.FullName) + (x is FileInfo ? $"|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x.FullName)))}|{File.GetLastWriteTimeUtc(x.FullName).Ticks}" : "")).Order(StringComparer.Ordinal)];

    // ── 재분류 (R4) ──

    /// <summary>잘못 놓인 책, 맞는 책, 미분류, 시리즈, 이름 충돌, 사용자가 만든 폴더가 섞인 서재.</summary>
    private void MakeShelf()
    {
        Epub("dst/과학/물리/용의 노래.epub", Fantasy);
        Epub("dst/소설/판타지/왕좌의 게임 1.epub", Fantasy);
        Epub("dst/미분류/왕좌의 게임 2.epub");
        Epub("dst/미분류/아무 정보 없음.epub");
        Epub("dst/소설/판타지/책.epub", Fantasy);
        Epub("dst/미분류/책.epub", Fantasy, "다른 내용");
        Epub("dst/역사/한국사/알 수 없는 책.epub");
        Epub("dst/소설/판타지/세계문학 모음/가.epub", Fantasy + By("김하나"));
        Epub("dst/소설/판타지/세계문학 모음/나.epub", Physics + By("이두리"));
        Epub("dst/소설/판타지/세계문학 모음/더 깊은 곳/다.epub", Fantasy + By("박세찌"));
        Epub("dst/소설/판타지/홀로 남은 시리즈/3권.epub");
        Epub("dst/내가 만든 폴더/정체불명.epub");
        Epub("dst/중복/용의 노래.epub", Fantasy);
        _temp.Write("dst/소설/판타지/메모.docx", [1, 2, 3]);
    }

    [Fact]
    public async Task Reclassifying_twice_moves_nothing_the_second_time_and_can_be_undone()
    {
        MakeShelf();
        var before = State();
        var first = await Reclassify();
        Assert.Equal(before, State()); // 분류만으로는 아무것도 바뀌지 않는다.
        Assert.Equal("미분류", Path.GetDirectoryName(first["아무 정보 없음.epub"].File.FullPath)!.Split('\\')[^1]);
        Assert.All(new[] { "아무 정보 없음.epub", "정체불명.epub" }, x => Assert.Equal(MoveKind.Keep, first[x].Kind));
        Assert.All(first.Plan.Moves.Where(x => x.Kind == MoveKind.Keep), x => Assert.Empty(x.Book!.ReviewReasons));

        var job = Run(first.Plan);
        Assert.Equal(
        [
            "내가 만든 폴더/정체불명.epub", "미분류/아무 정보 없음.epub",
            "소설/판타지/기타/세계문학 모음/가.epub", "소설/판타지/기타/세계문학 모음/나.epub", "소설/판타지/기타/세계문학 모음/더 깊은 곳/다.epub",
            "소설/판타지/기타/책 [2].epub", "소설/판타지/기타/책.epub", "소설/판타지/기타/홀로 남은 시리즈/3권.epub", "소설/판타지/메모.docx",
            "소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 1.epub", "소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 2.epub", "소설/판타지/정통 판타지/용의 노래.epub",
            "역사/한국사/기타/알 수 없는 책.epub", "중복/용의 노래.epub",
        ], Files("dst"));
        Assert.Equal(job.Total, job.Done);
        Assert.Equal(10, job.Total); // 그대로 둔 책은 작업 기록에 넣지 않는다.

        for (var i = 0; i < 2; i++) Assert.Equal(0, (await Reclassify()).Moving);

        UndoLast();
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Renamed_genres_move_to_the_new_folder_only_by_reclassifying()
    {
        Epub("dst/역사/한국사/알 수 없는 책.epub");
        Epub("dst/역사/한국사/고려사/고려사 1.epub");
        Epub("dst/역사/한국사/고려사/고려사 2.epub");
        Epub("dst/역사/기타/그 밖의 책.epub");
        Epub("dst/만화/기타/모르는 만화.epub");
        var before = State();
        _settings = _settings with
        {
            Genres = [.. _settings.Genres.Where(x => x.Name != "만화").Select(x => x.Name != "역사" ? x
                : new GenreDefinition("세계의 역사", [.. x.SubGenres.Select(s => s.Replace("한국사", "우리 역사"))]) { FormerNames = ["역사"], FormerSubGenres = new Dictionary<string, string> { ["한국사"] = "우리 역사" } })],
        };
        var first = await Reclassify();
        Assert.Equal(before, State());
        Assert.Equal(MoveKind.Keep, first["모르는 만화.epub"].Kind); // 지운 장르의 책은 근거가 없으면 그대로 둔다.
        Run(first.Plan);
        Assert.Equal(["만화/기타/모르는 만화.epub", "세계의 역사/기타/그 밖의 책.epub", "세계의 역사/우리 역사/고대·고려사/고려사/고려사 1.epub", "세계의 역사/우리 역사/고대·고려사/고려사/고려사 2.epub", "세계의 역사/우리 역사/기타/알 수 없는 책.epub"], Files("dst"));
        Assert.Equal(0, (await Reclassify()).Moving);
        UndoLast();
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Reclassifying_keeps_books_corrected_by_the_user()
    {
        Epub("src/책.epub", Fantasy);
        var item = (await Sort()).Books[0];
        _corrections.Save([(item.Group, item.Series)], "역사", "한국사");
        Run((await Sort()).Plan);
        Assert.Equal(["역사/한국사/기타/책.epub"], Files("dst"));
        Assert.Equal(MoveKind.Keep, (await Reclassify())["책.epub"].Kind);

        // 재분류 목록에서 고치면 그대로 옮기고, 그 뒤에도 유지한다.
        item = (await Reclassify()).Books[0];
        _corrections.Save([(item.Group, item.Series)], "과학", "물리");
        Run((await Reclassify()).Plan);
        Assert.Equal(["과학/물리/기타/책.epub"], Files("dst"));
        Assert.Equal(0, (await Reclassify()).Moving);
    }

    [Theory]
    [InlineData("미분류", "미분류만.epub")]
    [InlineData("과학", "과학에 있던.epub")]
    public async Task Only_the_chosen_scope_is_reclassified(string folder, string expected)
    {
        Epub("dst/미분류/미분류만.epub", Fantasy);
        Epub("dst/과학/물리/과학에 있던.epub", Fantasy);
        Epub("dst/중복/사본.epub", Fantasy);
        var result = await Reclassify(new ReclassifyScope(folder, folder));
        Assert.Equal(expected, Assert.Single(result.Plan.Moves).File.FileName);
        Run(result.Plan);
        Assert.Contains($"소설/판타지/기타/{expected}", Files("dst"));
        Assert.Equal(3, Files("dst").Count);
    }

    [Fact]
    public async Task Unclassified_volume_joins_the_series_already_on_the_shelf()
    {
        Epub("dst/소설/판타지/왕좌의 게임/왕좌의 게임 1.epub");
        Epub("dst/소설/판타지/왕좌의 게임/왕좌의 게임 2.epub");
        Epub("dst/미분류/왕좌의 게임 3.epub", Physics);
        Run((await Reclassify(ReclassifyScope.Unclassified)).Plan);
        Assert.Equal(3, Directory.GetFiles(_temp.At("dst/소설/판타지/왕좌의 게임")).Length);
        // 전체를 다시 분류하면 시리즈를 통째로 3단계 위치로 옮기고, 그 뒤에는 그대로 둔다.
        Assert.Equal(3, (await Reclassify()).Moving);
        Run((await Reclassify()).Plan);
        Assert.Equal(3, Directory.GetFiles(_temp.At("dst/소설/판타지/정통 판타지/왕좌의 게임")).Length);
        Assert.Equal(0, (await Reclassify()).Moving);
    }

    [Fact]
    public async Task Series_can_be_renamed_and_unbound_while_reclassifying()
    {
        Epub("dst/소설/판타지/왕좌/왕좌 1.epub", Fantasy);
        Epub("dst/소설/판타지/왕좌/왕좌 2.epub", Fantasy);
        _corrections.SaveSeries((await Reclassify()).Books[0].Group, "얼음과 불", isRename: true);
        Run((await Reclassify()).Plan, removeEmpty: true);
        Assert.Equal(["소설/판타지/정통 판타지/얼음과 불/왕좌 1.epub", "소설/판타지/정통 판타지/얼음과 불/왕좌 2.epub"], Files("dst"));
        Assert.False(Directory.Exists(_temp.At("dst/소설/판타지/왕좌")));
        Assert.Equal(0, (await Reclassify()).Moving);

        _corrections.SaveSeries((await Reclassify()).Books[0].Group, null, isRename: false);
        Run((await Reclassify()).Plan);
        Assert.Equal(["소설/판타지/정통 판타지/왕좌 1.epub", "소설/판타지/정통 판타지/왕좌 2.epub"], Files("dst"));
        Assert.Equal(0, (await Reclassify()).Moving);
        UndoLast();
        UndoLast();
        Assert.Equal(["소설/판타지/왕좌/왕좌 1.epub", "소설/판타지/왕좌/왕좌 2.epub"], Files("dst"));
    }

    [Fact]
    public async Task Conflicting_volumes_settle_on_one_genre()
    {
        for (var i = 1; i <= 4; i++) Epub($"dst/미분류/엇갈린 책 {i}.epub", i % 2 == 0 ? Fantasy : Physics);
        Run((await Reclassify()).Plan);
        for (var i = 0; i < 2; i++) Assert.Equal(0, (await Reclassify()).Moving);
        Assert.Single(Files("dst").Select(Path.GetDirectoryName).Distinct());
    }

    [Fact]
    public async Task Reclassify_plan_cannot_copy_and_overlapping_folders_stay_blocked()
    {
        Epub("dst/미분류/책.epub", Fantasy);
        var plan = (await Reclassify()).Plan;
        Assert.Throws<InvalidOperationException>(() => Runner().Create(plan, isCopy: true, removeEmptyFolders: false));
        Assert.Throws<IOException>(() => Runner().Create(plan with { Source = _temp.At("dst/미분류") }, false, false));
        Assert.Null(Runner().Journal.FindUnfinished());
    }

    [Fact]
    public void Missing_scope_is_explained()
    {
        Assert.Null(Reclassification.Check(_temp.At("dst"), ReclassifyScope.All));
        Assert.Contains("미분류", Reclassification.Check(_temp.At("dst"), ReclassifyScope.Unclassified));
        Assert.NotNull(Reclassification.Check("", ReclassifyScope.All));
        Assert.NotNull(Reclassification.Check(_temp.At("없음"), ReclassifyScope.All));
    }

    // ── 세부 장르 (R76) ──

    [Fact]
    public async Task New_books_stay_with_the_books_shelved_in_two_levels_until_reclassified()
    {
        Epub("dst/소설/판타지/왕좌/왕좌 1.epub", Fantasy);
        Epub("dst/소설/고전/데미안.epub");
        Epub("dst/소설/고전/서양고전/파우스트 1.epub");
        Epub("dst/소설/SF/기타/별 1.epub");
        Epub("src/왕좌 2.epub", Fantasy);
        _temp.Write("src/데미안.txt", System.Text.Encoding.UTF8.GetBytes(new string('가', 20_000)));
        Epub("src/파우스트 2.epub");
        Epub("src/별 2.epub");
        Epub("src/삼국지.epub", "<dc:subject>고전</dc:subject>");
        Run((await Sort()).Plan);
        Assert.Equal(new[]
        {
            "소설/SF/기타/별/별 1.epub", "소설/SF/기타/별/별 2.epub", "소설/고전/데미안.epub", "소설/고전/데미안.txt", "소설/고전/동양고전/삼국지.epub",
            "소설/고전/서양고전/파우스트/파우스트 1.epub", "소설/고전/서양고전/파우스트/파우스트 2.epub", "소설/판타지/왕좌/왕좌 1.epub", "소설/판타지/왕좌/왕좌 2.epub",
        }.Order(StringComparer.Ordinal), Files("dst"));
        Run((await Reclassify()).Plan);
        Assert.Contains("소설/고전/기타/데미안.txt", Files("dst"));
        Assert.Contains("소설/판타지/정통 판타지/왕좌/왕좌 1.epub", Files("dst"));
        Assert.Equal(0, (await Reclassify()).Moving);
    }

    [Fact]
    public async Task One_volume_does_not_change_the_detail_of_a_shelved_series()
    {
        Epub("dst/소설/판타지/정통 판타지/모험/모험 1.epub", "<dc:subject>현대판타지</dc:subject>");
        Epub("dst/소설/판타지/정통 판타지/모험/모험 2.epub", Fantasy);
        Epub("dst/소설/판타지/정통 판타지/모험/모험 3.epub");
        Assert.Equal(0, (await Reclassify()).Moving);
        Epub("dst/소설/판타지/정통 판타지/모험/모험 2.epub", "<dc:subject>현대판타지</dc:subject>");
        Run((await Reclassify()).Plan);
        Assert.Equal(3, Directory.GetFiles(_temp.At("dst/소설/판타지/현대 판타지/모험")).Length);
        Assert.Equal(0, (await Reclassify()).Moving);
    }

    // ── 유사 중복 (R64) ──

    [Fact]
    public async Task Similar_books_are_grouped_but_never_moved_to_duplicates_by_themselves()
    {
        Epub("src/a/코스모스.epub", Physics + By("칼 세이건"));
        Epub("src/b/코스모스 (1).epub", Physics + By("칼 세이건"), "개정판");
        _temp.Write("src/코스모스.pdf", SampleBooks.Pdf(2, "코스모스")); // 형식이 다름
        Epub("src/c/코스모스.epub", Physics + By("홍길동")); // 저자가 다름
        Epub("dst/소설/판타지/왕좌의 게임/왕좌의 게임 1.epub", Fantasy);
        Epub("src/왕좌의 게임 1.epub", Fantasy, "다른 판본");
        Epub("src/왕좌의 게임 2.epub", Fantasy);
        var same = Epub("src/같은 책.epub", Fantasy);
        _temp.Write("src/d/같은 책.epub", File.ReadAllBytes(same)); // 내용까지 같으면 유사 중복이 아니라 중복
        var plan = (await Sort()).Plan;
        Assert.Equal(2, plan.Similar.Count);
        Assert.Equal(["코스모스 (1).epub", "코스모스.epub"], plan.Similar.Single(x => x.Title.Contains("코스모스")).Books.Select(x => x.Book.FileName).Order(StringComparer.Ordinal));
        Assert.Contains(plan.Similar.Single(x => x.Title.Contains("왕좌")).Books, x => x.Shelf is not null);
        Assert.Single(plan.Moves, x => x.Kind == MoveKind.Duplicate);
    }

    [Fact]
    public async Task Chosen_similar_book_goes_to_duplicates_and_can_be_undone()
    {
        Epub("src/a/코스모스.epub", Physics);
        var other = Epub("src/b/코스모스.epub", Physics, "다른 판본");
        var before = State();
        _toDuplicates.Add(Path.GetFullPath(other));
        var plan = (await Sort()).Plan;
        Run(plan);
        Assert.Equal(["과학/물리/기타/코스모스.epub", "중복/코스모스.epub"], Files("dst"));
        UndoLast();
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Quantum_mechanics_is_not_filed_as_classical_mechanics()
    {
        Epub("src/양자역학의 세계.epub");
        Epub("src/열역학 입문.epub");
        var all = await Sort();
        Assert.Equal("양자·현대물리", GenreCatalog.DetailOf(all["양자역학의 세계.epub"].Book!.Classification.SubGenre));
        Assert.NotEqual("양자·현대물리", GenreCatalog.DetailOf(all["열역학 입문.epub"].Book!.Classification.SubGenre));
    }

    // ── 분류된 책만 정리 (R77) ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Classified_only_leaves_unknown_books_and_their_copies_in_the_source(bool copy)
    {
        Epub("src/가/용의 노래.epub", Fantasy);
        var known = Epub("src/나/별의 노래.epub", Fantasy);
        _temp.Write("src/다/별의 노래 사본.epub", File.ReadAllBytes(known));
        var unknown = Epub("src/라/아무 정보 없음.epub");
        _temp.Write("src/마/아무 정보 없음 사본.epub", File.ReadAllBytes(unknown));
        var before = State();

        _classifiedOnly = true;
        var all = await Sort();
        Assert.Equal(MoveKind.Left, all["아무 정보 없음.epub"].Kind);
        Assert.Equal(MoveKind.Left, all["아무 정보 없음 사본.epub"].Kind);
        Assert.Equal(MoveKind.Duplicate, all["별의 노래 사본.epub"].Kind);
        Assert.Equal(3, all.Moving);

        var job = Run(all.Plan, copy, removeEmpty: !copy);
        Assert.Equal(copy ? 2 : 3, job.Total); // 복사할 때는 중복을 처리하지 않는다.
        string[] moved = ["소설/판타지/기타/별의 노래.epub", "소설/판타지/정통 판타지/용의 노래.epub"];
        Assert.Equal(copy ? moved : [.. moved, "중복/별의 노래 사본.epub"], Files("dst"));
        Assert.Equal(copy ? 5 : 2, Files("src").Count);
        // 남긴 책의 폴더는 비지 않았으므로 지우지 않는다.
        Assert.Equal(copy ? ["가", "나", "다", "라", "마"] : ["라", "마"], Directory.GetDirectories(_temp.At("src")).Select(x => Path.GetFileName(x)).Order(StringComparer.Ordinal));

        UndoLast();
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Classified_only_can_leave_everything_and_split_run_still_works()
    {
        Epub("src/아무 정보 없음.epub");
        _classifiedOnly = true;
        Assert.Equal(0, (await Sort()).Moving);

        Epub("src/용의 노래.epub", Fantasy);
        Run(Split(await Sort()));
        Assert.Equal(["소설/판타지/정통 판타지/용의 노래.epub"], Files("dst"));
        Assert.Equal("아무 정보 없음.epub", Assert.Single(Remaining().Find()!.Books.Classified).Item.Book.FileName);
    }

    [Fact]
    public void Run_options_have_defaults_and_are_remembered()
    {
        var store = new SettingsStore(_temp.At("data"));
        Assert.True(store.Load() is { RemoveEmptyFolders: true, ClassifiedOnly: false });
        // 이 값이 없던 이전 설정도 새 기본값을 쓴다.
        _temp.Write("data/settings.json", "{\"Source\":\"\"}"u8.ToArray());
        Assert.True(store.Load() is { RemoveEmptyFolders: true, ClassifiedOnly: false });
        store.Save(store.Load() with { RemoveEmptyFolders = false, ClassifiedOnly = true });
        Assert.True(store.Load() is { RemoveEmptyFolders: false, ClassifiedOnly: true });
    }

    // ── 고른 책 삭제 (R82) ──

    [Fact]
    public async Task Only_chosen_and_unchanged_books_go_to_the_recycle_bin()
    {
        foreach (var name in new[] { "지울 책", "남길 책", "바뀐 책", "사라진 책", "열린 책" }) Epub($"src/{name}.epub", Fantasy);
        var books = (await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At("src") }, null, null, Ct)).Books;
        File.AppendAllText(_temp.At("src/바뀐 책.epub"), "더 적음");
        File.Delete(_temp.At("src/사라진 책.epub"));
        using var held = File.Open(_temp.At("src/열린 책.epub"), FileMode.Open, FileAccess.Read, FileShare.Read);
        List<string> gone = [];
        BookRemover Books(bool canRecycle) => new(new WorkOptions { CanRecycle = _ => canRecycle, RecycleOrAsk = x => { File.Delete(x); gone.Add(Path.GetFileName(x)); } });
        ScannedBook[] chosen = [.. books.Where(x => x.FileName != "남길 책.epub")];

        Assert.All(Books(canRecycle: false).Remove(chosen, null, Ct), x => Assert.Equal("휴지통이 없는 드라이브", x.Reason));
        Assert.Empty(gone);
        var results = Books(canRecycle: true).Remove(chosen, null, Ct).ToDictionary(x => x.Book.FileName, x => x.Reason);
        Assert.Equal(["지울 책.epub"], gone);
        Assert.Null(results["지울 책.epub"]);
        Assert.Equal(("그사이 바뀐 파일", "파일을 찾을 수 없음"), (results["바뀐 책.epub"], results["사라진 책.epub"]));
        Assert.NotNull(results["열린 책.epub"]);
        Assert.Equal(["남길 책.epub", "바뀐 책.epub", "열린 책.epub"], Files("src"));
    }

    // ── 중복 골라 삭제 (R78) ──

    private readonly List<string> _recycled = [];
    private DuplicateRemover Remover(bool canRecycle = true) => new(new ContentComparer(), new WorkOptions
    {
        CanRecycle = _ => canRecycle, RecycleOrAsk = x => { File.Delete(x); _recycled.Add(Path.GetFileName(x)); },
    });
    private TargetLibrary Shelf() => TargetLibrary.Read(_temp.At("dst"), null, Ct);

    [Fact]
    public async Task Only_chosen_duplicates_go_to_the_recycle_bin()
    {
        var bytes = File.ReadAllBytes(Epub("src/용의 노래.epub", Fantasy));
        _temp.Write("src/용의 노래 사본.epub", bytes);
        _temp.Write("src/용의 노래 사본 둘.epub", bytes);
        var shelved = File.ReadAllBytes(Epub("dst/과학/물리/빛.epub"));
        _temp.Write("dst/중복/빛.epub", shelved);
        Epub("dst/중복/짝 없는 책.epub");

        var found = Remover().Find((await Sort()).Plan, Shelf(), null, Ct);
        Assert.Equal(["빛.epub", "용의 노래 사본 둘.epub", "용의 노래 사본.epub"], found.Select(x => Path.GetFileName(x.Path)).Order(StringComparer.Ordinal));
        Assert.Empty(_recycled); // 찾기만 해서는 지우지 않는다.

        Assert.All(Remover().Remove([.. found.Where(x => !x.Path.Contains("둘"))], null, Ct), x => Assert.Null(x.Reason));
        Assert.Equal(["용의 노래 사본 둘.epub", "용의 노래.epub"], Files("src"));
        Assert.Equal(["과학/물리/빛.epub", "중복/짝 없는 책.epub"], Files("dst"));
    }

    [Fact]
    public void Duplicates_are_kept_when_anything_is_not_as_expected()
    {
        DuplicateFile Pair(string name, string keep, string body = "같은 내용")
        {
            var path = _temp.Write($"src/{name}", Encoding.UTF8.GetBytes(body));
            var info = new FileInfo(path);
            return new DuplicateFile(path, info.Length, info.LastWriteTimeUtc, keep);
        }
        var keep = _temp.Write("dst/남길 책.epub", "같은 내용"u8.ToArray());
        var changed = Pair("바뀜.epub", keep);
        File.WriteAllText(changed.Path, "나중에 바뀐 내용");
        var self = Pair("자신.epub", _temp.At("src/자신.epub"));
        var open = Pair("열림.epub", keep);
        using var held = File.Open(open.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        DuplicateFile[] files = [changed, self, open, Pair("짝 없음.epub", _temp.At("dst/없음.epub")), Pair("다름.epub", keep, "다른 내용")];

        Assert.All(Remover().Remove(files, null, Ct), x => Assert.NotNull(x.Reason));
        Assert.All(Remover(canRecycle: false).Remove([Pair("휴지통 없음.epub", keep)], null, Ct), x => Assert.Equal("휴지통이 없는 드라이브", x.Reason));
        Assert.Empty(_recycled);
        Assert.Equal(6, Files("src").Count);
    }

    [Fact]
    public void One_copy_always_remains_even_if_the_kept_book_is_also_chosen()
    {
        string[] paths = [.. new[] { "가", "나", "다" }.Select(x => _temp.Write($"src/{x}.epub", "같은 내용"u8.ToArray()))];
        var files = paths.Select((x, i) => new DuplicateFile(x, new FileInfo(x).Length, File.GetLastWriteTimeUtc(x), paths[(i + 1) % 3])).ToList();
        Remover().Remove(files, null, Ct);
        Assert.Equal(["다.epub"], Files("src"));
    }

    // ── 나눠서 실행 (R31) ──

    [Fact]
    public async Task Split_run_gathers_the_series_and_every_step_can_be_undone()
    {
        Epub("src/왕좌의 게임 1.epub", Fantasy);
        Epub("src/왕좌의 게임 2.epub", Fantasy);
        Epub("src/왕좌의 게임.epub", Fantasy); // 권수가 없어 확인 필요
        Epub("src/용의 노래.epub", Fantasy);
        Epub("src/아무 정보 없음.epub");
        var before = State();

        var all = await Sort();
        Assert.True(all["왕좌의 게임.epub"].Book!.NeedsReview);
        Run(Split(all));
        Assert.Equal(["소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 1.epub", "소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 2.epub", "소설/판타지/정통 판타지/용의 노래.epub"], Files("dst"));
        var middle = State();
        Assert.Equal(["아무 정보 없음.epub", "왕좌의 게임.epub"], Remaining().Find()!.Books.Classified.Select(x => x.Item.Book.FileName).Order(StringComparer.Ordinal));

        Run((await Sort()).Plan);
        Assert.Equal(3, Directory.GetFiles(_temp.At("dst/소설/판타지/정통 판타지/왕좌의 게임")).Length);
        Assert.Empty(Files("src"));
        Assert.Null(Remaining().Find());

        UndoLast();
        Assert.Equal(middle, State());
        UndoLast();
        Assert.Equal(before, State());
        Assert.Null(Runner().Journal.FindUndoable());
    }

    [Fact]
    public async Task Volume_shelved_alone_moves_into_the_series_folder_later()
    {
        Epub("src/왕좌의 게임 1.epub", Fantasy);
        Epub("src/왕좌의 게임 2.epub");
        // 1권만 분류해서 먼저 옮긴 경우
        Run((await Sort(x => x.FileName.Contains('1'))).Plan);
        Assert.Contains("소설/판타지/정통 판타지/왕좌의 게임 1.epub", Files("dst"));
        Run((await Sort()).Plan);
        Assert.Equal(["소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 1.epub", "소설/판타지/정통 판타지/왕좌의 게임/왕좌의 게임 2.epub"], Files("dst"));
        UndoLast();
        Assert.Equal(["소설/판타지/정통 판타지/왕좌의 게임 1.epub"], Files("dst"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remaining_list_follows_cancel_and_undo(bool copy)
    {
        Epub("src/가.epub", Fantasy);
        var original = Epub("src/나.epub", Fantasy);
        _temp.Write("src/나 사본.epub", File.ReadAllBytes(original));
        Epub("src/모름.epub");
        var plan = Split(await Sort());
        Assert.Equal(3, plan.Moves.Count);
        Assert.Equal(4, Remaining().Find()!.Count);

        var control = new RunControl();
        control.RequestStop(StopKind.Cancel);
        Run(plan, copy, control: control);
        Assert.Equal(copy ? 3 : 4, Remaining().Find()!.Count); // 복사할 때의 중복은 처리할 것이 없다.

        Run(plan, copy);
        Assert.Equal("모름.epub", Assert.Single(Remaining().Find()!.Books.Classified).Item.Book.FileName);
        UndoLast();
        Assert.Equal(copy ? 3 : 4, Remaining().Find()!.Count);
    }

    [Fact]
    public async Task Undecided_similar_books_and_copies_of_waiting_books_wait()
    {
        Epub("src/a/코스모스.epub", Physics);
        var other = Epub("src/b/코스모스.epub", Physics, "다른 판본");
        var unknown = Epub("src/모름.epub");
        _temp.Write("src/모름 사본.epub", File.ReadAllBytes(unknown));
        Assert.Empty((await Sort()).Plan.FindSettled(_toDuplicates));
        _toDuplicates.Add(Path.GetFullPath(other));
        Assert.Equal(2, (await Sort()).Plan.FindSettled(_toDuplicates).Count);
    }
}
