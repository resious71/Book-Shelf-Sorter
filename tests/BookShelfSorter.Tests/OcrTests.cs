using System.Net;
using System.Text;
using BookShelfSorter.Core.Ai;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Ocr;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

public sealed class OcrTests : IDisposable
{
    private const string BodyText = "그날 밤 아무도 모르게 비밀 편지를 태웠다";
    private readonly TempFolder _temp = new();
    private readonly FakeWeb _web = new();
    private readonly FakeOcr _ocr = new();
    private readonly OnlineClient _client;

    public OcrTests() => _client = new OnlineClient(_web);

    public void Dispose()
    {
        _client.Dispose();
        _temp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeWeb : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];
        public string Reply { get; set; } = """{"TOTAL_COUNT":"0","docs":[]}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Sent) Sent.Add(Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri.Replace('+', ' ')) + "\n" + request.Headers + "\n" + System.Text.RegularExpressions.Regex.Unescape(body.Replace("\\\"", "'")));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FakeOcr : IOcrEngine
    {
        public bool IsAvailable { get; set; } = true;
        public List<OcrLine[]> Pages { get; } = [];
        public int Read { get; private set; }
        public Exception? Error { get; set; }

        public async IAsyncEnumerable<IReadOnlyList<OcrLine>> ReadPagesAsync(string path, int maxPages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            if (Error is not null) throw Error;
            foreach (var page in Pages.Take(maxPages))
            {
                ct.ThrowIfCancellationRequested();
                Read++;
                yield return page;
            }
        }
    }

    private static OcrLine[] Cover(string title, string author) => [new("민음 클래식", 10, 20), new(title, 200, 90), new(author, 500, 30)];
    private static OcrLine[] Prose(int lines = 25) => [.. Enumerable.Range(0, lines).Select(i => new OcrLine(BodyText, i * 40, 24))];

    private BookItem Scan(string file, string pageText = "")
    {
        var path = _temp.Write("books\\" + file, SampleBooks.Pdf(6, pageText: pageText));
        var info = new FileInfo(path);
        return new(new ScannedBook { FullPath = path, Extension = ".pdf", Size = info.Length, LastWriteTimeUtc = info.LastWriteTimeUtc, Status = BookStatus.Ready, Metadata = BookMetadata.Empty });
    }

    private static string Found(string title, string author, string kdc, string isbn = "9788937460777") =>
        $$"""{"TOTAL_COUNT":"1","PAGE_NO":"1","docs":[{"TITLE":"{{title}}","VOL":"","AUTHOR":"{{author}}","EA_ISBN":"{{isbn}}","EA_ADD_CODE":"","KDC":"{{kdc}}","SERIES_TITLE":"","SERIES_NO":""}]}""";

    private async Task<(ClassifiedBook Book, string Report)> Classify(BookItem book, bool savedOnly = false, IAutoStage? last = null)
    {
        var data = _temp.At("data");
        var online = new OnlineStage(_client, new OnlineStore(data), new OnlineOptions
        {
            Keys = new Dictionary<OnlineProvider, string> { [OnlineProvider.NationalLibrary] = "key" }, Interval = TimeSpan.Zero, RetryDelay = TimeSpan.Zero, SavedOnly = savedOnly,
        });
        var ocr = new OcrStage(_ocr, online, new OcrStore(data), savedOnly: savedOnly);
        var service = new ClassificationService(new CorrectionStore(data), [new FileInfoStage()]);
        return ((await service.ClassifyAsync([book], new AppSettings(), null, Ct, null, last is null ? [online, ocr] : [online, ocr, last])).Single(), ocr.Report);
    }

    [Fact]
    public async Task Scanned_cover_is_read_and_looked_up()
    {
        _ocr.Pages.AddRange([Cover("코 스 모 스", "칼 세이건 지음"), Prose()]);
        var book = Scan("scan_0001.pdf");
        _web.Reply = Found("코스모스", "칼 세이건", "443.1");
        var (result, _) = await Classify(book);
        Assert.Equal("과학", result.Classification.Genre);
        Assert.Equal(ClassificationMethod.Ocr, result.Classification.Method);
        Assert.Contains("OCR", result.Classification.Basis);

        // 다시 분류할 때는 읽지도 보내지도 않는다.
        var (read, sent) = (_ocr.Read, _web.Sent.Count);
        Assert.Equal("과학", (await Classify(book, savedOnly: true)).Book.Classification.Genre);
        Assert.Equal((read, sent), (_ocr.Read, _web.Sent.Count));
    }

    [Fact]
    public async Task Title_page_is_used_when_the_cover_is_a_picture()
    {
        _ocr.Pages.AddRange([[], Cover("코스모스", "칼 세이건 지음"), Prose()]);
        _web.Reply = Found("코스모스", "칼 세이건", "443.1");
        Assert.Equal("과학", (await Classify(Scan("scan_0006.pdf"))).Book.Classification.Genre);
        Assert.Equal(2, _ocr.Read);
    }

    [Fact]
    public async Task Isbn_stops_reading()
    {
        _ocr.Pages.AddRange([Prose(), [new("ISBN 978 - 89 - 374 - 6077 - 7", 10, 20)], Prose()]);
        _web.Reply = Found("1984", "조지 오웰", "843.5");
        var (result, _) = await Classify(Scan("scan_0002.pdf"));
        Assert.Equal(2, _ocr.Read);
        Assert.Equal("소설", result.Classification.Genre);
        Assert.Contains(_web.Sent, x => x.Contains("9788937460777"));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 5)]
    public async Task Text_read_by_ocr_never_leaves_the_pc(bool hasCover, int pages)
    {
        _ocr.Pages.AddRange([hasCover ? [.. Cover("달빛 도서관", "홍길동 지음"), new("추천사 비밀 문장", 700, 28)] : Prose(2), Prose(), Prose(3), Prose(1), [new("그날 밤 쪽지", 1, 90), new("작은 글씨", 200, 20)]]);
        using var aiWeb = new FakeWeb { Reply = "{}" };
        using var ai = new AiClient(aiWeb, TimeSpan.Zero);
        var stage = new AiStage(ai, new AiStore(_temp.At("data")), new AiOptions { Key = "k", MonthlyLimit = 5_000_000, Confirm = _ => Task.FromResult(true) });
        await Classify(Scan("scan_0003.pdf"), last: stage);

        Assert.Equal(pages, _ocr.Read);
        Assert.Equal(hasCover, _web.Sent.Any(x => x.Contains("달빛 도서관")));
        Assert.NotEmpty(aiWeb.Sent);
        foreach (var hidden in new[] { "그날 밤", "쪽지", "추천사", "비밀 문장", "작은 글씨", "홍길동", "민음" })
        {
            Assert.DoesNotContain(_web.Sent, x => x.Contains(hidden));
            Assert.DoesNotContain(aiWeb.Sent, x => x.Contains(hidden));
        }
        // AI에는 OCR로 찾은 제목도 보내지 않는다.
        Assert.DoesNotContain(aiWeb.Sent, x => x.Contains("달빛"));
        // PC에도 본문은 남기지 않는다.
        foreach (var file in Directory.EnumerateFiles(_temp.At("data"), "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            Assert.DoesNotContain("편지", Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public void Prose_is_never_taken_as_a_title()
    {
        foreach (var page in new[] { Prose(), Prose(5), Prose(2), Prose(1), [new(BodyText + ".", 1, 90), new("12", 900, 20)] }) Assert.Equal("", CoverText.ReadCover(page).Title);
        Assert.Equal("", CoverText.ReadCover([]).Title);
        Assert.Equal("", CoverText.ReadCover([new("ISBN 978-89-374-6077-7", 10, 90)]).Title);
        Assert.Equal("", CoverText.ReadCover([new("2024", 10, 90)]).Title);
        var (title, authors) = CoverText.ReadCover(Cover("미움받을 용기", "기시미 이치로"));
        Assert.Equal("미움받을 용기", title);
        Assert.Equal("Clean Code", CoverText.ReadCover(Cover("CIean Code", "Robert C. Martin")).Title);
        Assert.Contains("기시미이치로", authors);
    }

    [Fact]
    public async Task Other_books_are_not_read()
    {
        _ocr.Pages.Add(Cover("코스모스", "칼 세이건"));
        await Classify(Scan("text.pdf", pageText: new string('a', 80)));
        Assert.Equal(0, _ocr.Read);
        var cloud = Scan("cloud.pdf");
        await Classify(new BookItem(cloud.Book with { Status = BookStatus.CloudOnly }));
        await Classify(new BookItem(Scan("known.pdf").Book with { Metadata = new BookMetadata { Subjects = ["판타지"] } }));
        Assert.Equal(0, _ocr.Read);
    }

    [Fact]
    public async Task Missing_korean_ocr_is_explained()
    {
        _ocr.IsAvailable = false;
        var (result, report) = await Classify(Scan("scan_0004.pdf"));
        Assert.Null(result.Classification.Genre);
        Assert.Contains("한국어", report);
    }

    [Fact]
    public async Task Unreadable_pdf_is_reported_and_tried_again()
    {
        _ocr.Error = new System.Runtime.InteropServices.COMException("x");
        var book = Scan("scan_0005.pdf");
        Assert.Contains("1권", (await Classify(book)).Report);
        _ocr.Error = null;
        _ocr.Pages.Add(Cover("코스모스", "칼 세이건"));
        Assert.Equal("", (await Classify(book)).Report);
        Assert.Equal(1, _ocr.Read);
    }

    [Fact]
    public async Task Windows_reads_several_books_at_once()
    {
        var ocr = new WindowsOcr();
        Assert.SkipUnless(ocr.IsAvailable, "이 PC에 한국어 OCR이 없습니다.");
        var paths = Enumerable.Range(0, 6).Select(i => _temp.Write($"{i}.pdf", SampleBooks.Pdf(3, pageText: "Cosmos"))).ToList();
        var pages = 0;
        await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = Ct }, async (path, ct) =>
        {
            await foreach (var _ in ocr.ReadPagesAsync(path, 3, ct)) Interlocked.Increment(ref pages);
        });
        Assert.Equal(18, pages);
    }

    [Fact]
    public async Task Windows_reads_a_drawn_page()
    {
        var ocr = new WindowsOcr();
        Assert.SkipUnless(ocr.IsAvailable, "이 PC에 한국어 OCR이 없습니다.");
        var path = _temp.Write("a.pdf", Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(SampleBooks.Pdf(3, pageText: "Cosmos")).Replace("/F1 12 Tf 50", "/F1 72 Tf 50")));
        var pages = 0;
        await foreach (var lines in ocr.ReadPagesAsync(path, 2, Ct))
        {
            pages++;
            Assert.Contains(lines, x => x.Text.Contains("Cosmos", StringComparison.OrdinalIgnoreCase));
        }
        Assert.Equal(2, pages);
        File.Delete(path); // 파일을 붙잡고 있지 않다.
    }
}
