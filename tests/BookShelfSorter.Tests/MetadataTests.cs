using System.Text;
using BookShelfSorter.Core.Metadata;

namespace BookShelfSorter.Tests;

public sealed class MetadataTests : IDisposable
{
    private const string ComicInfo = "<ComicInfo><Title>1화</Title><Series>시험 만화</Series><Number>3</Number><Writer>김작가, 이작가</Writer><Genre>액션, 학원</Genre></ComicInfo>";
    private readonly TempFolder _temp = new();
    private readonly MetadataService _service = new();

    static MetadataTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public void Dispose() => _temp.Dispose();

    private ReadResult Read(string name, byte[] content) => _service.Read(_temp.Write(name, content));

    [Fact]
    public void Epub_reads_all_fields_and_only_the_author_role()
    {
        var result = Read("a.epub", SampleBooks.Epub($"""
            <dc:title>왕좌의 게임 1</dc:title>
            <dc:creator opf:role="aut">조지 R. R. 마틴</dc:creator><dc:creator opf:role="trl">옮긴이</dc:creator>
            <dc:subject>판타지</dc:subject><dc:subject>소설</dc:subject>
            <dc:identifier>urn:uuid:1234</dc:identifier><dc:identifier>urn:isbn:978-89-374-6044-9</dc:identifier>
            <meta name="calibre:series" content="왕좌의 게임"/><meta name="calibre:series_index" content="1.0"/>
            """));
        var data = result.Metadata;
        Assert.Null(result.Protection);
        Assert.Equal("왕좌의 게임 1", data.Title);
        Assert.Equal(["조지 R. R. 마틴"], data.Authors);
        Assert.Equal(["판타지", "소설"], data.Subjects);
        Assert.Equal(("왕좌의 게임", "1"), (data.Series, data.SeriesIndex));
        Assert.Equal(SampleBooks.Isbn, data.Isbn);
    }

    [Fact]
    public void Epub3_reads_collection_and_refined_role()
    {
        var data = Read("a.epub", SampleBooks.Epub("""
            <dc:title>둘째 권</dc:title><dc:creator id="t">옮긴이</dc:creator><dc:creator id="a">지은이</dc:creator>
            <meta property="role" refines="#t">trl</meta><meta property="role" refines="#a">aut</meta>
            <meta property="belongs-to-collection" id="c">어떤 시리즈</meta><meta property="group-position" refines="#c">2</meta>
            """)).Metadata;
        Assert.Equal(["지은이"], data.Authors);
        Assert.Equal(("어떤 시리즈", "2"), (data.Series, data.SeriesIndex));
    }

    [Theory]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes128-cbc", true)]
    [InlineData("http://www.idpf.org/2008/embedding", false)]
    public void Epub_drm_is_distinguished_from_font_obfuscation(string algorithm, bool isProtected)
    {
        var result = Read("a.epub", SampleBooks.Epub("<dc:title>제목</dc:title>",
            ("META-INF/encryption.xml", $"<encryption><EncryptedData><EncryptionMethod Algorithm=\"{algorithm}\"/></EncryptedData></encryption>")));
        Assert.Equal(isProtected, result.Protection is not null);
        Assert.Equal("제목", result.Metadata.Title);
    }

    [Theory]
    [InlineData("utf-8", "왕좌의 게임 2")]
    [InlineData("windows-1251", "Игра престолов")]
    public void Fb2_reads_description_in_declared_encoding(string encoding, string title)
    {
        var bytes = SampleBooks.Fb2(Encoding.GetEncoding(encoding), title);
        var data = Read("a.fb2", bytes).Metadata;
        Assert.Equal(title, data.Title);
        Assert.Equal(["George Martin"], data.Authors);
        Assert.Equal("2", data.SeriesIndex);
        Assert.Equal(SampleBooks.Isbn, data.Isbn);
    }

    [Theory]
    [InlineData(".mobi")]
    [InlineData(".azw")]
    [InlineData(".azw3")]
    public void Mobi_family_reads_exth(string extension)
    {
        var result = Read("a" + extension, SampleBooks.Mobi("전체 제목", false,
            (100, "홍길동"), (105, "역사"), (104, SampleBooks.Isbn), (503, "바뀐 제목")));
        Assert.Null(result.Protection);
        Assert.Equal("바뀐 제목", result.Metadata.Title);
        Assert.Equal(["홍길동"], result.Metadata.Authors);
        Assert.Equal(["역사"], result.Metadata.Subjects);
        Assert.Equal(SampleBooks.Isbn, result.Metadata.Isbn);
    }

