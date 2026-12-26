using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

public sealed class ClassificationTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly CorrectionStore _store;

    public ClassificationTests() => _store = new CorrectionStore(_temp.At("data"));

    public void Dispose() => _temp.Dispose();

    private static BookItem Book(string file, BookMetadata? metadata = null) => new(new ScannedBook
    {
        FullPath = "D:\\없는 폴더\\" + file, Extension = Path.GetExtension(file).ToLowerInvariant(), Size = file.Length + 1000,
        LastWriteTimeUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = BookStatus.Ready, Metadata = metadata ?? BookMetadata.Empty,
    });

    private static BookItem Tagged(string file, params string[] subjects) => Book(file, new BookMetadata { Subjects = subjects });

    private async Task<Dictionary<string, ClassifiedBook>> Classify(IEnumerable<BookItem> books, AppSettings? settings = null, params IAutoStage[] more)
    {
        var service = new ClassificationService(_store, [new FileInfoStage(), .. more]);
        var result = await service.ClassifyAsync([.. books], settings ?? new AppSettings(), null, TestContext.Current.CancellationToken);
        return result.ToDictionary(x => x.Item.Book.FileName);
    }

    private Task<Dictionary<string, ClassifiedBook>> Classify(params string[] files) => Classify(files.Select(x => Book(x)));

    // ── 시리즈 ──

    [Theory]
    [InlineData("왕좌의 게임 1.epub|왕좌의게임 02.epub", "왕좌의 게임")]
    [InlineData("전쟁과 평화 상.epub|전쟁과 평화 (하).epub", "전쟁과 평화")]
    [InlineData("묵향 1부 3권.txt|묵향 2부 3권.txt", "묵향")]
    [InlineData("왕좌의 게임 1-10(완결).txt|왕좌의 게임 외전.txt", "왕좌의 게임")]
    [InlineData("달빛조각사.txt|달빛조각사 외전.txt", "달빛조각사")]
    [InlineData("01. 토지.epub|02. 토지.epub", "토지")]
    [InlineData("원피스 104.cbz|원피스 105.cbz", "원피스")]
    [InlineData("묵향 1 - 전동조.txt|[전동조] 묵향 2.txt|묵향 3.txt", "묵향")]
    public async Task Volumes_are_grouped(string files, string series)
    {
        var result = await Classify(files.Split('|'));
        Assert.All(result.Values, x => Assert.Equal(series, x.Series));
        Assert.All(result.Values, x => Assert.False(x.NeedsReview, string.Join(", ", x.ReviewReasons)));
    }

    [Theory]
    [InlineData("1984.epub|1985.epub")]
    [InlineData("파이썬 2.epub|파이썬 3.epub")]
    [InlineData("데미안 (1).epub|데미안 (2).epub")]
    [InlineData("트렌드 코리아 2023.epub|트렌드 코리아 2024.epub")]
    [InlineData("상식 100.epub|상식 300.epub")]
    [InlineData("미움받을 용기.epub|미움받을 용기 2.epub")]
    [InlineData("선택 1 - 김철수.epub|선택 2 - 이영희.epub")]
    public async Task Ambiguous_books_are_not_grouped_but_marked(string files)
    {
        var result = await Classify(files.Split('|'));
        Assert.All(result.Values, x => Assert.Null(x.Series));
        Assert.All(result.Values, x => Assert.True(x.NeedsReview));
    }

    [Theory]
    [InlineData("1984.epub")]
    [InlineData("파이썬 3.epub")]
    [InlineData("데미안 (1).epub")]
    public async Task Ambiguous_single_book_is_marked(string file) => Assert.True((await Classify(file))[file].NeedsReview);

    [Fact]
    public async Task Title_inside_the_file_confirms_a_numeric_title()
    {
        var result = await Classify([Book("1984.epub", new BookMetadata { Title = "1984", Subjects = ["판타지"] })]);
        Assert.False(result["1984.epub"].NeedsReview);
    }

    [Fact]
    public async Task Formats_of_the_same_volume_are_one_book()
    {
        var single = await Classify("왕좌의 게임 1.epub", "왕좌의 게임 1.pdf");
        Assert.All(single.Values, x => Assert.Null(x.Series));
        var series = await Classify("왕좌의 게임 1.epub", "왕좌의 게임 1.pdf", "왕좌의 게임 2.epub");
        Assert.All(series.Values, x => Assert.Equal(("왕좌의 게임", 2), (x.Series, x.SeriesVolumes)));
    }

    [Fact]
    public async Task Formats_of_the_same_book_share_the_genre()
    {
        var result = await Classify([Tagged("데미안.epub", "고전"), Book("데미안.txt")]);
        Assert.Equal("소설\\고전\\기타", result["데미안.txt"].Folder);
    }

    [Fact]
    public async Task Series_written_in_one_format_also_applies_to_the_other()
    {
        static BookMetadata Data(string index) => new() { Series = "얼음과 불의 노래", SeriesIndex = index };
        var result = await Classify([Book("왕좌의 게임 1.epub", Data("1")), Book("왕좌의 게임 2.epub", Data("2")), Book("왕좌의 게임 1.pdf")]);
        Assert.All(result.Values, x => Assert.Equal(("얼음과 불의 노래", 2), (x.Series, x.SeriesVolumes)));
    }

    [Fact]
    public async Task Books_without_letters_in_the_name_use_the_title_inside()
    {
        var result = await Classify([
            Book("9788932917245.epub", new BookMetadata { Title = "토지 1권" }), Book("9788932917252.epub", new BookMetadata { Title = "토지 2권" })]);
        Assert.All(result.Values, x => Assert.Equal("토지", x.Series));
    }

    // ── 장르 ──

    [Theory]
    [InlineData("판타지", "소설\\판타지\\기타")]
    [InlineData("Fiction / Fantasy / Epic", "소설\\판타지\\정통 판타지")]
    [InlineData("FICTION / Science Fiction / General", "소설\\SF\\기타")]
    [InlineData("국내도서>소설/시/희곡>한국소설", "소설\\한국소설\\기타")]
    [InlineData("Computers / Programming / General", "IT\\프로그래밍\\기타")]
    [InlineData("추리/미스터리", "소설\\추리·스릴러\\기타")]
    [InlineData("Comics & Graphic Novels / Manga / Fantasy", "만화\\판타지·SF\\판타지·이세계")]
    [InlineData("Juvenile Fiction / Fantasy", "어린이\\기타")]
    [InlineData("Fiction / Medical", "소설\\기타")]
    public async Task Outside_genre_names_are_mapped(string subject, string folder) =>
        Assert.Equal(folder, (await Classify([Tagged("책.epub", subject)]))["책.epub"].Folder);

    /// <summary>서브 장르를 안 뒤에 제목과 저자에서 세부 장르를 찾는다(R76). 다른 말의 일부는 쓰지 않는다.</summary>
    [Theory]
    [InlineData("한국소설", "메밀꽃 필 무렵", "이효석", "한국소설\\근대소설")]
    [InlineData("투자", "황금 나침반", "김부자", "투자\\기타")]
    [InlineData("투자", "처음 하는 부동산 경매", "김하나", "투자\\부동산 경매")]
    [InlineData("심리학", "금융심리 수업", "김하나", "심리\\기타")]
    [InlineData("컴퓨터프로그래밍", "모던 자바스크립트", "김하나", "프로그래밍\\웹개발")]
    [InlineData("컴퓨터프로그래밍", "자바의 기본", "김하나", "프로그래밍\\자바·코틀린")]
    [InlineData("로맨스", "사내 연애 비법", "김하나", "로맨스\\현대 로맨스")]
    public async Task Detail_is_found_in_title_and_author(string subject, string title, string author, string folder)
    {
        var book = Book(title + ".epub", new BookMetadata { Subjects = [subject], Title = title, Authors = [author] });
        Assert.EndsWith("\\" + folder, (await Classify([book]))[title + ".epub"].Folder);
    }

    [Theory]
    [InlineData("Fiction")]
    [InlineData("소설")]
    [InlineData("General Fiction")]
    public async Task Broad_names_are_not_final(string subject)
    {
        var book = (await Classify([Tagged("책.epub", subject)]))["책.epub"];
        Assert.Equal((Confidence.Low, true), (book.Classification.Confidence, book.Classification.IsProvisional));
        Assert.True(book.NeedsReview);
    }

    [Theory]
    [InlineData("eBook")]
    [InlineData("General")]
    [InlineData("추천도서")]
    public async Task Unknown_names_stay_unclassified(string subject) =>
        Assert.Equal("미분류", (await Classify([Tagged("책.epub", subject)]))["책.epub"].Folder);

    [Theory]
    [InlineData("[무협] 이름 모를 책.txt", "소설\\무협\\기타")]
    [InlineData("혼자 공부하는 파이썬.pdf", "IT\\프로그래밍\\파이썬")]
    [InlineData("정보처리기사 필기 2024.pdf", "외국어·수험\\자격증\\IT 자격증")]
    [InlineData("원피스 1.cbz", "만화\\소년·액션\\배틀·모험")]
    [InlineData("시집가는 날.txt", "미분류")]
    [InlineData("왕좌의 게임 1.epub", "미분류")]
    public async Task File_name_clues(string file, string folder) => Assert.Equal(folder, (await Classify(file))[file].Folder);

    [Fact]
    public async Task Conflicting_genres_need_review()
    {
        var book = (await Classify([Tagged("책.epub", "경제", "심리학")]))["책.epub"];
        Assert.True(book.NeedsReview);
        Assert.Equal(Confidence.Low, book.Classification.Confidence);
    }

    // ── 부가기호 (R79) ──

    [Theory]
    [InlineData("돈의 심리학", "03320", "경제·경영\\기타")]        // 제목의 낱말보다 부가기호를 믿는다.
    [InlineData("이름 모를 책", "03180", "인문\\심리\\기타")]
    [InlineData("쉬운 파이썬", "93560", "IT\\프로그래밍\\파이썬")]  // 전기·전자와 IT가 함께 쓰는 번호
    [InlineData("아침의 문장들 산문집", "03810", "에세이·시\\에세이\\기타")]
    [InlineData("이름 모를 책", "07810", "만화\\기타")]
    [InlineData("이름 모를 책", "00030", "미분류")]
    [InlineData("이름 모를 책", null, "미분류")]
    public async Task Add_code_gives_a_genre(string title, string? code, string folder)
    {
        var book = (await Classify([Book(title + ".epub", new BookMetadata { Title = title, AddCode = code })])).Values.Single();
        Assert.Equal(folder, book.Folder);
        if (code is not null && folder != "미분류") Assert.Contains(code, book.Classification.Basis);
    }

    [Fact]
    public async Task Genre_in_the_file_comes_before_the_add_code()
    {
        var book = (await Classify([Book("책.epub", new BookMetadata { Subjects = ["판타지"], AddCode = "03320" })])).Values.Single();
        Assert.Equal("소설\\판타지\\기타", book.Folder);
    }

    /// <summary>한국문학은 소설, 시, 수필이 같은 번호를 쓰므로 소설로 정하더라도 확인이 필요하다.</summary>
    [Fact]
    public async Task Literature_add_code_needs_review()
    {
        var book = (await Classify([Book("이름 모를 책.epub", new BookMetadata { AddCode = "03810" })])).Values.Single();
        Assert.Equal(("소설", Confidence.Low, true, true), (book.Classification.Genre, book.Classification.Confidence, book.Classification.IsProvisional, book.NeedsReview));
    }

    // ── 잘게 나눈 장르 (R80) ──

    [Theory]
    [InlineData("한국소설", "젊은작가상 수상작품집", "소설\\한국소설\\문학상·수상작품집")]
    [InlineData("판타지", "SSS급 헌터의 귀환", "소설\\판타지\\헌터·레이드물")]
    [InlineData("러시아소설", "어떤 책", "소설\\외국소설\\러시아소설")]
    [InlineData("투자", "비트코인 투자 수업", "경제·경영\\투자\\가상자산")]
    [InlineData("철학", "어떤 책", "인문\\철학\\기타")]             // 서브 장르 이름만으로 세부 장르를 정하지 않는다.
    [InlineData("화학", "어떤 책", "과학\\화학\\기타")]
    [InlineData("여행", "도쿄 3박 4일", "취미·실용\\여행\\일본여행")]
    [InlineData("반려동물", "고양이와 사는 법", "취미·실용\\반려동물·원예\\반려묘")]
    [InlineData("컴퓨터", "도커와 쿠버네티스", "IT\\운영체제·클라우드\\클라우드·데브옵스")]
    public async Task Finer_genres_are_found(string subject, string title, string folder) =>
        Assert.Equal(folder, (await Classify([Book(title + ".epub", new BookMetadata { Subjects = [subject], Title = title })])).Values.Single().Folder);

    [Fact]
    public void Every_default_genre_name_can_be_a_folder()
    {
        Assert.All(GenreCatalog.Default, genre =>
        {
            Assert.Equal(genre.SubGenres.Count, genre.SubGenres.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(genre.Parents, x => Assert.NotEmpty(genre.DetailsOf(x)));
        });
        Assert.Equal(GenreDetails.All.Count(x => GenreCatalog.DetailOf(x.SubGenre) is not null), GenreCatalog.Default.Sum(x => x.SubGenres.Count - x.Parents.Count));
    }

    [Fact]
    public void Built_in_tables_only_use_default_genres()
    {
        var catalog = new GenreCatalog(GenreCatalog.Default);
        Assert.All(GenreMapper.Targets, x =>
        {
            Assert.True(catalog.TryResolve(x.Genre, x.SubGenre, out _, out var sub), x.Matched);
            Assert.Equal(x.SubGenre, sub);
        });
    }

    [Fact]
    public void Default_genres_match_the_document()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "docs", "GENRES.md"))) folder = folder.Parent;
        var rows = File.ReadLines(Path.Combine(folder.FullName, "docs", "GENRES.md")).Where(x => x.StartsWith('|')).Skip(2)
            .Select(x => x.Trim('|', ' ').Split(" | ")).Where(x => !x[1].StartsWith('(')).Select(x => $"{x[0]} › {x[1]}: {x[2]}");
        Assert.Equal(rows, GenreCatalog.Default.SelectMany(x => x.Parents.Select(p => $"{x.Name} › {p}: {string.Join(", ", x.DetailsOf(p))}")));
    }

    // ── 순서, 규칙, 직접 수정 ──

    [Fact]
    public async Task Correction_beats_rule_and_rule_beats_file_information()
    {
        var settings = new AppSettings { Rules = [new(RuleKind.Author, "김용", "소설", "무협")] };
        var book = Book("사조영웅전 - 김용.epub", new BookMetadata { Subjects = ["판타지"] });
        var ruled = (await Classify([book], settings)).Values.Single();
        Assert.Equal(("소설\\무협\\기타", ClassificationSource.Rule), (ruled.Folder, ruled.Classification.Source));
        _store.Save([book], null, "소설", "고전");
        var corrected = (await Classify([book], settings)).Values.Single();
        Assert.Equal(("소설\\고전\\기타", ClassificationSource.Manual), (corrected.Folder, corrected.Classification.Source));
        _store.Remove([book]);
        Assert.Equal("소설\\무협\\기타", (await Classify([book], settings)).Values.Single().Folder);
    }

    [Theory]
    [InlineData(RuleKind.Keyword, "AI", "AI 시대의 공부.epub", true)]
    [InlineData(RuleKind.Keyword, "AI", "Again.epub", false)]
    [InlineData(RuleKind.Keyword, "달빛 조각사", "달빛조각사 3.txt", true)]
    [InlineData(RuleKind.Author, "조지오웰", "1984 - 조지 오웰.epub", true)]
    [InlineData(RuleKind.Author, "George Orwell", "Animal Farm - Orwell, George.epub", true)]
    [InlineData(RuleKind.Author, "김용", "김용수 - 하늘.epub", false)]
    public void Rules_match_the_right_books(RuleKind kind, string text, string file, bool expected) =>
        Assert.Equal(expected, new RuleMatcher(new ClassificationRule(kind, text, "소설", null)).Matches(Book(file)));

    [Fact]
    public async Task First_matching_rule_wins_and_rules_for_deleted_genres_are_ignored()
    {
        var settings = new AppSettings { Rules = [new(RuleKind.Keyword, "하늘", "없는 장르", null), new(RuleKind.Keyword, "하늘", "과학", null), new(RuleKind.Keyword, "하늘", "인문", null)] };
        Assert.Equal("과학\\기타", (await Classify([Book("하늘.epub")], settings)).Values.Single().Folder);
    }

    [Fact]
    public async Task Correcting_one_volume_applies_to_the_series_and_to_later_volumes()
    {
        var books = new[] { Book("왕좌의 게임 1.epub"), Book("왕좌의게임 02.epub") };
        var before = await Classify(books);
        var one = before["왕좌의 게임 1.epub"];
        _store.Save(one.Group, one.Series, "소설", "판타지");
        Assert.All((await Classify(books)).Values, x => Assert.Equal("소설\\판타지\\기타\\왕좌의 게임", x.Folder));
        // 앞 권이 이미 다른 곳으로 옮겨져 새 권만 있어도 기억한다.
        Assert.Equal("소설\\판타지\\기타", (await Classify("왕좌의 게임 3.epub")).Values.Single().Folder);
    }

    [Fact]
    public async Task Latest_correction_wins_inside_a_series()
    {
        var books = new[] { Book("왕좌의 게임 1.epub"), Book("왕좌의 게임 2.epub") };
        _store.Save([books[0]], null, "소설", "SF");
        _store.Save([books[1]], null, "소설", "판타지");
        Assert.All((await Classify(books)).Values, x => Assert.Equal("판타지", x.Classification.SubGenre));
    }

    [Fact]
    public async Task Genre_known_for_one_volume_is_shared()
    {
        var result = await Classify([Tagged("왕좌의 게임 1.epub", "판타지"), Book("왕좌의 게임 2.epub")]);
        Assert.Equal("소설\\판타지\\정통 판타지\\왕좌의 게임", result["왕좌의 게임 2.epub"].Folder);
        Assert.Contains("왕좌의 게임 1.epub", result["왕좌의 게임 2.epub"].Classification.Basis);
    }

    [Fact]
    public async Task Different_genres_inside_a_series_need_review()
    {
        var result = await Classify([Tagged("신화 1.epub", "판타지"), Tagged("신화 2.epub", "철학")]);
        Assert.Single(result.Values.Select(x => x.Folder).Distinct());
        Assert.All(result.Values, x => Assert.True(x.NeedsReview));
    }

    [Fact]
    public async Task Correction_follows_the_file_after_a_move()
    {
        BookItem Real(string path)
        {
            var file = new FileInfo(path);
            return new(new ScannedBook { FullPath = path, Extension = ".epub", Size = file.Length, LastWriteTimeUtc = file.LastWriteTimeUtc, Status = BookStatus.Ready });
        }
        var old = _temp.Write("책/하늘.epub", [1, 2, 3, 4]);
        _temp.Write("책/땅.epub", [4, 3, 2, 1]);
        _store.Save([Real(old)], null, "과학", "물리");
        _store.FillHashes(TestContext.Current.CancellationToken);
        Directory.CreateDirectory(_temp.At("서재"));
        File.Move(old, _temp.At("서재/바뀐 이름.epub"));
        var result = await Classify([Real(_temp.At("서재/바뀐 이름.epub")), Real(_temp.At("책/땅.epub"))]);
        Assert.Equal("과학\\물리\\기타", result["바뀐 이름.epub"].Folder);
        Assert.Equal("미분류", result["땅.epub"].Folder);
    }

    [Fact]
    public async Task Renamed_genre_keeps_corrections()
    {
        var book = Book("하늘.epub");
        _store.Save([book], null, "과학", "물리");
        _store.Rename((g, s) => g == "과학" ? ("이과", s) : (g, s));
        var settings = new AppSettings { Genres = [new("이과", ["물리"])] };
        Assert.Equal("이과\\물리\\기타", (await Classify([book], settings)).Values.Single().Folder);
    }

    [Fact]
    public async Task Renamed_genre_is_still_found_automatically()
    {
        var store = new SettingsStore(_temp.At("data"));
        store.Save(new AppSettings
        {
            Genres = [new("인문학", ["마음"]) { FormerNames = ["인문"], FormerSubGenres = new Dictionary<string, string> { ["심리"] = "마음" } }],
        });
        Assert.Equal("인문학\\마음\\기타", (await Classify([Tagged("책.epub", "심리학")], store.Load())).Values.Single().Folder);
    }

    [Fact]
    public async Task Damaged_database_is_kept_aside()
    {
        _temp.Write("data/data.sqlite", System.Text.Encoding.UTF8.GetBytes(new string('x', 5000)));
        Assert.Equal("미분류", (await Classify("하늘.epub")).Values.Single().Folder);
        Assert.Single(Directory.GetFiles(_temp.At("data"), "data.damaged-*"));
    }

    private sealed class FakeStage : IAutoStage
    {
        public List<string> Seen { get; } = [];
        public string Name => "시험";

        public Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> found, CancellationToken ct)
        {
            foreach (var book in books)
            {
                Seen.Add(book.Book.FileName);
                found(book, new StageResult(new Classification("소설", "SF", ClassificationSource.Automatic, Confidence.High, "시험")));
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Next_stage_only_gets_undecided_books()
    {
        var stage = new FakeStage();
        var result = await Classify([Tagged("확정.epub", "판타지"), Tagged("포괄.epub", "Fiction"), Book("모름.epub"), Tagged("묶음 1.epub", "무협"), Book("묶음 2.epub")], null, stage);
        Assert.Equal(["모름.epub", "포괄.epub"], stage.Seen.Order());
        Assert.Equal("소설\\SF\\기타", result["포괄.epub"].Folder);
        Assert.Equal("소설\\판타지\\기타", result["확정.epub"].Folder);
    }

    // ── 장르 목록 ──

    [Theory]
    [InlineData("미분류")]
    [InlineData(" 중복 ")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("끝.")]
    [InlineData("CON")]
    [InlineData("소설")]
    public void Bad_genre_names_are_rejected(string name) => Assert.NotNull(GenreCatalog.CheckGenreName(name, ["소설"]));

    [Fact]
    public void Genre_settings_survive_a_round_trip()
    {
        var store = new SettingsStore(_temp.At("data"));
        store.Save(new AppSettings { Genres = [new("소설", ["SF"]), new("미분류", [])], Rules = [new(RuleKind.Author, "김용", "소설", null)] });
        var loaded = store.Load();
        Assert.Equal("소설", Assert.Single(loaded.Genres).Name);
        Assert.Equal(["SF"], loaded.Genres[0].SubGenres);
        Assert.Equal(new ClassificationRule(RuleKind.Author, "김용", "소설", null), Assert.Single(loaded.Rules));
    }

    [Theory]
    [InlineData("어디로: 1/2?", "어디로 12")]
    [InlineData("끝...", "끝")]
    [InlineData("???", "이름 없음")]
    [InlineData("con", "_con")]
    public void Series_folder_names_are_safe(string name, string expected) => Assert.Equal(expected, ShelfPath.CleanFolderName(name));

    [Fact]
    public async Task Ten_thousand_books_are_classified_quickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var books = Enumerable.Range(0, 10_000).AsParallel().Select(i => Tagged($"[판타지] 시리즈{i / 10}번째 이야기 {i % 10 + 1}권 - 김철수.epub", "Fiction", "Fantasy")).ToList();
        var result = await Classify(books);
        Assert.Equal(10_000, result.Count(x => x.Value.Series is not null));
        Assert.True(clock.Elapsed.TotalSeconds < 15, $"{clock.Elapsed.TotalSeconds:0.0}초");
        TestContext.Current.SendDiagnosticMessage($"{clock.Elapsed.TotalSeconds:0.00}s");
    }
}
