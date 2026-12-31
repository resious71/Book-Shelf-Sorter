using System.Net;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>가짜 응답만 쓴다. 실제 서비스에 연결하지 않는다.</summary>
public sealed class OnlineTests : IDisposable
{
    private const string Secret = "secret-KEY-1234";
    private const string Isbn = "9788937460777"; // 1984 (민음사)
    private readonly TempFolder _temp = new();
    private readonly FakeWeb _web = new();
    private readonly OnlineClient _client;
    private readonly OnlineStore _store;

    public OnlineTests()
    {
        _client = new OnlineClient(_web);
        _store = new OnlineStore(_temp.At("data"));
    }

    public void Dispose()
    {
        _client.Dispose();
        _temp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeWeb : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public Func<HttpRequestMessage, (HttpStatusCode, string)> Reply { get; set; } = _ => (HttpStatusCode.OK, """{"TOTAL_COUNT":"0","docs":[]}""");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            ct.ThrowIfCancellationRequested();
            var (status, body) = Reply(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        public List<string> Urls => [.. Requests.Select(x => Uri.UnescapeDataString(x.RequestUri!.AbsoluteUri))];
    }

    private static BookItem Book(string file, BookMetadata? metadata = null) => new(new ScannedBook
    {
        FullPath = "D:\\비밀 폴더\\" + file, Extension = Path.GetExtension(file).ToLowerInvariant(), Size = file.Length + 1000,
        LastWriteTimeUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = BookStatus.Ready, Metadata = metadata ?? BookMetadata.Empty,
    });

    private OnlineStage Stage(params OnlineProvider[] providers) => Stage(null, providers);

    private OnlineStage Stage(OnlineOptions? options, params OnlineProvider[] providers) => new(_client, _store, (options ?? new OnlineOptions()) with
    {
        Keys = providers.ToDictionary(x => x, _ => Secret), Interval = TimeSpan.Zero, RetryDelay = TimeSpan.Zero,
    });

    private async Task<Dictionary<string, ClassifiedBook>> Classify(OnlineStage? stage, params BookItem[] books)
    {
        var service = new ClassificationService(new CorrectionStore(_temp.At("data")), [new FileInfoStage()]);
        return (await service.ClassifyAsync(books, new AppSettings(), null, Ct, null, stage is null ? null : [stage])).ToDictionary(x => x.Item.Book.FileName);
    }

    private static string National(params (string Title, string Author, string Kdc, string Isbn, string Add, string Vol)[] books) =>
        $$"""{"TOTAL_COUNT":"{{books.Length}}","PAGE_NO":"1","docs":[{{string.Join(',', books.Select(x =>
            $$"""{"TITLE":"{{x.Title}}","VOL":"{{x.Vol}}","AUTHOR":"{{x.Author}}","EA_ISBN":"{{x.Isbn}}","EA_ADD_CODE":"{{x.Add}}","KDC":"{{x.Kdc}}","SERIES_TITLE":"","SERIES_NO":""}"""))}}]}""";

    // ── 조회 중인 서비스 표시 (R106) ──

    private sealed class Reports : IProgress<JobProgress>
    {
        public List<JobProgress> All { get; } = [];
        public void Report(JobProgress value) { lock (All) All.Add(value); }
    }

    private async Task<List<string>> Details(OnlineStage stage, params BookItem[] books)
    {
        var reports = new Reports();
        await new ClassificationService(new CorrectionStore(_temp.At("data")), [new FileInfoStage()]).ClassifyAsync(books, new AppSettings(), reports, Ct, null, [stage]);
        Assert.All(reports.All.Where(x => x.Detail.Length > 0), x => Assert.Equal(stage.Name, x.Stage));
        return [.. reports.All.Select(x => x.Detail).Where(x => x.Length > 0).Distinct()];
    }

    [Fact]
    public async Task Progress_names_each_service_as_it_is_asked()
    {
        _web.Reply = x => (HttpStatusCode.OK, x.RequestUri!.Host.Contains("nl.go.kr") ? """{"TOTAL_COUNT":"0","docs":[]}""" : """{"response":{"docs":[]}}""");
        Assert.Equal(["국립중앙도서관", "도서관 정보나루"], await Details(Stage(OnlineProvider.NationalLibrary, OnlineProvider.Data4Library), Book("모르는 책.epub")));
        // 저장된 결과를 쓸 때는 묻지 않으므로 이름도 나오지 않는다.
        Assert.Empty(await Details(Stage(OnlineProvider.NationalLibrary, OnlineProvider.Data4Library), Book("모르는 책.epub")));
    }

    [Fact]
    public async Task Progress_names_both_services_while_they_run_together()
    {
        using var both = new Barrier(2);
        _web.Reply = x =>
        {
            both.SignalAndWait(TimeSpan.FromSeconds(10));
            return (HttpStatusCode.OK, x.RequestUri!.Host.Contains("nl.go.kr") ? """{"TOTAL_COUNT":"0","docs":[]}""" : """{"totalItems":0}""");
        };
        Assert.Contains("국립중앙도서관, Google Books", await Details(Stage(OnlineProvider.NationalLibrary, OnlineProvider.GoogleBooks), Book("모르는 책.epub"), Book("Unknown Thing.epub")));
    }

    // ── 장르 변환 ──

    [Fact]
    public void Kdc_table_only_uses_default_genres()
    {
        var catalog = new GenreCatalog(GenreCatalog.Default);
        foreach (var (genre, sub) in KdcMapper.Targets)
        {
            Assert.True(catalog.TryResolve(genre, sub, out var found, out var foundSub), $"{genre}|{sub}");
            Assert.Equal((genre, sub), (found, foundSub));
        }
        foreach (var number in Enumerable.Range(0, 1000).Select(x => x.ToString("000")))
            foreach (var add in new string?[] { null, "03810", "73810", "53400", "07650" })
                if (KdcMapper.Map(number, add) is { } match)
                {
                    Assert.True(catalog.TryResolve(match.Genre, match.SubGenre, out _, out var sub), $"{number} {match}");
                    Assert.Equal(match.SubGenre, sub);
                }
    }

    [Theory]
    [InlineData("005.133", null, "IT", "프로그래밍")]
    [InlineData("004.73", null, "IT", "AI·데이터")]
    [InlineData("189", null, "인문", "심리")]
    [InlineData("199.1", null, "자기계발", "성공·습관")]
    [InlineData("327.8", null, "경제·경영", "투자")]
    [InlineData("813.7", null, "소설", "한국소설")]
    [InlineData("833.6", null, "소설", "외국소설\\일본소설")]
    [InlineData("843.5-25", null, "소설", "외국소설\\영미소설")]
    [InlineData("811.7", null, "에세이·시", "시")]
    [InlineData("814.7", null, "에세이·시", "에세이")]
    [InlineData("911.05", null, "역사", "한국사")]
    [InlineData("813.8", null, "어린이", "동화")]
    [InlineData("410", "74410", "어린이", null)]
    [InlineData("657.1", null, "만화", null)]
    [InlineData("813.7", "07810", "만화", null)]
    [InlineData(null, "03320", "경제·경영", null)] // 경제와 경영이 함께 쓴다.
    [InlineData(null, "93000", "IT", null)]
    [InlineData(null, "03180", "인문", "심리")]
    [InlineData(null, "13510", "취미·실용", "건강")]
    [InlineData(null, "93510", "공학·의학", "의학·약학")]
    [InlineData(null, "03910", "역사", null)]
    [InlineData(null, "05830", "소설", "외국소설\\일본소설")]
    [InlineData(null, "77810", "어린이", "동화")]
    [InlineData("863", null, "소설", "외국소설\\프랑스소설")]
    [InlineData("188", null, "취미·실용", "운세·점술")]
    [InlineData(null, "03810", "소설", "한국소설")]
    public void Kdc_becomes_our_genre(string? kdc, string? add, string genre, string? sub)
    {
        var match = KdcMapper.Map(kdc, add);
        Assert.Equal((genre, sub), (match?.Genre, match?.SubGenre));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("030", null)]
    [InlineData("x", "abc")]
    public void Unknown_kdc_is_left_alone(string? kdc, string? add) => Assert.Null(KdcMapper.Map(kdc, add));

    // ── 제목으로 추정한 장르 다시 확인 (R6) ──

    [Theory]
    [InlineData("327.8", "경제·경영", "투자")]  // 다른 장르이면 도서관을 따른다.
    [InlineData("813.7", "소설", "한국소설")]   // 소설은 나라만 알아도 장르는 믿는다.
    [InlineData("180", "인문", "심리")]         // 같은 장르이면 제목에서 찾은 서브 장르를 쓴다.
    [InlineData("", "인문", "심리")]            // 답이 없으면 제목으로 정한 장르를 그대로 쓴다.
    public async Task Genre_guessed_from_the_title_is_checked_online(string kdc, string genre, string sub)
    {
        if (kdc.Length > 0) _web.Reply = _ => (HttpStatusCode.OK, National(("돈의 심리학", "모건 하우절", kdc, "9791191056372", "", "")));
        var book = (await Classify(Stage(OnlineProvider.NationalLibrary), Book("돈의 심리학.epub", new BookMetadata { Title = "돈의 심리학", Authors = ["모건 하우절"] }))).Values.Single();
        Assert.NotEmpty(_web.Requests);
        Assert.Equal((genre, sub), (book.Classification.Genre, book.Classification.SubGenre?.Split('\\')[0]));
    }

    [Fact]
    public async Task Title_guess_is_kept_offline_and_genres_written_in_the_file_are_not_asked_again()
    {
        var offline = (await Classify(null, Book("돈의 심리학.epub"))).Values.Single();
        Assert.Equal(("인문", Confidence.Medium), (offline.Classification.Genre, offline.Classification.Confidence));
        Assert.Empty(offline.ReviewReasons);

        await Classify(Stage(OnlineProvider.NationalLibrary),
            Book("돈의 심리학.epub", new BookMetadata { Title = "돈의 심리학", Subjects = ["투자"] }),
            Book("쉬운 마케팅.epub", new BookMetadata { Title = "쉬운 마케팅", Subjects = ["경제경영"] }));
        Assert.Empty(_web.Requests);
    }

    // ── 온라인 서점 (R74) ──

    private static string Apple(params (string Title, string Author, string Genres)[] books) =>
        $$"""{"resultCount":{{books.Length}},"results":[{{string.Join(',', books.Select(x => $$"""{"trackName":"{{x.Title}}","artistName":"{{x.Author}}","genres":[{{x.Genres}}]}"""))}}]}""";

    [Fact]
    public async Task Apple_finds_foreign_books_without_a_key()
    {
        _web.Reply = _ => (HttpStatusCode.OK, Apple(("Dune", "Frank Herbert", "\"Sci-Fi & Fantasy\",\"Books\",\"Adventure\"")));
        var result = await Classify(Stage(OnlineProvider.AppleBooks), Book("a.epub", new BookMetadata { Title = "Dune", Authors = ["Frank Herbert"], Language = "en" }));
        Assert.Equal("소설", result["a.epub"].Classification.Genre);
        Assert.Equal(ClassificationMethod.Online, result["a.epub"].Classification.Method);
        var url = Assert.Single(_web.Urls);
        Assert.StartsWith("https://itunes.apple.com/search?", url);
        Assert.DoesNotContain(Secret, url);
        Assert.DoesNotContain("비밀", url);
    }

    [Fact]
    public async Task Korean_titles_are_never_sent_to_apple()
    {
        await Classify(Stage(OnlineProvider.AppleBooks), Book("a.epub", new BookMetadata { Title = "작별하지 않는다", Authors = ["한강"] }),
            Book("b.epub", new BookMetadata { Title = "작별하지 않는다", Authors = ["Han Kang"], Language = "en" }));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task Apple_book_by_another_author_is_not_used()
    {
        _web.Reply = _ => (HttpStatusCode.OK, Apple(("Dune", "Somebody Else", "\"Cookbooks, Food & Wine\",\"Books\"")));
        var result = await Classify(Stage(OnlineProvider.AppleBooks), Book("a.epub", new BookMetadata { Title = "Dune", Authors = ["Frank Herbert"], Language = "en" }));
        Assert.Null(result["a.epub"].Classification.Genre);
    }

    [Theory]
    [InlineData("Computers & Internet", "IT")]
    [InlineData("Business & Personal Finance", "경제·경영")]
    [InlineData("Mysteries & Thrillers", "소설")]
    [InlineData("Fiction & Literature", "소설")]
    [InlineData("Science & Nature", "과학")]
    [InlineData("Religion & Spirituality", "인문")]
    [InlineData("Arts & Entertainment", "취미·실용")]
    [InlineData("Health, Mind & Body", "취미·실용")]
    public void Apple_genres_become_our_genres(string name, string genre)
    {
        var match = GenreMapper.Map([name], new GenreCatalog(GenreCatalog.Default), out _);
        Assert.Equal(genre, match?.Genre);
    }

    /// <summary>온라인에서 찾는 동안 책마다 결과를 알린다(R72). 마지막에 알린 값은 확정된 결과와 같다.</summary>
    [Fact]
    public async Task Results_are_reported_as_soon_as_each_book_is_found()
    {
        _web.Reply = x => (HttpStatusCode.OK, Uri.UnescapeDataString(x.RequestUri!.Query).Contains("Dune") ? Apple(("Dune", "Frank Herbert", "\"Sci-Fi & Fantasy\",\"Books\"")) : Apple());
        var found = new List<ClassifiedBook>();
        var service = new ClassificationService(new CorrectionStore(_temp.At("data")), [new FileInfoStage()]);
        BookItem[] books = [Book("a.epub", new BookMetadata { Title = "Dune", Authors = ["Frank Herbert"], Language = "en" }), Book("b.epub", new BookMetadata { Title = "Nothing", Authors = ["Nobody"], Language = "en" }),
            Book("c.epub", new BookMetadata { Title = "Known", Subjects = ["Computers"] })];
        var final = await service.ClassifyAsync(books, new AppSettings(), null, Ct, null, [Stage(OnlineProvider.AppleBooks)], x => { lock (found) found.AddRange(x); });
        Assert.Equal(["a.epub", "b.epub", "c.epub"], found.Take(3).Select(x => x.Item.Book.FileName));
        Assert.Equal("IT", found[2].Classification.Genre);
        Assert.Null(found[0].Classification.Genre);
        foreach (var book in final) Assert.Equal(book.Classification.Genre, found.Last(x => x.Item == book.Item).Classification.Genre);
        Assert.Equal("소설", final[0].Classification.Genre);
    }

    // ── 예스24 (R97) ──

    private static string Yes24(params (string Title, string Author, string Category, string Isbn)[] books) =>
        $$"""{"success":true,"data":{"items":[{{string.Join(',', books.Select(x =>
            $$"""{"title":"{{x.Title}}","author":"{{x.Author}}","goodsSortNm":"{{x.Category}}","isbn13":"{{x.Isbn}}","link":"https://www.yes24.com/product/goods/1"}"""))}}]""" + "}}";

    [Theory]
    [InlineData("국내도서-경제 경영", "경제·경영", null, false)]
    [InlineData("국내도서-에세이", "에세이·시", "에세이", false)]
    [InlineData("국내도서-소설/시/희곡", "소설", "한국소설", true)]
    [InlineData("국내도서-만화/라이트노벨", "만화", null, true)]
    [InlineData("국내도서-만화/라이트노벨-라이트노벨", "소설", "라이트노벨", false)]
    [InlineData("국내도서-건강 취미", "취미·실용", null, false)]
    [InlineData("국내도서-국어 외국어 사전", "외국어·수험", null, false)]
    [InlineData("국내도서-IT 모바일", "IT", null, false)]
    [InlineData("컴퓨터/IT", "IT", null, false)]
    [InlineData("국내도서-자연과학", "과학", null, false)]
    [InlineData("국내도서-사회 정치", "사회", null, false)]
    [InlineData("국내도서-어린이", "어린이", null, false)]
    [InlineData("eBook-만화", "만화", null, false)]
    [InlineData("eBook-판타지/무협", "소설", "한국소설", false)]
    [InlineData("국내도서-대학교재", null, null, false)]
    [InlineData("국내도서", null, null, false)]
    [InlineData(null, null, null, false)]
    public void Yes24_category_becomes_our_genre(string? category, string? genre, string? sub, bool isMixed)
    {
        var found = Yes24Reader.MapCategory(category, true, new GenreCatalog(GenreCatalog.Default));
        Assert.Equal((genre, sub, isMixed), (found?.Genre, found?.SubGenre, found?.Conflict is not null));
    }

    [Theory]
    [InlineData("유발 하라리 저/조현욱 역/이태수 감수", "유발 하라리", true)]
    [InlineData("설민석,스토리박스 글/정현희 그림", "설민석|스토리박스", false)]
    [InlineData("홍길동 글그림", "홍길동", false)]
    [InlineData("홍길동 글,그림", "홍길동", false)]
    [InlineData("김하나 등저", "김하나", false)]
    [InlineData("한강", "한강", false)]
    [InlineData(null, "", false)]
    public void Yes24_writers_are_read(string? text, string authors, bool isTranslated)
    {
        var found = Yes24Reader.ReadAuthors(text);
        Assert.Equal((authors, isTranslated), (string.Join('|', found.Authors), found.IsTranslated));
    }

    [Theory]
    [InlineData("https://www.yes24.com/product/goods/1", "https://www.yes24.com/product/goods/1")]
    [InlineData("http://www.yes24.com/Product/Goods/1?a=b", "https://www.yes24.com/Product/Goods/1?a=b")]
    [InlineData("https://yes24.com.example.org/1", null)]
    [InlineData("https://notyes24.com/1", null)]
    [InlineData("https://user@www.yes24.com/1", null)]
    [InlineData("file:///C:/a.exe", null)]
    [InlineData("", null)]
    public void Only_yes24_pages_are_opened(string link, string? expected) => Assert.Equal(expected, Yes24Reader.ReadLink(link));

    [Fact]
    public async Task Yes24_is_asked_after_the_libraries_with_key_in_header()
    {
        _web.Reply = x => x.RequestUri!.Host switch
        {
            "apis.yes24.com" => (HttpStatusCode.OK, Yes24(("가가가 이야기", "김철수 저", "국내도서-경제 경영", Isbn))),
            "data4library.kr" => (HttpStatusCode.OK, """{"response":{"docs":[]}}"""),
            _ => (HttpStatusCode.OK, """{"TOTAL_COUNT":"0"}"""),
        };
        var book = Book("비밀파일명.epub", new BookMetadata { Title = "가가가 이야기", Authors = ["김철수"], Publisher = "비밀출판사" });
        var found = (await Classify(Stage(OnlineProvider.Yes24, OnlineProvider.Data4Library, OnlineProvider.NationalLibrary), book)).Values.Single().Classification;
        Assert.Equal(["www.nl.go.kr", "data4library.kr", "apis.yes24.com"], _web.Requests.Select(x => x.RequestUri!.Host));
        Assert.Equal(("경제·경영", "https://www.yes24.com/product/goods/1"), (found.Genre, found.Link));
        Assert.Contains("예스24", found.Basis);
        var sent = _web.Requests[^1];
        Assert.Equal([Secret], sent.Headers.GetValues("X-Api-Key"));
        Assert.All(_web.Urls, x => Assert.DoesNotContain("비밀", x));
        Assert.DoesNotContain(Secret, _web.Urls[^1]);
        string[] allowed = ["query", "category", "sort", "page", "pageSize"];
        Assert.All(sent.RequestUri!.Query.TrimStart('?').Split('&'), x => Assert.Contains(x.Split('=')[0], allowed));
        Assert.EndsWith("query=가가가 이야기 김철수&category=ALL&sort=RELATION&page=1&pageSize=20", _web.Urls[^1]);
    }

    [Fact]
    public async Task Yes24_isbn_lookup_and_link_are_reused()
    {
        _web.Reply = _ => (HttpStatusCode.OK, Yes24(("가가가 이야기", "김철수 저", "국내도서-역사", Isbn)));
        var book = Book("a.epub", new BookMetadata { Title = "가가가 이야기", Authors = ["김철수"], Isbn = Isbn });
        for (var i = 0; i < 2; i++)
        {
            var found = (await Classify(Stage(OnlineProvider.Yes24), book)).Values.Single().Classification;
            Assert.Equal(("역사", "https://www.yes24.com/product/goods/1"), (found.Genre, found.Link));
        }
        Assert.Equal($"https://apis.yes24.com/v1/goods/itemDetail?searchType=ISBN13&query={Isbn}", Assert.Single(_web.Urls));
    }

    [Fact]
    public async Task Yes24_mixed_category_is_marked_and_keeps_a_known_kind()
    {
        _web.Reply = _ => (HttpStatusCode.OK, Yes24(("가가가 이야기", "존 스미스 저/김철수 역", "국내도서-소설/시/희곡", "")));
        var found = (await Classify(Stage(OnlineProvider.Yes24), Book("a.epub", new BookMetadata { Title = "가가가 이야기", Authors = ["존 스미스"] }))).Values.Single();
        Assert.Equal(("소설", "외국소설", Confidence.Low), (found.Classification.Genre, found.Classification.SubGenre?.Split('\\')[0], found.Classification.Confidence));
        Assert.True(found.NeedsReview);
        Assert.Contains(found.ReviewReasons, x => x.Contains("에세이·시"));
    }

    [Theory]
    [InlineData(404, "SEARCH_001", null)]
    [InlineData(404, "GOODS_001", null)]
    [InlineData(401, "AUTH_002", ProviderFailure.InvalidKey)]
    [InlineData(429, "RATE_001", ProviderFailure.TooFast)]
    [InlineData(502, "UPSTREAM_UNAVAILABLE", ProviderFailure.Temporary)]
    public async Task Yes24_errors_are_told_apart(int status, string code, ProviderFailure? expected)
    {
        _web.Reply = _ => ((HttpStatusCode)status, $$"""{"success":false,"message":"","errorCode":"{{code}}","data":null}""");
        ProviderFailure? failure = null;
        try { Assert.Empty(await _client.SearchAsync(OnlineProvider.Yes24, Secret, OnlineQuery.ByIsbn(Isbn), Ct)); }
        catch (ProviderException e) { failure = e.Failure; }
        Assert.Equal(expected, failure);
    }

    [Fact]
    public async Task Yes24_daily_limit_is_told_apart_from_a_short_one()
    {
        _web.Reply = _ => (HttpStatusCode.TooManyRequests, """{"success":false,"message":"일일 호출 한도를 초과했습니다.","errorCode":"RATE_002"}""");
        Assert.Equal(ProviderFailure.LimitReached, (await Assert.ThrowsAsync<ProviderException>(() => _client.SearchAsync(OnlineProvider.Yes24, Secret, OnlineQuery.ByIsbn(Isbn), Ct))).Failure);
    }

    [Fact]
    public void Yes24_results_are_kept_for_a_short_time()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var session = _store.Open();
        foreach (var provider in new[] { OnlineProvider.Yes24, OnlineProvider.NationalLibrary }) session.Save(provider, "a", new OnlineAnswer(Confidence.High), now);
        Assert.NotNull(session.Find(OnlineProvider.Yes24, "a", now.AddDays(29)));
        Assert.Null(session.Find(OnlineProvider.Yes24, "a", now.AddDays(31)));
        Assert.NotNull(session.Find(OnlineProvider.NationalLibrary, "a", now.AddDays(31)));
    }

    // ── 서비스별 켜기·끄기 (R96) ──

    [Fact]
    public void Services_are_turned_on_and_off_one_by_one()
    {
        var keys = new Dictionary<OnlineProvider, string> { [OnlineProvider.NationalLibrary] = "a", [OnlineProvider.Yes24] = "b" };
        Assert.Equal([OnlineProvider.NationalLibrary, OnlineProvider.Yes24], new AppSettings().UsableKeys(keys).Keys);
        Assert.Equal([OnlineProvider.NationalLibrary, OnlineProvider.AppleBooks], new AppSettings { UseAppleBooks = true, OnlineOff = [OnlineProvider.Yes24] }.UsableKeys(keys).Keys);
        Assert.Empty(new AppSettings { OnlineOff = [OnlineProvider.Yes24, OnlineProvider.NationalLibrary] }.UsableKeys(keys));
    }

    [Fact]
    public void Old_settings_keep_every_service_on()
    {
        var store = new SettingsStore(_temp.At("data"));
        Directory.CreateDirectory(_temp.At("data"));
        File.WriteAllText(Path.Combine(_temp.At("data"), "settings.json"), """{"UseOnline":true,"UseAppleBooks":true}""");
        Assert.All(ProviderInfo.All, x => Assert.True(store.Load().IsOn(x.Id)));
        store.Save(store.Load() with { OnlineOff = [OnlineProvider.GoogleBooks] });
        Assert.Equal([OnlineProvider.GoogleBooks], ProviderInfo.All.Where(x => !store.Load().IsOn(x.Id)).Select(x => x.Id));
    }

    // ── 일치 확인 ──

    [Theory]
    [InlineData("지은이: 조지 오웰 ;옮긴이: 정회성", "조지 오웰")]
    [InlineData("조지 오웰 지음 ; 정회성 옮김", "조지 오웰")]
    [InlineData("글: 김하나, 그림: 이둘", "김하나")]
    [InlineData("한강 저", "한강")]
    [InlineData("글·그림: 홍길동", "홍길동")]
    public void Only_writers_are_read(string text, string first) => Assert.Equal(first, OnlineMatcher.SplitAuthors(text)[0]);

    [Fact]
    public async Task Book_by_another_author_is_not_used()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("선택", "이영희 지음", "813.7", "", "", "")));
        var result = await Classify(Stage(OnlineProvider.NationalLibrary), Book("a.epub", new BookMetadata { Title = "선택", Authors = ["김철수"] }));
        Assert.Null(result["a.epub"].Classification.Genre);
    }

    [Fact]
    public async Task Same_title_by_several_authors_is_not_used_without_author()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("선택", "이영희 지음", "813.7", "", "", ""), ("선택", "김철수 지음", "320", "", "", "")));
        Assert.Null((await Classify(Stage(OnlineProvider.NationalLibrary), Book("선택.epub")))["선택.epub"].Classification.Genre);
    }

    [Fact]
    public async Task Names_in_file_names_keep_different_books_apart()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("선택", "김철수 지음", "911", "", "", ""), ("선택", "이영희 지음", "594", "", "", "")));
        var result = await Classify(Stage(OnlineProvider.NationalLibrary), Book("선택 - 김철수.epub"), Book("선택 - 이영희.epub"));
        Assert.Equal("역사", result["선택 - 김철수.epub"].Classification.Genre);
        Assert.Equal("취미·실용", result["선택 - 이영희.epub"].Classification.Genre);
    }

    [Fact]
    public async Task Isbn_of_a_different_book_is_not_used()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("요리 백과", "홍길동 지음", "594", Isbn, "", "")));
        var result = await Classify(Stage(OnlineProvider.NationalLibrary), Book("a.epub", new BookMetadata { Title = "우주의 역사", Authors = ["김철수"], Isbn = Isbn }));
        Assert.Null(result["a.epub"].Classification.Genre);
    }

    // ── 정상 응답 ──

    [Fact]
    public async Task Isbn_is_asked_first_and_result_is_reused()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("코스모스", "칼 세이건 지음 ; 홍승수 옮김", "443.1", Isbn, "03440", "")));
        var book = Book("a.epub", new BookMetadata { Title = "코스모스", Authors = ["칼 세이건"], Isbn = Isbn });
        var result = (await Classify(Stage(OnlineProvider.NationalLibrary), book))["a.epub"];
        Assert.Equal(("과학", "천문·지구과학\\천문·우주", Confidence.High), (result.Classification.Genre, result.Classification.SubGenre, result.Classification.Confidence));
        Assert.Contains("국립중앙도서관", result.Classification.Basis);
        Assert.Contains($"isbn={Isbn}", Assert.Single(_web.Urls));
        Assert.DoesNotContain("title=", _web.Urls[0]);

        _web.Reply = _ => throw new InvalidOperationException("다시 조회하면 안 된다");
        Assert.Equal("과학", (await Classify(Stage(OnlineProvider.NationalLibrary), book))["a.epub"].Classification.Genre);
        Assert.Equal("과학", (await Classify(new OnlineStage(_client, _store, new OnlineOptions { SavedOnly = true }), book))["a.epub"].Classification.Genre);
        Assert.Single(_web.Requests);
    }

    [Fact]
    public async Task Second_service_is_asked_when_first_has_nothing()
    {
        _web.Reply = x => x.RequestUri!.Host.Contains("data4library")
            ? (HttpStatusCode.OK, """{"response":{"numFound":1,"docs":[{"doc":{"bookname":"황금 나침반 이야기","authors":"지은이: 김부자","isbn13":"","class_no":"327.856","vol":""}}]}}""")
            : (HttpStatusCode.OK, """{"TOTAL_COUNT":"0"}""");
        var result = (await Classify(Stage(OnlineProvider.NationalLibrary, OnlineProvider.Data4Library), Book("황금 나침반 이야기 - 김부자.epub"))).Values.Single();
        Assert.Equal(("경제·경영", "투자"), (result.Classification.Genre, result.Classification.SubGenre));
        Assert.Equal(2, _web.Requests.Count);
    }

    [Fact]
    public async Task Data4library_detail_is_read()
    {
        _web.Reply = _ => (HttpStatusCode.OK, """{"response":{"detail":[{"book":{"bookname":"채식주의자","authors":"지은이: 한강","isbn13":"9788937460777","addition_symbol":"03810","class_no":"813.7"}}]}}""");
        var books = await _client.SearchAsync(OnlineProvider.Data4Library, Secret, OnlineQuery.ByIsbn(Isbn), Ct);
        Assert.Equal(("채식주의자", "813.7", "한강"), (books[0].Title, books[0].Kdc, books[0].Authors[0]));
    }

    [Fact]
    public async Task Foreign_book_uses_google_with_key_in_header()
    {
        _web.Reply = _ => (HttpStatusCode.OK, """{"items":[{"volumeInfo":{"title":"Dune","authors":["Frank Herbert"],"categories":["Science Fiction"],"language":"en"}}]}""");
        var result = (await Classify(Stage(OnlineProvider.NationalLibrary, OnlineProvider.GoogleBooks), Book("a.epub", new BookMetadata { Title = "Dune", Authors = ["Frank Herbert"] }))).Values.Single();
        Assert.Equal(("소설", "SF"), (result.Classification.Genre, result.Classification.SubGenre));
        var request = Assert.Single(_web.Requests);
        Assert.Equal("www.googleapis.com", request.RequestUri!.Host);
        Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("X-Goog-Api-Key")));
        Assert.DoesNotContain(Secret, request.RequestUri.AbsoluteUri);
    }

    [Fact]
    public async Task Novel_of_unknown_kind_is_split_by_country_and_marked()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("채식주의자", "한강 지음", "813.7", "", "03810", "")));
        var result = (await Classify(Stage(OnlineProvider.NationalLibrary), Book("채식주의자 - 한강.epub"))).Values.Single();
        Assert.Equal(("소설", "한국소설", Confidence.Low), (result.Classification.Genre, result.Classification.SubGenre, result.Classification.Confidence));
        Assert.True(result.NeedsReview);
    }

    [Fact]
    public async Task Volumes_are_asked_once()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("토지", "박경리 지음", "813.6", "", "", "1")));
        var result = await Classify(Stage(OnlineProvider.NationalLibrary), Book("토지 1.epub"), Book("토지 2.epub"), Book("토지 3.epub"));
        Assert.Single(_web.Requests);
        Assert.All(result.Values, x => Assert.Equal("소설", x.Classification.Genre));
    }

    // ── 시리즈(R18) ──

    [Fact]
    public async Task Doubtful_numbers_become_a_series_when_volumes_exist()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("미움받을 용기", "기시미 이치로 지음", "189", "", "", "1"), ("미움받을 용기", "기시미 이치로 지음", "189", "", "", "2")));
        BookItem[] books = [Book("미움받을 용기.epub"), Book("미움받을 용기 2.epub")];
        Assert.All((await Classify(null, books)).Values, x => Assert.Null(x.Series));
        var result = await Classify(Stage(OnlineProvider.NationalLibrary), books);
        Assert.All(result.Values, x => Assert.Equal("미움받을 용기", x.Series));
    }

    [Fact]
    public async Task Number_that_is_the_title_is_settled()
    {
        _web.Reply = _ => (HttpStatusCode.OK, National(("1984", "조지 오웰 지음", "843.5", "", "", "")));
        var result = (await Classify(Stage(OnlineProvider.NationalLibrary), Book("a.epub", new BookMetadata { Title = "1984", Authors = ["조지 오웰"] }))).Values.Single();
        Assert.Null(result.Series);
        Assert.Equal("소설", result.Classification.Genre);
    }

    // ── 실패 ──

    [Theory]
    [InlineData(OnlineProvider.NationalLibrary, 200, """{"RESULT":"ERROR","ERR_CODE":"011","ERR_MESSAGE":"유효하지 않은 인증키 값입니다."}""", ProviderFailure.InvalidKey)]
    [InlineData(OnlineProvider.NationalLibrary, 200, """{"RESULT":"ERROR","ERR_CODE":"000"}""", ProviderFailure.Temporary)]
    [InlineData(OnlineProvider.NationalLibrary, 200, "<html>점검 중</html>", ProviderFailure.Temporary)]
    [InlineData(OnlineProvider.NationalLibrary, 302, "", ProviderFailure.Temporary)]
    [InlineData(OnlineProvider.Data4Library, 200, """{"response":{"errCode":"authErr","error":"인증정보가 일치하지 않습니다."}}""", ProviderFailure.InvalidKey)]
    [InlineData(OnlineProvider.Data4Library, 200, """{"response":{"error":"1일 500건 이상 요청 시 IP 등록이 필요합니다."}}""", ProviderFailure.LimitReached)]
    [InlineData(OnlineProvider.GoogleBooks, 400, """{"error":{"code":400,"details":[{"reason":"API_KEY_INVALID"}]}}""", ProviderFailure.InvalidKey)]
    [InlineData(OnlineProvider.GoogleBooks, 429, """{"error":{"message":"Quota exceeded for quota metric 'Queries' and limit 'Queries per day'"}}""", ProviderFailure.LimitReached)]
    [InlineData(OnlineProvider.GoogleBooks, 429, """{"error":{"errors":[{"reason":"rateLimitExceeded"}]}}""", ProviderFailure.TooFast)]
    [InlineData(OnlineProvider.GoogleBooks, 503, "", ProviderFailure.Temporary)]
    public async Task Failures_are_told_apart(OnlineProvider provider, int status, string body, ProviderFailure expected)
    {
        _web.Reply = _ => ((HttpStatusCode)status, body);
        var error = await Assert.ThrowsAsync<ProviderException>(() => _client.CheckKeyAsync(provider, Secret, Ct));
        Assert.Equal(expected, error.Failure);
        Assert.DoesNotContain(Secret, error.ToString());
    }

    [Fact]
    public async Task Broken_connection_does_not_stop_offline_classification()
    {
        _web.Reply = x => throw new HttpRequestException(HttpRequestError.NameResolutionError, $"실패 {x.RequestUri}");
        var stage = Stage(OnlineProvider.NationalLibrary, OnlineProvider.GoogleBooks);
        var result = await Classify(stage, Book("모름.epub"), Book("Unknown Book.epub"), Book("판타지.epub", new BookMetadata { Subjects = ["판타지"] }));
        Assert.Equal(3, result.Count);
        Assert.Equal("판타지", result["판타지.epub"].Classification.SubGenre);
        Assert.Contains("연결할 수 없습니다", stage.Report);
        Assert.Contains("2권", stage.Report);
        Assert.DoesNotContain(Secret, stage.Report);
        await Assert.ThrowsAsync<ProviderException>(() => _client.CheckKeyAsync(OnlineProvider.NationalLibrary, Secret, Ct));
    }

    [Fact]
    public async Task Wrong_key_stops_only_that_service()
    {
        _web.Reply = x => x.RequestUri!.Host.Contains("nl.go.kr") ? (HttpStatusCode.OK, """{"RESULT":"ERROR","ERR_CODE":"011"}""")
            : (HttpStatusCode.OK, """{"response":{"docs":[{"doc":{"bookname":"가나다 이야기","authors":"","class_no":"911"}},{"doc":{"bookname":"라마바 이야기","authors":"","class_no":"594"}}]}}""");
        var stage = Stage(OnlineProvider.NationalLibrary, OnlineProvider.Data4Library);
        var result = await Classify(stage, Book("가나다 이야기.epub"), Book("라마바 이야기.epub"));
        Assert.Equal(["역사", "취미·실용"], result.Values.Select(x => x.Classification.Genre).Order());
        Assert.Single(_web.Requests, x => x.RequestUri!.Host.Contains("nl.go.kr"));
        Assert.Contains("인증키", stage.Report);
    }

    [Fact]
    public async Task Reaching_the_limit_stops_and_continues_later()
    {
        _web.Reply = x => (HttpStatusCode.OK, National((Uri.UnescapeDataString(x.RequestUri!.Query).Split("title=")[1].Split('&')[0], "", "911", "", "", "")));
        BookItem[] books = [Book("가가가 이야기.epub"), Book("나나나 이야기.epub"), Book("다다다 이야기.epub")];
        OnlineOptions Limit(int value) => new() { Limits = new Dictionary<OnlineProvider, int> { [OnlineProvider.NationalLibrary] = value } };

        var stage = Stage(Limit(2), OnlineProvider.NationalLibrary);
        Assert.Equal(2, (await Classify(stage, books)).Values.Count(x => x.Classification.Genre == "역사"));
        Assert.Contains("한도", stage.Report);
        Assert.Contains("1권", stage.Report);

        stage = Stage(Limit(10), OnlineProvider.NationalLibrary);
        Assert.Equal(3, (await Classify(stage, books)).Values.Count(x => x.Classification.Genre == "역사"));
        Assert.Equal("", stage.Report);
        Assert.Equal(3, _web.Requests.Count); // 앞에서 찾은 두 권은 다시 묻지 않는다.
    }

    [Fact]
    public async Task Limit_told_by_the_service_is_remembered_until_unblocked()
    {
        _web.Reply = _ => (HttpStatusCode.OK, """{"response":{"error":"1일 500건 이상 요청 시 IP 등록이 필요합니다."}}""");
        await Classify(Stage(OnlineProvider.Data4Library), Book("가가가 이야기.epub"));
        await Classify(Stage(OnlineProvider.Data4Library), Book("가가가 이야기.epub"));
        Assert.Single(_web.Requests);
        _store.Unblock(OnlineProvider.Data4Library);
        await Classify(Stage(OnlineProvider.Data4Library), Book("가가가 이야기.epub"));
        Assert.Equal(2, _web.Requests.Count);
    }

    [Fact]
    public async Task Failed_requests_are_not_saved_as_missing()
    {
        _web.Reply = _ => (HttpStatusCode.InternalServerError, "");
        await Classify(Stage(OnlineProvider.NationalLibrary), Book("가가가 이야기.epub"));
        _web.Reply = _ => (HttpStatusCode.OK, National(("가가가 이야기", "", "911", "", "", "")));
        Assert.Equal("역사", (await Classify(Stage(OnlineProvider.NationalLibrary), Book("가가가 이야기.epub"))).Values.Single().Classification.Genre);
    }

    [Fact]
    public async Task User_can_stop_asking_and_keep_the_result()
    {
        using var stop = new CancellationTokenSource();
        _web.Reply = _ =>
        {
            stop.Cancel();
            return (HttpStatusCode.OK, National(("가가가 이야기", "", "911", "", "", "")));
        };
        var stage = Stage(new OnlineOptions { Stop = stop.Token }, OnlineProvider.NationalLibrary);
        var result = await Classify(stage, Book("가가가 이야기.epub"), Book("나나나 이야기.epub"), Book("다다다 이야기.epub"));
        Assert.Equal(3, result.Count);
        Assert.Single(_web.Requests);
        Assert.Contains("마치지 못한 책", stage.Report);
    }

    // ── 보내는 정보와 키 ──

    [Fact]
    public async Task Only_isbn_title_and_author_are_sent()
    {
        var book = Book("비밀파일명.epub", new BookMetadata
        {
            Title = "하늘의 별", Authors = ["김철수"], Isbn = Isbn, Publisher = "비밀출판사", Subjects = ["비밀주제"],
        });
        _web.Reply = x => x.RequestUri!.Host.Contains("data4library") ? (HttpStatusCode.OK, """{"response":{"docs":[]}}""")
            : x.RequestUri.Host.Contains("googleapis") ? (HttpStatusCode.OK, """{"totalItems":0}""") : (HttpStatusCode.OK, """{"TOTAL_COUNT":"0"}""");
        await Classify(Stage(OnlineProvider.NationalLibrary, OnlineProvider.Data4Library), book);
        await Classify(Stage(OnlineProvider.GoogleBooks), book);

        Assert.Equal(6, _web.Requests.Count);
        string[] allowed = ["cert_key", "result_style", "page_no", "page_size", "authKey", "format", "pageNo", "pageSize", "isbn", "isbn13", "title", "author", "q", "maxResults", "printType", "fields"];
        foreach (var request in _web.Requests)
        {
            Assert.Equal((HttpMethod.Get, "https", (HttpContent?)null), (request.Method, request.RequestUri!.Scheme, request.Content));
            Assert.All(request.RequestUri.Query.TrimStart('?').Split('&'), x => Assert.Contains(x.Split('=')[0], allowed));
            Assert.Equal("BookDen/1.0", request.Headers.UserAgent.ToString());
            Assert.All(request.Headers, x => Assert.Contains(x.Key, new[] { "User-Agent", "X-Goog-Api-Key" }));
        }
        Assert.All(_web.Urls, x => Assert.DoesNotContain("비밀", x));
    }

    [Fact]
    public async Task Nothing_is_sent_without_the_online_stage()
    {
        await Classify(null, Book("모름.epub"));
        await Classify(new OnlineStage(_client, _store, new OnlineOptions { SavedOnly = true }), Book("모름.epub"));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task Key_is_encrypted_and_never_written_elsewhere()
    {
        var data = _temp.At("data");
        var keys = new KeyStore(data);
        keys.Save(OnlineProvider.NationalLibrary, Secret + " ");
        keys.Save(OnlineProvider.GoogleBooks, "other");
        Assert.Equal(Secret, new KeyStore(data).Load()[OnlineProvider.NationalLibrary]);

        new SettingsStore(data).Save(new AppSettings { UseOnline = true });
        _web.Reply = _ => (HttpStatusCode.OK, National(("가가가 이야기", "", "911", "", "", "")));
        await Classify(Stage(OnlineProvider.NationalLibrary), Book("가가가 이야기.epub"));
        foreach (var file in Directory.GetFiles(data))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
                Assert.True(copy.ToArray().AsSpan().IndexOf(encoding.GetBytes(Secret)) < 0, file);
        }

        keys.Save(OnlineProvider.NationalLibrary, null);
        Assert.Equal([OnlineProvider.GoogleBooks], keys.Load().Keys);
        keys.Save(OnlineProvider.GoogleBooks, null);
        Assert.False(File.Exists(Path.Combine(data, "keys.dat")));
    }

    [Fact]
    public void Damaged_key_file_is_treated_as_empty()
    {
        _temp.Write("data/keys.dat", [1, 2, 3]);
        Assert.Empty(new KeyStore(_temp.At("data")).Load());
    }

    [Fact]
    public void Online_settings_are_kept()
    {
        var store = new SettingsStore(_temp.At("data"));
        Assert.False(store.Load().UseOnline);
        store.Save(new AppSettings { UseOnline = true, OnlineLimits = new Dictionary<OnlineProvider, int> { [OnlineProvider.Data4Library] = 30000 } });
        Assert.True(store.Load().UseOnline);
        Assert.Equal(30000, store.Load().OnlineLimits[OnlineProvider.Data4Library]);
    }
}