    [Fact]
    public void Mobi_drm_still_reads_title()
    {
        var result = Read("a.azw", SampleBooks.Mobi("보호된 책", drm: true));
        Assert.NotNull(result.Protection);
        Assert.Equal("보호된 책", result.Metadata.Title);
    }

    [Fact]
    public void Pdb_uses_database_name() =>
        Assert.Equal("My Old Book", Read("a.pdb", SampleBooks.Palm("My_Old_Book", "PNRdPPrs", [1, 2, 3])).Metadata.Title);

    [Fact]
    public void Pdf_reads_info_page_count_and_isbn_in_text()
    {
        var data = Read("a.pdf", SampleBooks.Pdf(6, "한글 제목", "홍길동; 김철수", "ISBN 978-89-374-6044-9")).Metadata;
        Assert.Equal("한글 제목", data.Title);
        Assert.Equal(["홍길동", "김철수"], data.Authors);
        Assert.Equal(6, data.PageCount);
        Assert.Equal(SampleBooks.Isbn, data.Isbn);
    }

    [Fact]
    public void Pdf_with_password_is_protected_not_damaged() =>
        Assert.NotNull(Read("a.pdf", SampleBooks.Pdf(3, encrypted: true)).Protection);

    [Theory]
    [InlineData(".cbz")]
    [InlineData(".cbr")] // 확장자만 cbr인 zip도 흔하다.
    public void Comic_zip_reads_comic_info(string extension) =>
        AssertComic(Read("a" + extension, SampleBooks.Zip(("001.jpg", "x"), ("ComicInfo.xml", ComicInfo))));

    [Fact]
    public void Comic_rar_reads_comic_info() => AssertComic(Read("a.cbr", SampleBooks.Rar("ComicInfo.xml", ComicInfo)));

    [Fact]
    public void Comic_7z_reads_comic_info() => AssertComic(Read("a.cb7", SampleBooks.SevenZip(_temp, "ComicInfo.xml", ComicInfo)));

    private static void AssertComic(ReadResult result)
    {
        Assert.Equal(("시험 만화", "3"), (result.Metadata.Series, result.Metadata.SeriesIndex));
        Assert.Equal(["김작가", "이작가"], result.Metadata.Authors);
        Assert.Equal(["액션", "학원"], result.Metadata.Subjects);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("euc-kr")]
    [InlineData("utf-16")]
    public void Txt_in_common_korean_encodings_is_accepted(string encoding)
    {
        var text = string.Concat(Enumerable.Repeat("옛날 옛적 어느 마을에 살던 나무꾼의 이야기입니다.\r\n", 50));
        var detected = Read("a.txt", Encoding.GetEncoding(encoding).GetBytes(text)).Metadata.TextEncoding;
        Assert.NotNull(detected);
        if (encoding != "euc-kr") Assert.StartsWith(encoding, detected, StringComparison.OrdinalIgnoreCase);
        else Assert.Contains(detected.ToLowerInvariant(), new[] { "euc-kr", "ks_c_5601-1987", "uhc", "cp949" });
    }

    [Theory]
    [InlineData("a.kfx", "CONT\u0002\u0000", false)]
    [InlineData("a.lit", "ITOLITLS", false)]
    [InlineData("a.djvu", "AT&TFORM", false)]
    public void Signature_only_formats_are_accepted(string name, string head, bool isProtected) =>
        Assert.Equal(isProtected, Read(name, Encoding.Latin1.GetBytes(head + new string('x', 50))).Protection is not null);

    [Theory]
    [InlineData("a.kfx")]
    [InlineData("a.azw")]
    public void Kfx_drm_is_detected_even_with_azw_extension(string name) =>
        Assert.NotNull(Read(name, Encoding.Latin1.GetBytes("\u00eaDRMION\u00ee" + new string('x', 100))).Protection);

    public static TheoryData<string> AllExtensions => [.. Core.Models.BookFormats.All];

