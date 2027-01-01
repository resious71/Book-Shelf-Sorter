using System.Net;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>표지 지정(R115)과 온라인 표지 찾기(R116). 모두 지어낸 책이며 인터넷을 쓰지 않는다.</summary>
public sealed class CoverFinderTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    private readonly TempFolder _temp = new();
    private readonly Library _web = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    private sealed class Library : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public Func<Uri, HttpResponseMessage> Reply { get; set; } = _ => new(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(Reply(request.RequestUri!));
        }

        public List<string> Asked => [.. Requests.Select(x => Uri.UnescapeDataString(x.RequestUri!.AbsoluteUri)).Where(x => x.Contains("SearchApi"))];
        public List<string> Pictures => [.. Requests.Select(x => x.RequestUri!.AbsoluteUri).Where(x => !x.Contains("SearchApi"))];
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Picture(byte[]? data = null) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data ?? Jpeg) };
    private static string Docs(params (string Title, string Vol, string Author, string Isbn, string Cover)[] books) => $$"""{"TOTAL_COUNT":"{{books.Length}}","docs":[{{string.Join(',', books.Select(x =>
        $$"""{"TITLE":"{{x.Title}}","VOL":"{{x.Vol}}","AUTHOR":"{{x.Author}}","EA_ISBN":"{{x.Isbn}}","PUBLISHER":"등대","PUBLISH_PREDATE":"20050301","TITLE_URL":"{{x.Cover}}"}"""))}}]}""";

    private ScannedBook Scanned(string file, BookMetadata? metadata = null) => new()
    {
        FullPath = "D:\\비밀 폴더\\" + file, Extension = Path.GetExtension(file), Size = file.Length, LastWriteTimeUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = BookStatus.Ready, Metadata = metadata ?? BookMetadata.Empty,
    };

    private async Task<(string Problem, Dictionary<string, IReadOnlyList<FoundCover>> Found)> Find(int limit, params ScannedBook[] books)
    {
        var found = new Dictionary<string, IReadOnlyList<FoundCover>>();
        using var client = new OnlineClient(_web);
        var problem = await new CoverFinder(client, new OnlineStore(_temp.At("data")), "test-key", limit, TimeSpan.Zero).FindAsync([.. books.Select(x => new BookItem(x))], _ => true, (x, covers) =>
        {
            lock (found) found.Add(x.Book.FileName, covers); // 한 권을 두 번 알리면 예외가 난다.
        }, Ct);
        return (problem, found);
    }

    private static BookMetadata By(string title, string? isbn = null) => BookMetadata.Empty with { Title = title, Authors = ["한바다"], Isbn = isbn };

    [Fact]
    public async Task Volumes_of_a_series_are_asked_once_and_matched_by_volume()
    {
        _web.Reply = x => x.AbsolutePath.EndsWith("SearchApi.do", StringComparison.Ordinal)
            ? Json(Docs(("등대섬 이야기", "1", "한바다 지음", "", "https://www.nl.go.kr/seoji/1.jpg"), ("등대섬 이야기", "2", "한바다 지음", "", "http://seoji.nl.go.kr/2.jpg"),
                ("등대섬 이야기", "3", "한바다 지음", "", ""), ("등대섬 이야기", "1", "다른 사람 지음", "", "https://www.nl.go.kr/seoji/other.jpg")))
            : Picture();
        var (problem, found) = await Find(0, Scanned("등대섬 이야기 01권.epub", By("등대섬 이야기 01권")), Scanned("등대섬 이야기 02권.epub", By("등대섬 이야기 02권")), Scanned("등대섬 이야기 03권.epub", By("등대섬 이야기 03권")));
        Assert.Equal("", problem);
        Assert.Single(_web.Asked);
        Assert.Contains("title=등대섬 이야기&author=한바다", _web.Asked[0]);
        Assert.Equal("등대섬 이야기 1", Assert.Single(found["등대섬 이야기 01권.epub"]).Title);
        var second = Assert.Single(found["등대섬 이야기 02권.epub"]);
        Assert.True(second.IsSure);
        Assert.Equal("한바다 · 등대 · 2005", second.Detail);
        Assert.Empty(found["등대섬 이야기 03권.epub"]); // 표지 주소가 없는 권에 다른 권의 표지를 보여주지 않는다.
        Assert.Equal(["https://seoji.nl.go.kr/2.jpg", "https://www.nl.go.kr/seoji/1.jpg"], _web.Pictures.Order());
    }

    [Fact]
    public async Task Only_title_author_and_isbn_are_sent_and_the_key_is_not_sent_for_pictures()
    {
        _web.Reply = x => x.Query.Contains("isbn=") ? Json(Docs(("등대섬 이야기", "", "한바다", "9788983921987", "https://www.nl.go.kr/a.jpg"))) : x.AbsolutePath.EndsWith(".do", StringComparison.Ordinal) ? Json(Docs()) : Picture();
        var (_, found) = await Find(0, Scanned("내 메모.epub", By("등대섬 이야기", "9788983921987")));
        Assert.Single(found["내 메모.epub"]);
        Assert.Equal(3, _web.Asked.Count); // 제목과 저자, 제목, ISBN 순서로 묻는다.
        Assert.All(_web.Asked, x => Assert.DoesNotContain("비밀", x));
        Assert.All(_web.Asked, x => Assert.DoesNotContain("메모", x));
        Assert.DoesNotContain("test-key", Assert.Single(_web.Pictures));
    }

    [Theory]
    [InlineData("https://image.example.com/a.jpg")]
    [InlineData("https://nl.go.kr.example.com/a.jpg")]
    [InlineData("https://user@www.nl.go.kr/a.jpg")]
    [InlineData("https://www.nl.go.kr:8443/a.jpg")]
    [InlineData("file:///C:/a.jpg")]
    public async Task Pictures_are_loaded_only_from_the_library(string address)
    {
        _web.Reply = x => x.AbsolutePath.EndsWith(".do", StringComparison.Ordinal) ? Json(Docs(("등대섬 이야기", "", "한바다", "", address))) : Picture();
        var (_, found) = await Find(0, Scanned("등대섬 이야기.epub", By("등대섬 이야기")));
        Assert.Empty(found["등대섬 이야기.epub"]);
        Assert.Empty(_web.Pictures);
    }

    [Fact]
    public async Task Redirects_are_followed_only_inside_the_library()
    {
        static HttpResponseMessage Move(string to) => new(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };
        _web.Reply = x => x.AbsolutePath switch { "/old.jpg" => Move("/new.jpg"), "/new.jpg" => Picture(), "/out.jpg" => Move("https://example.com/x.jpg"), "/loop.jpg" => Move("/loop.jpg"), _ => new(HttpStatusCode.NotFound) };
        using var client = new OnlineClient(_web);
        Assert.Equal(Jpeg, await client.LoadCoverAsync("http://seoji.nl.go.kr/old.jpg", Ct));
        Assert.Null(await client.LoadCoverAsync("https://www.nl.go.kr/out.jpg", Ct));
        Assert.Null(await client.LoadCoverAsync("https://www.nl.go.kr/loop.jpg", Ct));
        Assert.DoesNotContain(_web.Requests, x => x.RequestUri!.Host == "example.com");
    }

    [Fact]
    public async Task Broken_pictures_are_skipped_and_every_book_is_reported_once()
    {
        _web.Reply = x => x.AbsolutePath.EndsWith(".do", StringComparison.Ordinal)
            ? Json(x.Query.Contains("isbn=") ? Docs() : Docs(("등대섬 이야기", "", "한바다", "", "https://www.nl.go.kr/page.jpg"))) : Picture("<html>"u8.ToArray());
        var (problem, found) = await Find(0, Scanned("등대섬 이야기.epub", By("등대섬 이야기", "9788983921987")), Scanned("12345678.pdf"));
        Assert.Equal("", problem);
        Assert.All(found.Values, Assert.Empty);
        Assert.Equal(2, found.Count);
    }

    [Fact]
    public async Task Search_stops_at_the_daily_limit()
    {
        _web.Reply = x => x.AbsolutePath.EndsWith(".do", StringComparison.Ordinal) ? Json(Docs(("등대섬 이야기", "", "한바다", "", "https://www.nl.go.kr/a.jpg"))) : Picture();
        var (problem, found) = await Find(1, Scanned("등대섬 이야기.epub", By("등대섬 이야기")), Scanned("고래의 노래.epub", By("고래의 노래")));
        Assert.Contains("한도", problem);
        Assert.Single(_web.Asked);
        Assert.Single(found);
    }

    // ── 지정한 표지 저장 (R115) ──

    [Fact]
    public void Picked_cover_is_kept_outside_the_book_and_follows_it_when_moved()
    {
        var data = _temp.At("data");
        var file = new FileInfo(_temp.Write("책.epub", [1, 2, 3]));
        var book = Scanned("책.epub") with { FullPath = file.FullName, Size = file.Length, LastWriteTimeUtc = file.LastWriteTimeUtc };
        Assert.False(new CoverPickStore(data).Has(book));
        Assert.False(Directory.Exists(data)); // 보기만 할 때는 아무것도 만들지 않는다.
        new CoverPickStore(data).Set([([book], Jpeg)]);
        Assert.Equal(Jpeg, new CoverPickStore(data).Read(book with { FullPath = "E:\\소설\\책.epub" }));
        Assert.False(new CoverPickStore(data).Has(book with { FullPath = _temp.At("다른 책.epub") }));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file.FullName));
        file.Refresh();
        Assert.Equal(book.LastWriteTimeUtc, file.LastWriteTimeUtc);
    }

    [Fact]
    public void Shared_picture_is_stored_once_and_removed_with_its_last_book()
    {
        var (data, store) = (_temp.At("data"), new CoverPickStore(_temp.At("data")));
        string[] Files() => Directory.GetFiles(Path.Combine(data, "covers"));
        var (a, b) = (Scanned("가.epub"), Scanned("나나.epub"));
        store.Set([([a, b], Jpeg)]);
        Assert.Single(Files());
        store.Remove([a]);
        Assert.Null(store.Read(a));
        Assert.Equal(Jpeg, store.Read(b));
        store.Set([([b], [.. Jpeg, 13])]);
        Assert.Single(Files());
        store.Remove([b]);
        Assert.Empty(Files());
        store.Set([([a], Jpeg)]);
        File.Delete(Files()[0]);
        Assert.Null(store.Read(a)); // 그림이 없어져도 책 안의 표지를 보여줄 수 있다.
    }
}
