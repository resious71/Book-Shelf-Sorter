using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>표지가 정해진 자리에 없거나 잘못 적힌 책(R61). 모두 직접 만든 파일이다.</summary>
public sealed class CoverTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private static readonly byte[] Other = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    private readonly TempFolder _temp = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    private Task<byte[]?> Cover(string name, byte[] content, BookStatus status = BookStatus.Ready) => CoverReader.ReadAsync(new ScannedBook
    {
        FullPath = _temp.Write(name, content), Extension = Path.GetExtension(name), Size = content.Length, LastWriteTimeUtc = default, Status = status,
    }, Ct);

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

    private static byte[] Epub(string metadata, string manifest, string rest, params (string Name, byte[] Data)[] files) => Zip([
        ("mimetype", "application/epub+zip"u8.ToArray()),
        ("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""u8.ToArray()),
        ("OEBPS/content.opf", Encoding.UTF8.GetBytes($"""<package xmlns="http://www.idpf.org/2007/opf" version="2.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>책</dc:title>{metadata}</metadata><manifest>{manifest}</manifest>{rest}</package>""")),
        .. files]);

    private const string Page = "<item id=\"p\" href=\"text/p.xhtml\" media-type=\"application/xhtml+xml\"/>", Spine = "<spine><itemref idref=\"p\"/></spine>";
    private static byte[] Html(string body) => Encoding.UTF8.GetBytes($"<html><body>{body}</body></html>");

    // ── 표지 돌리기 (R109) ──

    private ScannedBook Book(string name, byte[] content)
    {
        var file = new FileInfo(_temp.Write(name, content));
        return new ScannedBook { FullPath = file.FullName, Extension = file.Extension, Size = file.Length, LastWriteTimeUtc = file.LastWriteTimeUtc, Status = BookStatus.Ready };
    }

    [Fact]
    public void Turned_cover_is_remembered_and_comes_back_after_four_turns()
    {
        var data = _temp.At("data");
        var (book, other) = (Book("누운 책.epub", [1, 2, 3]), Book("다른 책.epub", [1, 2, 3, 4]));
        Assert.Equal(0, new CoverTurnStore(data).Find(book));
        Assert.False(Directory.Exists(data)); // 보기만 할 때는 아무것도 만들지 않는다.
        foreach (var expected in new[] { 1, 2, 3, 0, 1 })
        {
            new CoverTurnStore(data).Turn(book);
            Assert.Equal(expected, new CoverTurnStore(data).Find(book));
        }
        Assert.Equal(0, new CoverTurnStore(data).Find(other));
        // 크기와 수정한 때가 우연히 같은 다른 책은 돌리지 않는다.
        Assert.Equal(0, new CoverTurnStore(data).Find(book with { FullPath = _temp.At("누운 책 2.epub") }));
    }

    [Fact]
    public void Turning_a_cover_does_not_change_the_book_and_follows_it_when_moved()
    {
        var store = new CoverTurnStore(_temp.At("data"));
        var book = Book("누운 책.epub", [1, 2, 3]);
        store.Turn(book);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(book.FullPath));
        Assert.Equal(book.LastWriteTimeUtc, File.GetLastWriteTimeUtc(book.FullPath));
        var moved = Path.Combine(Directory.CreateDirectory(_temp.At("소설")).FullName, "누운 책.epub");
        File.Move(book.FullPath, moved);
        Assert.Equal(1, store.Find(book with { FullPath = moved, LastWriteTimeUtc = File.GetLastWriteTimeUtc(moved) }));
    }

    [Theory]
    [InlineData("<img alt='' src='../images/a%20b.png'/>")]
    [InlineData("<svg xmlns:xlink='http://www.w3.org/1999/xlink'><image width='1' xlink:href='../images/a b.png'/></svg>")]
    [InlineData("<br><IMG class=x src=\"../images/a b.png\">")]
    public async Task Epub_without_a_marked_cover_uses_the_first_page(string body) => Assert.Equal(Png, await Cover("책.epub",
        Epub("", Page + "<item id=\"i\" href=\"images/a%20b.png\" media-type=\"image/png\"/>", Spine, ("OEBPS/text/p.xhtml", Html(body)), ("OEBPS/images/a b.png", Png))));

    [Fact]
    public async Task Epub_picture_inside_the_page_is_read() => Assert.Equal(Png, await Cover("책.epub",
        Epub("", Page, Spine, ("OEBPS/text/p.xhtml", Html($"<img src=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"/>")))));

    /// <summary>진짜 표지는 이름이 번호이고, 속표지의 이름이 cover2인 책.</summary>
    [Fact]
    public async Task Epub_cover_page_comes_before_a_title_page_named_cover() => Assert.Equal(Png, await Cover("책.epub",
        Epub("", "<item id=\"etr_cover1001\" href=\"Text/cover1.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"etr_cover2001\" href=\"Images/cover2.jpg\" media-type=\"image/jpeg\"/><item id=\"n\" href=\"Images/003.png\" media-type=\"image/png\"/>",
            "<spine><itemref idref=\"etr_cover1001\"/></spine>", ("OEBPS/Images/cover2.jpg", Other), ("OEBPS/Text/cover1.xhtml", Html("<img src=\"../Images/003.png\"/>")), ("OEBPS/Images/003.png", Png))));

    /// <summary>표지 쪽에 그림이 없으면 이름이 표지인 그림을 쓴다.</summary>
    [Fact]
    public async Task Epub_cover_page_without_a_picture_falls_back_to_the_named_picture() => Assert.Equal(Png, await Cover("책.epub",
        Epub("", "<item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/><item id=\"i\" href=\"cover.png\" media-type=\"image/png\"/>",
            "<spine><itemref idref=\"cover\"/></spine>", ("OEBPS/cover.xhtml", Html("제목")), ("OEBPS/cover.png", Png))));

    [Fact]
    public async Task Epub_guide_points_to_the_cover_page() => Assert.Equal(Png, await Cover("책.epub",
        Epub("", Page + "<item id=\"q\" href=\"q.xhtml\" media-type=\"application/xhtml+xml\"/>", Spine + "<guide><reference type=\"cover\" href=\"q.xhtml#x\"/></guide>",
            ("OEBPS/text/p.xhtml", Html("<img src='../o.jpg'/>")), ("OEBPS/o.jpg", Other), ("OEBPS/q.xhtml", Html("<img src='c.png'/>")), ("OEBPS/c.png", Png))));

    [Theory]
    [InlineData("<meta name=\"cover\" content=\"images/x.png\"/>", "x.png")] // id 대신 파일 이름을 적은 책
    [InlineData("<meta name=\"cover\" content=\"없음\"/>", "Cover.png")] // 가리키는 그림이 없는 책
    [InlineData("<meta name=\"cover\" content=\"p\"/>", "표지.png")]
    public async Task Epub_with_a_wrong_mark_still_finds_the_cover(string meta, string file) => Assert.Equal(Png, await Cover("책.epub",
        Epub(meta, Page + $"<item id=\"o\" href=\"images/o.jpg\" media-type=\"image/jpeg\"/><item id=\"i\" href=\"images/{file}\" media-type=\"image/png\"/>", Spine,
            ("OEBPS/text/p.xhtml", Html("글")), ("OEBPS/images/o.jpg", Other), ("OEBPS/images/" + file, Png))));

    [Fact]
    public async Task Epub_file_names_are_compared_without_case_and_normal_form() => Assert.Equal(Png, await Cover("책.epub",
        Epub("<meta name=\"cover\" content=\"i\"/>", "<item id=\"i\" href=\"Images/그림.PNG\" media-type=\"image/png\"/>", "<spine/>",
            ("OEBPS/images/" + "그림.png".Normalize(NormalizationForm.FormD), Png))));

    [Fact]
    public async Task Epub_with_a_broken_package_file_finds_the_cover_by_name() => Assert.Equal(Png, await Cover("책.epub",
        Zip(("content.opf", "<package><metadata>"u8.ToArray()), ("a.jpg", Other), ("cover.png", Png)), BookStatus.Damaged));

    [Fact]
    public async Task Picture_that_cannot_be_drawn_is_skipped()
    {
        var epub = Epub("<meta name=\"cover\" content=\"i\"/>", Page + "<item id=\"i\" href=\"i.jpg\" media-type=\"image/jpeg\"/>", Spine,
            ("OEBPS/i.jpg", [1, 2, 3, 4]), ("OEBPS/text/p.xhtml", Html("<img src='../c.png'/>")), ("OEBPS/c.png", Png));
        Assert.Equal(Png, await Cover("책.epub", epub));
    }

    [Fact]
    public async Task Epub_without_pictures_has_no_cover() =>
        Assert.Null(await Cover("책.epub", Epub("", Page, Spine, ("OEBPS/text/p.xhtml", Html("글")))));

    [Fact]
    public async Task Comic_ignores_mac_leftovers_and_broken_pictures() => Assert.Equal(Png, await Cover("만화.cbz",
        Zip(("__MACOSX/._1.png", [0, 5, 22, 7]), ("._0.png", [0, 5, 22, 7]), ("1.png", [1, 2]), ("2.png", Png))));

    [Fact]
    public async Task Fb2_in_an_old_encoding_is_read()
    {
        var text = $"""<?xml version="1.0" encoding="windows-1251"?><FictionBook><description><title-info><coverpage><image href="#c"/></coverpage></title-info></description><body/><binary id="c">{Convert.ToBase64String(Png)}</binary></FictionBook>""";
        Assert.Equal(Png, await Cover("책.fb2", Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public async Task Fb2_with_a_wrong_mark_uses_its_first_picture()
    {
        var text = $"""<FictionBook><description><title-info/></description><body/><binary id="a">AAAA</binary><binary id="c">{Convert.ToBase64String(Png)}</binary></FictionBook>""";
        Assert.Equal(Png, await Cover("책.fb2", Encoding.UTF8.GetBytes(text)));
    }

    /// <param name="cover">EXTH 201의 값. null이면 적지 않는다.</param>
    private static byte[] Mobi(int? cover, bool hasExtra, params byte[][] pictures)
    {
        var first = new byte[300];
        "MOBI"u8.CopyTo(first.AsSpan(16));
        void Put(int at, int value) => BinaryPrimitives.WriteInt32BigEndian(first.AsSpan(at), value);
        Put(20, 232);
        Put(108, 2);
        if (hasExtra)
        {
            Put(128, 0x40);
            "EXTH"u8.CopyTo(first.AsSpan(248));
            Put(252, 24);
            Put(256, cover is null ? 0 : 1);
            Put(260, 201);
            Put(264, 12);
            Put(268, cover ?? 0);
        }
        byte[][] records = [first, "text"u8.ToArray(), .. pictures];
        var header = new byte[78 + records.Length * 8];
        "BOOKMOBI"u8.CopyTo(header.AsSpan(60));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(76), (ushort)records.Length);
        var at = header.Length;
        for (var i = 0; i < records.Length; at += records[i++].Length) BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(78 + i * 8), at);
        return [.. header, .. records.SelectMany(x => x)];
    }

    [Theory]
    [InlineData(1, true)] // 바르게 적힌 책
    [InlineData(-1, true)]
    [InlineData(0, true)] // 그림이 아닌 곳을 가리키는 책
    [InlineData(null, true)]
    [InlineData(null, false)]
    public async Task Mobi_cover_is_found_even_when_it_is_not_marked(int? cover, bool hasExtra) =>
        Assert.Equal(Png, await Cover("책.mobi", Mobi(cover, hasExtra, "FONT...."u8.ToArray(), Png, Other)));

    [Fact]
    public async Task Pdf_page_that_is_not_drawn_uses_the_picture_on_it()
    {
        // 첫 쪽에 JPEG 하나가 든 PDF. 쪽을 그린 그림을 쓰지 못할 때 안의 그림을 찾는지 본다.
        var jpeg = Encoding.Latin1.GetString(Other);
        string[] objects = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 100]/Resources<</XObject<</I 5 0 R>>>>/Contents 4 0 R>>",
            "<</Length 24>>stream\nq 9 0 0 9 0 0 cm /I Do Q \nendstream",
            $"<</Type/XObject/Subtype/Image/Width 9/Height 9/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length {jpeg.Length}>>stream\n{jpeg}\nendstream"];
        var pdf = "%PDF-1.4\n";
        var table = $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n";
        for (var i = 0; i < objects.Length; i++)
        {
            table += $"{pdf.Length:D10} 00000 n \n";
            pdf += $"{i + 1} 0 obj\n{objects[i]}\nendobj\n";
        }
        pdf += $"{table}trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{pdf.Length}\n%%EOF";
        var book = new ScannedBook { FullPath = _temp.Write("책.pdf", Encoding.Latin1.GetBytes(pdf)), Extension = ".pdf", Size = 1, LastWriteTimeUtc = default, Status = BookStatus.Ready };
        Assert.Equal(Other, await CoverReader.ReadAsync(book, Ct, x => x.IsGuess));
    }

    [Theory]
    [InlineData("책.epub")]
    [InlineData("책.cbz")]
    [InlineData("책.pdf")]
    public async Task Wrong_extension_is_read_by_its_content(string name) => Assert.Equal(Png, await Cover(name, Mobi(1, true, Other, Png), BookStatus.Damaged));

    [Theory]
    [InlineData("책.txt", "책.jpg")]
    [InlineData("책.kfx", "cover.jpg")]
    public async Task Picture_next_to_the_book_is_used(string name, string picture)
    {
        _temp.Write(picture, Png);
        Assert.Equal(Png, await Cover(name, "본문"u8.ToArray()));
    }

    [Fact]
    public async Task Shared_cover_file_is_not_used_when_the_folder_has_other_books()
    {
        _temp.Write("cover.jpg", Png);
        _temp.Write("다른 책.txt", [1]);
        Assert.Null(await Cover("책.txt", "본문"u8.ToArray()));
    }

    [Fact]
    public async Task Cloud_only_book_is_not_opened() => Assert.Null(await Cover("책.cbz", Zip(("1.png", Png)), BookStatus.CloudOnly));
}