    [Theory]
    [MemberData(nameof(AllExtensions))]
    public void Garbage_content_is_reported_as_damaged(string extension) =>
        Assert.Throws<DamagedBookException>(() => Read("bad" + extension, [1, 0, 2, 0, 0, 3, 0, 0, 0, 9, 9, 9]));

    [Theory]
    [InlineData(".epub")]
    [InlineData(".cbz")]
    [InlineData(".mobi")]
    public void Truncated_files_are_reported_as_damaged(string extension)
    {
        var whole = extension == ".mobi"
            ? SampleBooks.Mobi("제목")
            : SampleBooks.Epub("<dc:title>제목</dc:title>");
        Assert.Throws<DamagedBookException>(() => Read("cut" + extension, whole[..(whole.Length / 3)]));
    }

    [Fact]
    public void Xml_entity_expansion_is_not_followed()
    {
        var evil = "<!DOCTYPE package [<!ENTITY a SYSTEM \"file:///c:/windows/win.ini\">]><package><metadata><title>&a;</title></metadata></package>";
        var bytes = SampleBooks.Zip(("x.opf", evil));
        try { Assert.Null(Read("a.epub", bytes).Metadata.Title); }
        catch (DamagedBookException) { }
    }

    [Fact]
    public void Calibre_sidecar_wins_only_when_folder_has_one_book()
    {
        var opf = Encoding.UTF8.GetBytes(SampleBooks.Opf("<dc:title>calibre 제목</dc:title><dc:subject>역사</dc:subject>"));
        var book = SampleBooks.Epub("<dc:title>파일 제목</dc:title><dc:creator>지은이</dc:creator>");
        _temp.Write("one/metadata.opf", opf);
        var alone = Read("one/book.epub", book).Metadata;
        Assert.Equal("calibre 제목", alone.Title);
        Assert.Equal(["지은이"], alone.Authors);

        _temp.Write("many/metadata.opf", opf);
        _temp.Write("many/other.epub", book);
        Assert.Equal("파일 제목", Read("many/book.epub", book).Metadata.Title);
    }

    [Theory]
    [InlineData("978-89-374-6044-9", SampleBooks.Isbn)]
    [InlineData("ISBN : 8937460440", SampleBooks.Isbn)]
    [InlineData("8937460440", SampleBooks.Isbn)]
    [InlineData("978-89-374-6044-8", null)] // 검사 숫자가 틀림
    [InlineData("전화 02-1234-5678, 계좌 8937460440", null)]
    [InlineData("0000000000", null)]
    public void Isbn_is_validated(string text, string? expected) => Assert.Equal(expected, MetadataText.FindIsbn(text));

    // ── 판권면의 ISBN과 부가기호 (R79) ──

    [Theory]
    [InlineData("ISBN 978-89-374-6044-9 03840", "03840")]
    [InlineData("ISBN 978-89-374-6044-9 (03840)", "03840")]
    [InlineData("ISBN : 978-89-374-6044-9\n03840", "03840")]
    [InlineData("ISBN 978-89-374-6044-903840", "03840")]
    [InlineData("ISBN 89-374-6044-0 03840", "03840")]
    [InlineData("978-89-374-6044-9 부가기호: 03840", "03840")]
    [InlineData("ISBN 978-89-374-6044-9 15000원", null)]
    [InlineData("ISBN 978-89-374-6044-9 값 15,000원", null)]
    [InlineData("ISBN 978-89-374-6044-9\n15,000원", null)]
    [InlineData("ISBN 978-89-374-6044-9 (PDF)", null)]
    [InlineData("ISBN 978-89-374-6000-5 04800 (세트)\nISBN 978-89-374-6044-9 03840", "03840")]
    public void Add_code_is_read_next_to_the_isbn(string text, string? code) => Assert.Equal(new BookNumber(SampleBooks.Isbn, code), BookNumber.Find(text));

    [Theory]
    [InlineData("978-89-374-6044-8 03840")]
    [InlineData("전화 02-1234-5678 03840")]
    [InlineData("")]
    public void Text_without_an_isbn_has_no_add_code(string text) => Assert.Null(BookNumber.Find(text));

    /// <summary>외국 책에는 부가기호가 없다.</summary>
    [Fact]
    public void Foreign_isbn_has_no_add_code() => Assert.Null(BookNumber.Find("ISBN 978-0-306-40615-7 12345")!.AddCode);

