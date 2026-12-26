using System.Security.Cryptography;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

public sealed class PlanningTests : IDisposable
{
    private const string Fantasy = "<dc:subject>판타지</dc:subject>";
    private readonly TempFolder _temp = new();
    private readonly CorrectionStore _corrections;
    private readonly AppSettings _settings = new();

    public PlanningTests()
    {
        _corrections = new CorrectionStore(_temp.At("data"));
        _temp.Folder("src");
    }

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Epub(string path, string metadata = Fantasy, string body = "") => _temp.Write(path, SampleBooks.Epub(metadata, ("body.txt", path + body)));

    /// <summary>짧은 텍스트는 이북이 아닌 것으로 걸러지므로, 앞에 같은 본문을 붙여 충분히 길게 만든다.</summary>
    private string Text(string path, string text) => _temp.Write(path, Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("책의 본문입니다. ", 2000)) + text));

    private sealed record Outcome(MovePlan Plan, TargetLibrary Library, IReadOnlyList<ClassifiedBook> Books)
    {
        public PlannedMove this[string name] => Plan.Moves.Single(x => x.File.FileName == name);
        public ShelfNode Tree => ShelfTree.Build(Plan, Library);
    }

    private async Task<Outcome> Simulate(int? limit = null)
    {
        var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At("src"), Limit = limit }, null, null, Ct);
        var library = TargetLibrary.Read(_temp.At("dst"), null, Ct);
        var items = scan.Books.Where(x => x.IncludedByDefault).Select(x => new BookItem(x)).ToList();
        var books = await new ClassificationService(_corrections, [new FileInfoStage()]).ClassifyAsync(items, _settings, null, Ct, library);
        var plan = new MovePlanner(new ContentComparer()).Build(_temp.At("src"), library, books, [.. scan.Books.Where(x => !x.IncludedByDefault)], null, Ct);
        return new Outcome(plan, library, books);
    }

    /// <summary>파일과 폴더의 목록, 내용, 수정 시각.</summary>
    private List<string> State(string folder) => [.. Items(folder).Select(x => $"{x.FullName}|{x.LastWriteTimeUtc.Ticks}|{x.Attributes}|{(x is FileInfo f ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName))) : "")}")];

    /// <summary>폴더 목록이 주는 수정 시각은 늦게 갱신될 수 있어(NTFS), 하나씩 다시 읽는다.</summary>
    private List<FileSystemInfo> Items(string folder)
    {
        var items = new DirectoryInfo(_temp.At(folder)).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).OrderBy(x => x.FullName, StringComparer.Ordinal).ToList();
        items.ForEach(x => x.Refresh());
        return items;
    }

    // ── 쓰지 않음 (R43) ──

    [Fact]
    public async Task Simulation_changes_nothing_in_source_and_target()
    {
        Epub("src/왕좌의 게임 2.epub");
        Epub("src/하위/책.epub");
        Text("src/하위/a.txt", "같은 내용");
        Text("src/b.txt", "같은 내용");
        _temp.Write("src/빈 책.pdf", []);
        _temp.Write("src/문서.pdf", SampleBooks.Pdf(2, "제목"));
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        Epub("dst/소설/판타지/기타/책.epub", body: "다름");
        Text("dst/메모.docx", "이북이 아님");
        var (source, target) = (State("src"), State("dst"));
        var started = DateTime.UtcNow;

        var result = await Simulate();
        _ = result.Tree;
        PlanCsv.Write(new MemoryStream(), result.Plan);
        new SimulationStore(_temp.At("data")).Save(new SimulationResult(_temp.At("src"), _temp.At("dst"), result.Books, [], new Dictionary<string, string>()));
        foreach (var move in result.Plan.Moves) await CoverReader.ReadAsync(move.File, Ct);

        Assert.Contains(result.Plan.Moves, x => x.Kind == MoveKind.ShelfMove);
        Assert.Contains(result.Plan.Moves, x => x.IsRenamed);
        Assert.Contains(result.Plan.Moves, x => x.Kind == MoveKind.Duplicate);
        Assert.Equal(source, State("src"));
        Assert.Equal(target, State("dst"));
        Assert.All(Items("src").Concat(Items("dst")), x => Assert.True(x.LastWriteTimeUtc <= started, x.FullName));
    }

    [Fact]
    public async Task Missing_target_folder_is_not_created()
    {
        Epub("src/책.epub");
        var result = await Simulate();
        Assert.Equal("소설\\판타지\\기타\\책.epub", result["책.epub"].To);
        Assert.False(Directory.Exists(_temp.At("dst")));
    }

    // ── 기존 시리즈 (R21) ──

    [Fact]
    public async Task Shelved_first_volume_moves_into_the_new_series_folder()
    {
        Epub("src/왕좌의게임 02.epub", "");
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        var result = await Simulate();
        Assert.Equal((MoveKind.Shelve, "소설\\판타지\\왕좌의 게임\\왕좌의게임 02.epub"), (result["왕좌의게임 02.epub"].Kind, result["왕좌의게임 02.epub"].To));
        Assert.Equal((MoveKind.ShelfMove, "소설\\판타지\\왕좌의 게임\\왕좌의 게임 1.epub"), (result["왕좌의 게임 1.epub"].Kind, result["왕좌의 게임 1.epub"].To));
        Assert.True(result["왕좌의 게임 1.epub"].Book!.NeedsReview);
        Assert.Equal(MoveKind.ShelfMove, result.Plan.Moves[0].Kind); // 기존 책을 먼저 옮긴다.
    }

    [Theory]
    [InlineData("토지 3권.epub")]
    [InlineData("토지 1권.txt")] // 같은 권의 다른 형식
    public async Task New_book_goes_into_the_existing_series_folder(string file)
    {
        if (file.EndsWith("epub")) Epub("src/" + file, "<dc:subject>역사</dc:subject>");
        else Text("src/" + file, "본문");
        Epub("dst/소설/한국소설/토지 (박경리)/토지 1권.epub", "");
        var result = await Simulate();
        Assert.Equal("소설\\한국소설\\토지 (박경리)\\" + file, result[file].To);
        Assert.Single(result.Plan.Moves);
    }

    [Fact]
    public async Task Another_format_of_a_shelved_single_book_goes_beside_it()
    {
        Text("src/데미안.txt", "본문");
        Epub("dst/소설/고전/데미안.epub", "");
        var result = await Simulate();
        Assert.Equal("소설\\고전\\데미안.txt", Assert.Single(result.Plan.Moves).To);
        Assert.Equal((1, 0), (result.Tree.Books, result.Tree.Added)); // 한 권으로 센다(R19).
    }

    [Fact]
    public async Task Same_title_by_another_author_does_not_join_the_existing_series()
    {
        Epub("src/선택 2권.epub", Fantasy + "<dc:creator>이영희</dc:creator>");
        Epub("dst/소설/판타지/선택/선택 1권.epub", Fantasy + "<dc:creator>김철수</dc:creator>");
        var result = await Simulate();
        Assert.Equal("소설\\판타지\\기타\\선택 2권.epub", result["선택 2권.epub"].To);
        Assert.True(result["선택 2권.epub"].Book!.NeedsReview);
    }

    [Fact]
    public async Task Manual_genre_is_kept_and_the_other_location_is_reported()
    {
        Epub("src/토지 2권.epub");
        Epub("dst/소설/한국소설/토지/토지 1권.epub");
        var item = (await Simulate()).Books[0].Item;
        _corrections.Save([item], null, "소설", "역사소설");
        var result = (await Simulate())["토지 2권.epub"];
        Assert.Equal("소설\\역사소설\\기타\\토지\\토지 2권.epub", result.To);
        Assert.Contains(result.Book!.ReviewReasons, x => x.Contains("소설\\한국소설"));
    }

    // ── 중복과 이름 충돌 (R17, R25) ──

    [Fact]
    public async Task Existing_book_is_kept_and_the_new_copy_goes_to_duplicates()
    {
        Text("src/새 이름.txt", "완전히 같은 내용");
        Text("dst/미분류/원래 이름.txt", "완전히 같은 내용");
        var move = Assert.Single((await Simulate()).Plan.Moves);
        Assert.Equal((MoveKind.Duplicate, "중복\\새 이름.txt"), (move.Kind, move.To));
        Assert.Contains("원래 이름.txt", move.Note);
    }

    [Fact]
    public async Task Copy_number_is_treated_as_the_duplicate()
    {
        Text("src/가/데미안 (1).txt", "같은 내용");
        Text("src/나/데미안.txt", "같은 내용");
        var result = await Simulate();
        Assert.Equal(MoveKind.Duplicate, result["데미안 (1).txt"].Kind);
        Assert.Equal(MoveKind.Shelve, result["데미안.txt"].Kind);
    }

    [Fact]
    public async Task Same_size_with_a_difference_only_at_the_end_is_not_a_duplicate()
    {
        Text("src/가.txt", new string('x', 200_000) + "1");
        Text("src/나.txt", new string('x', 200_000) + "2");
        Text("src/다.txt", new string('x', 200_000) + "2");
        var result = await Simulate();
        Assert.Equal(["다.txt"], result.Plan.Moves.Where(x => x.Kind == MoveKind.Duplicate).Select(x => x.File.FileName));
    }

    [Fact]
    public async Task Same_name_with_other_content_gets_a_number()
    {
        Text("src/가/책.txt", "하나");
        Text("src/나/책.txt", "두 번째");
        Text("src/다/책.txt", "두 번째");
        Text("src/라/책.txt", "두 번째");
        Text("dst/미분류/책.txt", "이미 있던 책");
        Text("dst/미분류/책 [2].txt", "이미 있던 두 번째 책");
        var plan = (await Simulate()).Plan;
        Assert.Equal(["미분류\\책 [3].txt", "미분류\\책 [4].txt", "중복\\책 [2].txt", "중복\\책.txt"], plan.Moves.Select(x => x.To!).Order(StringComparer.Ordinal));
        Assert.Equal(plan.Moves.Count, plan.Moves.Select(x => x.To!.ToUpperInvariant()).Distinct().Count());
    }

    [Fact]
    public async Task File_in_place_of_a_folder_blocks_the_move()
    {
        Epub("src/책.epub");
        Text("dst/소설", "폴더가 아닌 파일");
        var move = (await Simulate())["책.epub"];
        Assert.Equal((MoveKind.Blocked, null), (move.Kind, move.To));
    }

    [Fact]
    public async Task Damaged_and_excluded_files_stay_with_a_reason()
    {
        _temp.Write("src/빈 책.pdf", []);
        Text("src/readme.txt", "안내");
        var plan = (await Simulate()).Plan;
        Assert.All(plan.Moves, x => Assert.Equal((MoveKind.Skipped, null), (x.Kind, x.To)));
        Assert.All(plan.Moves, x => Assert.False(string.IsNullOrEmpty(x.Note)));
    }

    // ── 공간과 범위 ──

    [Fact]
    public async Task Same_drive_needs_no_extra_space()
    {
        Epub("src/책.epub");
        var space = (await Simulate()).Plan.Space;
        Assert.Equal(0, space.Required);
        Assert.True(space.Available > 0);
        Assert.False(new SpaceCheck(10, 9).IsEnough);
        Assert.False(DiskSpace.IsSameVolume(_temp.Root, @"\\localhost-없음\share"));
    }

    [Fact]
    public async Task Limit_reads_only_the_first_files()
    {
        for (var i = 0; i < 5; i++) Text($"src/책{i}.txt", $"내용 {i}");
        Assert.Equal(2, (await Simulate(limit: 2)).Plan.Moves.Count);
    }

    // ── 폴더 트리 ──

    [Fact]
    public async Task Tree_shows_the_result_including_existing_books()
    {
        Epub("src/왕좌의 게임 2.epub");
        Text("src/모름.txt", "x");
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        Epub("dst/소설/판타지/다른 책.epub");
        var tree = (await Simulate()).Tree;
        Assert.Equal((4, 2), (tree.Books, tree.Added));
        Assert.Equal(["소설", "미분류"], tree.Children.Select(x => x.Name));
        var series = Assert.Single(tree.Children[0].Children[0].Children);
        Assert.Equal(("소설\\판타지\\왕좌의 게임", 2, 1), (series.Path, series.Books, series.Added));
    }

    // ── 시리즈 묶기, 풀기, 이름 변경 (R23) ──

    [Fact]
    public async Task Series_can_be_bound_unbound_and_cleared()
    {
        Text("src/미움받을 용기.txt", "1");
        Text("src/미움받을 용기 2.txt", "22");
        var before = await Simulate();
        Assert.All(before.Books, x => Assert.True(x.Series is null && x.NeedsReview));

        _corrections.SaveSeries([.. before.Books.Select(x => x.Item)], "미움받을 용기", isRename: false);
        _corrections.Save(before.Books[0].Group, null, "인문", "심리");
        var bound = await Simulate();
        Assert.All(bound.Books, x => Assert.Equal("인문\\심리\\기타\\미움받을 용기", x.Folder));
        Assert.All(bound.Books, x => Assert.False(x.NeedsReview));

        _corrections.SaveSeries([.. bound.Books.Select(x => x.Item)], null, isRename: false);
        var free = await Simulate();
        Assert.All(free.Books, x => Assert.True(x.Series is null && !x.NeedsReview));

        _corrections.Remove([.. free.Books.Select(x => x.Item)]);
        Assert.All((await Simulate()).Books, x => Assert.True(x.NeedsReview && !x.SeriesEdited));
    }

    [Fact]
    public async Task Renamed_series_also_takes_later_volumes()
    {
        Epub("src/왕좌의 게임 1.epub");
        Epub("src/왕좌의 게임 2.epub");
        _corrections.SaveSeries([.. (await Simulate()).Books.Select(x => x.Item)], "얼음과 불의 노래: 1부", isRename: true);
        Epub("src/왕좌의 게임 3.epub");
        var result = await Simulate();
        Assert.All(result.Books, x => Assert.Equal("소설\\판타지\\정통 판타지\\얼음과 불의 노래 1부", x.Folder));
    }

    [Fact]
    public async Task One_book_can_be_added_to_or_taken_out_of_a_series()
    {
        Epub("src/왕좌의 게임 1.epub");
        Epub("src/왕좌의 게임 2.epub");
        Epub("src/세븐킹덤의 기사.epub");
        Epub("src/왕좌의 게임 3.epub");
        var books = (await Simulate()).Books.ToDictionary(x => x.Item.Book.FileName, x => x.Item);
        _corrections.SaveSeries([books["세븐킹덤의 기사.epub"]], "왕좌의 게임", isRename: false);
        _corrections.SaveSeries([books["왕좌의 게임 3.epub"]], null, isRename: false);
        var result = await Simulate();
        Assert.Equal("소설\\판타지\\정통 판타지\\왕좌의 게임\\세븐킹덤의 기사.epub", result["세븐킹덤의 기사.epub"].To);
        Assert.Equal("소설\\판타지\\정통 판타지\\왕좌의 게임\\왕좌의 게임 1.epub", result["왕좌의 게임 1.epub"].To);
        Assert.Equal("소설\\판타지\\정통 판타지\\왕좌의 게임 3.epub", result["왕좌의 게임 3.epub"].To);
    }

    [Fact]
    public async Task Taking_a_book_out_leaves_the_shelved_volume_in_place()
    {
        Epub("src/왕좌의 게임 2.epub");
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        _corrections.SaveSeries([(await Simulate()).Books[0].Item], null, isRename: false);
        Assert.Equal("소설\\판타지\\정통 판타지\\왕좌의 게임 2.epub", Assert.Single((await Simulate()).Plan.Moves).To);
    }

    [Fact]
    public async Task Series_edit_follows_a_moved_file()
    {
        var path = Epub("src/가나다.epub");
        Epub("src/라마바.epub");
        _corrections.SaveSeries([.. (await Simulate()).Books.Select(x => x.Item)], "묶음", isRename: false);
        _corrections.FillHashes(Ct);
        Directory.CreateDirectory(_temp.At("src/새 폴더"));
        File.Move(path, _temp.At("src/새 폴더/이름 바꿈.epub"));
        Assert.All((await Simulate()).Books, x => Assert.Equal("묶음", x.Series));
    }

    // ── 저장과 내보내기 (R48, R49) ──

    [Fact]
    public async Task Saved_result_makes_the_same_plan_without_classifying()
    {
        Epub("src/왕좌의 게임 2.epub", Fantasy + "<dc:title>왕좌의 게임 2</dc:title><dc:creator>마틴</dc:creator>");
        Text("src/가.txt", "같음");
        Text("src/나.txt", "같음");
        _temp.Write("src/빈 책.pdf", []);
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        var result = await Simulate();
        var store = new SimulationStore(_temp.At("data"));
        var skipped = result.Plan.Moves.Where(x => x.Kind == MoveKind.Skipped).Select(x => x.File).ToList();
        var id = store.Save(new SimulationResult(_temp.At("src"), _temp.At("dst"), result.Books, skipped, new Dictionary<string, string> { ["k"] = "v" }));

        var entry = Assert.Single(store.List());
        Assert.Equal((id, _temp.At("src"), 3), (entry.Id, entry.Source, entry.Books));
        var loaded = store.Load(id)!;
        Assert.Equal("v", loaded.Hashes["k"]);
        var plan = new MovePlanner(new ContentComparer()).Build(loaded.Source, TargetLibrary.Read(loaded.Target, null, Ct), loaded.Classified, loaded.Skipped, null, Ct);
        Assert.Equal(result.Plan.Moves.Select(x => (x.File.FullPath, x.Kind, x.To, x.Note)), plan.Moves.Select(x => (x.File.FullPath, x.Kind, x.To, x.Note)));
        Assert.Equal("마틴", loaded.Classified.Single(x => x.Series is not null).Item.Authors[0]);

        store.Delete(id);
        Assert.Empty(store.List());
        Assert.Null(store.Load(id));
    }

    [Fact]
    public async Task Changed_files_are_found()
    {
        Text("src/그대로.txt", "1");
        var changed = Text("src/바뀜.txt", "2");
        var gone = Text("src/사라짐.txt", "3");
        var files = (await Simulate()).Plan.Moves.Select(x => x.File).ToList();
        File.AppendAllText(changed, "추가");
        File.Delete(gone);
        Assert.Equal(["바뀜.txt", "사라짐.txt"], MovePlan.FindChanged(files, Ct).Select(x => x.FileName).Order());
    }

    [Fact]
    public async Task Csv_has_a_bom_and_does_not_run_formulas()
    {
        Text("src/=1+1.txt", "수식처럼 보이는 이름");
        Epub("src/쉼표, 따옴표.epub", Fantasy + "<dc:title>쉼표, \"따옴표\"</dc:title>");
        using var stream = new MemoryStream();
        PlanCsv.Write(stream, (await Simulate()).Plan);
        var bytes = stream.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.NotEqual(0xEF, bytes[3]);
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("처리,파일명,현재 위치,이동할 위치,", text);
        Assert.Contains("\"쉼표, \"\"따옴표\"\"\"", text);
        Assert.Contains("'=1+1.txt", text);
        Assert.DoesNotContain(",=1+1.txt", text);
    }

    // ── 표지 (R61) ──

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private Task<byte[]?> Cover(string name, byte[] content) => CoverReader.ReadAsync(new ScannedBook
    {
        FullPath = _temp.Write(name, content), Extension = Path.GetExtension(name), Size = content.Length, LastWriteTimeUtc = default, Status = BookStatus.Ready,
    }, Ct);

    private static byte[] ZipOf(params (string Name, byte[] Data)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (name, data) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        return buffer.ToArray();
    }

    [Theory]
    [InlineData("<meta name=\"cover\" content=\"c\"/>", "")]
    [InlineData("", " properties=\"cover-image\"")]
    public async Task Epub_cover_is_read(string meta, string properties)
    {
        var version = meta.Length > 0 ? "2.0" : "3.0";
        var epub = ZipOf(("mimetype", "application/epub+zip"u8.ToArray()),
            ("META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""u8.ToArray()),
            ("OEBPS/content.opf", Encoding.UTF8.GetBytes($"""<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="{version}" unique-identifier="i"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="i">1</dc:identifier><dc:title>책</dc:title><dc:language>ko</dc:language>{meta}</metadata><manifest><item id="c" href="cover.png" media-type="image/png"{properties}/><item id="t" href="t.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="t"/></spine></package>""")),
            ("OEBPS/t.xhtml", "<html/>"u8.ToArray()), ("OEBPS/cover.png", Png));
        Assert.Equal(Png, await Cover("책.epub", epub));
    }

    [Fact]
    public async Task Comic_cover_is_the_first_image_in_number_order() =>
        Assert.Equal(Png, await Cover("만화.cbz", ZipOf(("10.png", [1, 2]), ("2.png", Png), ("a.xml", [3]))));

    [Fact]
    public async Task Fb2_cover_is_read() => Assert.Equal(Png, await Cover("책.fb2", Encoding.UTF8.GetBytes(
        $"""<FictionBook xmlns:l="http://www.w3.org/1999/xlink"><description><title-info><coverpage><image l:href="#c.png"/></coverpage></title-info></description><body/><binary id="x">AAAA</binary><binary id="c.png">{Convert.ToBase64String(Png)}</binary></FictionBook>""")));

    [Fact]
    public async Task Pdf_cover_is_the_first_page()
    {
        var image = await Cover("책.pdf", SampleBooks.Pdf(2, "제목"));
        Assert.True(image?.Length > 100);
    }

    [Theory]
    [InlineData("책.epub")]
    [InlineData("책.mobi")]
    [InlineData("책.pdf")]
    [InlineData("책.txt")]
    public async Task Unreadable_cover_is_missing(string name) => Assert.Null(await Cover(name, [1, 2, 3, 4]));

    // ── 많은 책 (R39) ──

    [Fact]
    public async Task Ten_thousand_books_are_planned_quickly()
    {
        var books = Enumerable.Range(0, 10_000).Select(i => new BookItem(new ScannedBook
        {
            FullPath = $"D:\\없는 폴더\\{i % 100}\\시리즈{i / 5} {i % 5 + 1}권.epub", Extension = ".epub", Size = 1000 + i, LastWriteTimeUtc = default,
            Status = BookStatus.Ready, Metadata = new BookMetadata { Subjects = ["판타지"] },
        })).ToList();
        var library = TargetLibrary.Read(_temp.At("dst"), null, Ct);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await new ClassificationService(_corrections, [new FileInfoStage()]).ClassifyAsync(books, _settings, null, Ct, library);
        var plan = new MovePlanner(new ContentComparer()).Build("D:\\없는 폴더", library, result, [], null, Ct);
        Assert.Equal(10_000, ShelfTree.Build(plan, library).Books);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
    }
}
