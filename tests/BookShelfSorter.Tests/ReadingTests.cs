using System.IO.Compression;
using System.Text;
using BookShelfSorter.Core.Reading;
using BookShelfSorter.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Tests;

/// <summary>독서대에서 책을 펼치고(R98, R99), 읽던 곳과 이력을 남긴다(R101~R103). 모두 직접 만든 파일이다.</summary>
public sealed class ReadingTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private readonly TempFolder _temp = new();
    private readonly ReadingStore _store;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ReadingTests() => _store = new ReadingStore(_temp.At("data"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            foreach (var (name, data) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        return buffer.ToArray();
    }

    private static byte[] Epub(string manifest, string spine, params (string Name, string Text)[] files) => Zip([
        ("mimetype", "application/epub+zip"u8.ToArray()),
        ("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OPS/book.opf"/></rootfiles></container>"""u8.ToArray()),
        ("OPS/book.opf", Encoding.UTF8.GetBytes($"""<package xmlns="http://www.idpf.org/2007/opf"><metadata/><manifest>{manifest}</manifest>{spine}</package>""")),
        ("OPS/img/그림 1.png", Png),
        .. files.Select(x => (x.Name, Encoding.UTF8.GetBytes(x.Text)))]);

    private async Task<BookContent> Open(string name, byte[] data) => await BookContent.OpenAsync(_temp.Write(name, data), Ct);

    private static async Task<string> Page(BookContent book, string path) => Encoding.UTF8.GetString((await book.GetAsync(path, 800, Ct))!.Data);

    // ── 형식별로 펼치기 ──

    [Fact]
    public async Task Epub_keeps_the_order_of_the_spine_and_reads_the_contents()
    {
        using var book = await Open("a.epub", Epub(
            """<item id="b" href="text/b.xhtml" media-type="application/xhtml+xml"/><item id="a" href="text/a.xhtml" media-type="application/xhtml+xml"/><item id="n" href="nav.xhtml" properties="nav"/><item id="i" href="img/%EA%B7%B8%EB%A6%BC%201.png" media-type="image/png"/>""",
            """<spine><itemref idref="a"/><itemref idref="b"/><itemref idref="missing"/></spine>""",
            ("OPS/text/a.xhtml", "<html><body><p>첫 장</p></body></html>"), ("OPS/text/b.xhtml", "<html><body><p>둘째 장</p></body></html>"),
            ("OPS/nav.xhtml", """<html><body><nav epub:type="toc" xmlns:epub="http://www.idpf.org/2007/ops"><ol><li><a href="text/a.xhtml">하나</a><ol><li><a href="text/a.xhtml#s2">하나의 둘</a></li></ol></li><li><span>묶음</span></li><li><a href="text/b.xhtml">둘</a></li></ol></nav></body></html>""")));

        Assert.Equal(ReadKind.Flow, book.Kind);
        Assert.Equal(["OPS/text/a.xhtml", "OPS/text/b.xhtml"], book.Chapters.Select(x => x.Path));
        Assert.Equal([new("하나", 0, "OPS/text/a.xhtml", ""), new("하나의 둘", 1, "OPS/text/a.xhtml", "s2"), new("묶음", 0, "", ""), new("둘", 0, "OPS/text/b.xhtml", "")], await book.GetHeadingsAsync(Ct));
        Assert.Contains("첫 장", await Page(book, "OPS/text/a.xhtml"));
        Assert.Equal("image/png", (await book.GetAsync("OPS/img/그림 1.png", 800, Ct))!.Type);
        Assert.Null(await book.GetAsync("OPS/none.xhtml", 800, Ct));
        Assert.Null(await book.GetAsync("../../secret.txt", 800, Ct));
    }

    [Fact]
    public async Task Epub_reads_old_contents_and_right_to_left_direction()
    {
        using var book = await Open("a.epub", Epub(
            """<item id="a" href="a.xhtml"/><item id="t" href="toc.ncx" media-type="application/x-dtbncx+xml"/>""", """<spine toc="t" page-progression-direction="rtl"><itemref idref="a"/></spine>""",
            ("OPS/a.xhtml", "<p>글</p>"), ("OPS/toc.ncx", """<ncx><navMap><navPoint><navLabel><text>첫째</text></navLabel><content src="a.xhtml#x"/></navPoint></navMap></ncx>""")));

        Assert.True(book.IsRightToLeft);
        Assert.Equal([new("첫째", 0, "OPS/a.xhtml", "x")], await book.GetHeadingsAsync(Ct));
    }

    [Fact]
    public async Task Epub_page_loses_scripts_and_redirects_but_keeps_the_text()
    {
        using var book = await Open("a.epub", Epub("""<item id="a" href="a.xhtml"/>""", """<spine><itemref idref="a"/></spine>""", ("OPS/a.xhtml", """
            <?xml version="1.0" encoding="utf-8"?><!DOCTYPE html [<!ENTITY nbsp " ">]><html><head><title/><base href="https://example.com/"/><meta http-equiv="refresh" content="0;url=https://example.com"/>
            <script>alert("나쁨")</script></head><body><a id="empty"/><p>1 < 2 & 안녕<br/>끝</p><SCRIPT src="x.js"></SCRIPT><script src="y.js"/><p title="a > b">뒤</p></body></html>
            """)));
        var html = await Page(book, "OPS/a.xhtml");

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.com", html);
        Assert.Contains("<title></title>", html);
        Assert.Contains("""<a id="empty"></a><p>1 < 2 & 안녕<br>끝</p>""", html);
        Assert.Contains("""<p title="a > b">뒤</p>""", html);
    }

    [Fact]
    public async Task Text_is_split_at_headings()
    {
        var body = string.Join("\r\n", Enumerable.Repeat("바람이 불고 나뭇잎이 흔들렸다. <그리고> 아무 일도 없었다.", 30));
        using var book = await Open("a.txt", Encoding.UTF8.GetBytes($"머리말\r\n{body}\r\n제1장 시작\r\n{body}\r\n제 2 장 끝\r\n{body}"));

        Assert.Equal(3, book.Chapters.Count);
        Assert.Equal(["제1장 시작", "제 2 장 끝"], (await book.GetHeadingsAsync(Ct)).Select(x => x.Title));
        Assert.Contains("&lt;그리고&gt;", await Page(book, book.Chapters[1].Path));
    }

    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16", false)]
    [InlineData("utf-16BE", true)]
    [InlineData("ks_c_5601-1987", false)]
    public async Task Text_encoding_is_recognized(string name, bool hasMark)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(name);
        const string text = "옛날 옛적 어느 마을에 나이 많은 등대지기가 살고 있었습니다. 그는 날마다 바다를 바라보았습니다.\n";
        using var book = await Open("a.txt", [.. hasMark ? encoding.GetPreamble() : [], .. encoding.GetBytes(text)]);

        Assert.Contains("<p>옛날 옛적 어느 마을에", await Page(book, book.Chapters[0].Path));
    }

    [Fact]
    public async Task Fb2_makes_one_chapter_per_section_with_images_and_notes()
    {
        using var book = await Open("a.fb2", Encoding.UTF8.GetBytes($"""
            <FictionBook xmlns:l="http://www.w3.org/1999/xlink"><description/><body><section><title><p>첫째</p></title><p>글<a l:href="#n1">[1]</a></p><image l:href="#p.png"/></section>
            <section><title><p>둘째</p></title><p>1 &lt; 2</p></section></body><body name="notes"><section id="n1"><p>각주</p></section></body><binary id="p.png">{Convert.ToBase64String(Png)}</binary></FictionBook>
            """));

        Assert.Equal(3, book.Chapters.Count);
        Assert.Equal(["첫째", "둘째"], (await book.GetHeadingsAsync(Ct)).Select(x => x.Title));
        var first = await Page(book, book.Chapters[0].Path);
        Assert.Contains("href=\"#n1\"", first);
        Assert.Contains("../i/p.png", first);
        Assert.Contains("1 &lt; 2", await Page(book, book.Chapters[1].Path));
        Assert.Contains("id=\"n1\"", await Page(book, book.Chapters[2].Path));
        Assert.Equal(Png, (await book.GetAsync("i/p.png", 800, Ct))!.Data);
    }

    [Fact]
    public async Task Comic_pages_are_in_number_order()
    {
        byte[] Picture(byte mark) => [0xFF, 0xD8, 0xFF, mark];
        using var book = await Open("a.cbz", Zip(("2권/1.jpg", Picture(3)), ("1권/10.jpg", Picture(2)), ("1권/2.jpg", Picture(1)), ("__MACOSX/1권/._2.jpg", Picture(9)), ("Thumbs.db", [1]),
            ("ComicInfo.xml", "<ComicInfo><Manga>YesAndRightToLeft</Manga></ComicInfo>"u8.ToArray())));

        Assert.Equal((ReadKind.Fixed, 3, true), (book.Kind, book.Chapters.Count, book.IsRightToLeft));
        for (var i = 0; i < 3; i++) Assert.Equal(Picture((byte)(i + 1)), (await book.GetAsync($"i/{i}", 800, Ct))!.Data);
        Assert.Equal(["1권", "2권"], (await book.GetHeadingsAsync(Ct)).Select(x => x.Title));
        Assert.Null(await book.GetAsync("i/3", 800, Ct));
    }

    [Fact]
    public async Task Pdf_draws_pages_with_their_text()
    {
        using var book = await Open("a.pdf", SampleBooks.Pdf(3, pageText: "Lighthouse"));

        Assert.Equal((ReadKind.Fixed, 3), (book.Kind, book.Chapters.Count));
        var small = await book.GetAsync("i/1?w=200".Split('?')[0], 200, Ct);
        var large = await book.GetAsync("i/1", 1600, Ct);
        Assert.StartsWith("image/", small!.Type);
        Assert.True(large!.Data.Length > small.Data.Length);
        Assert.NotNull(await book.GetAsync(book.Chapters[2].Path, 800, Ct));
        Assert.Contains("Lighthouse", Encoding.UTF8.GetString((await book.GetAsync("t/1", 800, Ct))!.Data));
        Assert.Null(await book.GetAsync("i/3", 800, Ct));
    }

    [Theory]
    [InlineData("drm.epub")]
    [InlineData("broken.epub")]
    [InlineData("locked.pdf")]
    [InlineData("broken.pdf")]
    [InlineData("empty.cbz")]
    [InlineData("empty.txt")]
    [InlineData("other.fb2")]
    [InlineData("book.mobi")]
    public async Task Unreadable_book_is_refused_and_the_file_is_released(string name)
    {
        var path = _temp.Write(name, name switch
        {
            "drm.epub" => Epub("""<item id="a" href="a.xhtml"/>""", """<spine><itemref idref="a"/></spine>""", ("OPS/a.xhtml", "<p>글</p>"), ("META-INF/rights.xml", "<rights/>")),
            "locked.pdf" => SampleBooks.Pdf(1, encrypted: true),
            "empty.cbz" => Zip(("readme.txt", [1])),
            "empty.txt" => [],
            "other.fb2" => "<html/>"u8.ToArray(),
            _ => "책이 아닌 파일"u8.ToArray(),
        });

        await Assert.ThrowsAsync<UnreadableBookException>(() => BookContent.OpenAsync(path, Ct));
        File.Delete(path); // 붙잡고 있으면 실패한다.
    }

    [Fact]
    public async Task Open_book_does_not_block_moving_the_file()
    {
        var path = _temp.Write("a.epub", Epub("""<item id="a" href="a.xhtml"/>""", """<spine><itemref idref="a"/></spine>""", ("OPS/a.xhtml", "<p>글</p>")));
        using var book = await BookContent.OpenAsync(path, Ct);
        File.Move(path, _temp.At("b.epub"));
        Assert.Contains("글", await Page(book, "OPS/a.xhtml"));
    }

    // ── 읽던 곳과 이력 ──

    [Fact]
    public void Place_is_kept_and_reaching_the_end_moves_the_book_to_finished()
    {
        var path = _temp.Write("a.txt", [1, 2, 3]);
        var book = _store.Open(path, "제목", "저자");
        Assert.True(book is { IsReading: true, Progress: 0, Place: "", Finished: null });

        _store.SavePlace(book.Id, "여기", 0.4, false);
        Assert.Equal(("여기", 0.4, true), (_store.Open(path, "제목", "저자") is var again ? (again.Place, again.Progress, again.IsReading) : default));
        Assert.Single(_store.List());

        _store.SavePlace(book.Id, "끝", 1, true);
        var done = _store.Find(book.Id)!;
        Assert.False(done.IsReading);
        Assert.NotNull(done.Finished);

        _store.Restart(book.Id);
        var restarted = _store.Find(book.Id)!;
        Assert.True(restarted is { IsReading: true, Progress: 0, Place: "" });
        Assert.Equal(done.Finished, restarted.Finished);
    }

    [Fact]
    public void Time_is_added_up_by_day()
    {
        var book = _store.Open(_temp.Write("a.txt", [1]), "제목", "");
        var day = new DateTime(2026, 5, 2, 9, 0, 0);
        _store.AddTime(book.Id, TimeSpan.FromMinutes(10), 0, 0.1, day);
        _store.AddTime(book.Id, TimeSpan.FromMinutes(5), 0.1, 0.2, day.AddHours(3));
        _store.AddTime(book.Id, TimeSpan.FromMinutes(1), 0.2, 0.3, day.AddDays(1));

        Assert.Equal([new(day.Date.AddDays(1), TimeSpan.FromMinutes(1), 0.2, 0.3), new(day.Date, TimeSpan.FromMinutes(15), 0, 0.2)], _store.Days(book.Id));
        Assert.Equal(TimeSpan.FromMinutes(16), _store.Find(book.Id)!.Time);
        Assert.Equal(TimeSpan.FromMinutes(1), _store.TimeSince(day.Date.AddDays(1)));
    }

    [Fact]
    public void Moved_book_keeps_its_record()
    {
        var path = _temp.Write("받은 책/a.txt", [1, 2, 3, 4]);
        var book = _store.Open(path, "제목", "");
        _store.SavePlace(book.Id, "여기", 0.5, false);
        var moved = Path.Combine(_temp.Folder("소설"), "a.txt");
        File.Move(path, moved);

        Assert.Equal((book.Id, 0.5), (_store.Open(moved, "제목", "") is var found ? (found.Id, found.Progress) : default));
        Assert.Equal(moved, Assert.Single(_store.List()).Path);
    }

    [Fact]
    public void List_finds_a_moved_book_in_the_saved_library()
    {
        var path = _temp.Write("받은 책/a.txt", [1, 2, 3, 4]);
        _store.Open(path, "제목", "");
        var root = _temp.Folder("서재");
        var moved = Path.Combine(root, "a.txt");
        File.Move(path, moved);
        Assert.Equal(path, Assert.Single(_store.List()).Path);

        using (var db = new SqliteConnection($"Data Source={_temp.At("data/data.sqlite")}"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO library_books VALUES($r,'a.txt',4,$m,0,NULL,'')";
            command.Parameters.AddWithValue("$r", root);
            command.Parameters.AddWithValue("$m", File.GetLastWriteTimeUtc(moved).Ticks);
            command.ExecuteNonQuery();
        }
        Assert.Equal(moved, Assert.Single(_store.List()).Path);
    }

    [Fact]
    public void Copy_of_a_book_has_its_own_record()
    {
        var path = _temp.Write("a.txt", [1, 2, 3, 4]);
        var copy = _temp.At("b.txt");
        File.Copy(path, copy);
        Assert.NotEqual(_store.Open(path, "제목", "").Id, _store.Open(copy, "제목", "").Id);
    }

    [Fact]
    public void Marks_are_changed_and_removed_with_the_record()
    {
        var path = _temp.Write("a.txt", [1]);
        var book = _store.Open(path, "제목", "");
        _store.AddMark(book.Id, new ReadingMark(0, MarkKind.Highlight, 2, 10, 20, 0.5, new string('가', 5000), "", "yellow", default));
        _store.AddMark(book.Id, new ReadingMark(0, MarkKind.Bookmark, 1, 0, 0, 0.2, "글", "", "", default));
        var marks = _store.Marks(book.Id);
        Assert.Equal([MarkKind.Bookmark, MarkKind.Highlight], marks.Select(x => x.Kind));
        Assert.Equal(1000, marks[1].Text.Length);

        _store.ChangeMark(marks[1].Id, "blue", "메모");
        _store.RemoveMark(marks[0].Id);
        Assert.Equal(("blue", "메모"), Assert.Single(_store.Marks(book.Id)) is var mark ? (mark.Color, mark.Memo) : default);

        _store.SetDirection(book.Id, true);
        Assert.True(_store.Find(book.Id)!.IsRightToLeft);
        _store.Remove([book.Id]);
        Assert.Empty(_store.List());
        Assert.Empty(_store.Marks(book.Id));
        Assert.True(File.Exists(path));
    }

    /// <summary>펜으로 쓴 메모(R119).</summary>
    [Fact]
    public void Inks_are_kept_apart_from_marks_and_removed_with_the_record()
    {
        var (path, other) = (_temp.Write("a.txt", [1]), _temp.Write("b.txt", [1, 2]));
        var (book, second) = (_store.Open(path, "제목", ""), _store.Open(other, "다른 책", ""));
        var shape = "{\"g\":null,\"p\":[" + string.Join(',', Enumerable.Range(0, 4000)) + "]}";
        _store.AddInk(book.Id, new ReadingInk(0, 2, 10, 0.5, new string('가', 5000), "red", shape, default));
        _store.AddInk(book.Id, new ReadingInk(0, 1, 30, 0.2, "글", "blue", "{}", default));
        _store.AddInk(second.Id, new ReadingInk(0, 0, 0, 0, "", "black", "{}", default));

        var inks = _store.Inks(book.Id);
        Assert.Equal([1, 2], inks.Select(x => x.Chapter));
        Assert.Equal(("red", shape, 1000), (inks[1].Color, inks[1].Path, inks[1].Text.Length)); // 모양은 길어도 자르지 않는다.
        Assert.Empty(_store.Marks(book.Id));
        Assert.Empty(_store.Log().Marks);

        _store.RemoveInks([inks[0].Id]);
        Assert.Equal(inks[1].Id, Assert.Single(_store.Inks(book.Id)).Id);
        _store.Remove([book.Id]);
        Assert.Empty(_store.Inks(book.Id));
        Assert.Single(_store.Inks(second.Id));
        Assert.Equal([1], File.ReadAllBytes(path));
    }

    [Fact]
    public void Nothing_is_created_before_the_first_book()
    {
        Assert.Empty(_store.List());
        Assert.Equal(TimeSpan.Zero, _store.TimeSince(default));
        Assert.False(Directory.Exists(_temp.At("data")));
    }

    [Fact]
    public void Settings_without_reader_use_defaults()
    {
        _temp.Write("set/settings.json", """{"Target":"C:\\책","Reader":null}"""u8.ToArray());
        var settings = new SettingsStore(_temp.At("set")).Load();
        Assert.Equal(new ReaderSettings(), settings.Reader);
    }
}