    private static (string, string)[] Pages(int count, int copyright, string text) => [.. Enumerable.Range(0, count).Select(i => ($"OEBPS/text/p{i}.xhtml", $"<html><body><p>{(i == copyright ? text : "본문 ISBN 이야기")}</p></body></html>"))];

    private static byte[] EpubWithPages(string metadata, params (string Name, string Text)[] pages) => SampleBooks.Zip([
        ("META-INF/container.xml", """<container><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
        ("OEBPS/content.opf", SampleBooks.Opf(metadata).Replace("</package>",
            $"<manifest>{string.Concat(pages.Select((x, i) => $"<item id=\"i{i}\" href=\"{x.Name["OEBPS/".Length..]}\"/>"))}</manifest><spine>{string.Concat(pages.Select((_, i) => $"<itemref idref=\"i{i}\"/>"))}</spine></package>")),
        .. pages]);

    [Theory]
    [InlineData(1, true)]
    [InlineData(29, true)]
    [InlineData(15, false)] // 본문 한가운데는 읽지 않는다.
    public void Epub_copyright_page_is_read(int page, bool isFound)
    {
        var data = Read("a.epub", EpubWithPages("<dc:title>책</dc:title>", Pages(30, page, "ISBN&#160;<b>978-89-374</b>-6044-9 <span>(03840)</span>"))).Metadata;
        Assert.Equal(isFound ? (SampleBooks.Isbn, "03840") : (null, null), (data.Isbn, data.AddCode));
    }

    /// <summary>책 정보의 전자책 ISBN은 그대로 두고, 판권면의 종이책 번호에서 부가기호만 가져온다.</summary>
    [Fact]
    public void Isbn_in_the_book_information_is_kept()
    {
        var data = Read("a.epub", EpubWithPages("<dc:identifier>9788937460777</dc:identifier>", Pages(3, 2, "ISBN 978-89-374-6044-9 03840"))).Metadata;
        Assert.Equal(("9788937460777", "03840"), (data.Isbn, data.AddCode));
    }

    [Fact]
    public void Epub_with_broken_pages_is_still_a_book()
    {
        var bytes = SampleBooks.Epub("<dc:title>책</dc:title>");
        Assert.Equal("책", Read("a.epub", bytes).Metadata.Title);
        var missing = EpubWithPages("<dc:title>책</dc:title>", ("OEBPS/%zz.xhtml", "<p>ISBN"), ("OEBPS/b.xhtml", "ISBN <<<>"));
        Assert.Equal("책", Read("b.epub", missing).Metadata.Title);
    }

    [Fact]
    public void Pdf_add_code_is_read()
    {
        var data = Read("a.pdf", SampleBooks.Pdf(6, "제목", null, "ISBN 978-89-374-6044-9 03840")).Metadata;
        Assert.Equal((SampleBooks.Isbn, "03840"), (data.Isbn, data.AddCode));
    }

    [Theory]
    [InlineData("코스모스 (9788937460449).txt", SampleBooks.Isbn, "코스모스")]
    [InlineData("978-89-374-6044-9_코스모스.txt", SampleBooks.Isbn, "코스모스")]
    [InlineData("9788937460449.txt", SampleBooks.Isbn, "")]
    [InlineData("코스모스 20240101.txt", null, null)]
    [InlineData("코스모스 9788937460448.txt", null, null)]
    public void File_name_isbn_is_used_when_the_book_has_none(string name, string? isbn, string? search)
    {
        var data = Read(name, "본문입니다. 여러 글자가 들어 있습니다."u8.ToArray()).Metadata;
        Assert.Equal(isbn, data.Isbn);
        var book = new BookShelfSorter.Core.Classification.BookItem(new BookShelfSorter.Core.Models.ScannedBook { FullPath = @"C:\" + name, Extension = ".txt", Size = 1, LastWriteTimeUtc = DateTime.UtcNow, Status = BookShelfSorter.Core.Models.BookStatus.Ready, Metadata = data });
        if (search is not null) Assert.Equal(search, book.SearchTitle);
    }

    [Theory]
    [InlineData("Microsoft Word - 원고.doc")]
    [InlineData("untitled")]
    [InlineData("  ")]
    [InlineData("book.indd")]
    public void Meaningless_titles_are_dropped(string title) => Assert.Null(MetadataText.CleanTitle(title));
}
