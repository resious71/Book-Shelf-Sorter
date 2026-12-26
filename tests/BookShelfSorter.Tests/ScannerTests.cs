using System.Diagnostics;
using System.Text;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Tests;

public sealed class ScannerTests : IDisposable
{
    private static readonly byte[] Book = SampleBooks.Epub("<dc:title>책</dc:title>");
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private Task<ScanResult> Scan(bool subfolders = true, string[]? excluded = null, IProgress<JobProgress>? progress = null, CancellationTokenSource? cancel = null) =>
        new BookScanner(new MetadataService()).ScanAsync(
            new ScanOptions { Source = _temp.Root, IncludeSubfolders = subfolders, ExcludedFolders = excluded ?? [] }, null, progress, cancel?.Token ?? TestContext.Current.CancellationToken);

    private static ScannedBook Find(ScanResult result, string name) => result.Books.Single(x => x.FileName == name);

    [Fact]
    public async Task Finds_only_supported_files_in_all_subfolders()
    {
        _temp.Write("가.epub", Book);
        _temp.Write("하위/더 깊이/나.EPUB", Book);
        _temp.Write("문서.docx", Book);
        _temp.Write("압축.zip", Book);
        var result = await Scan();
        Assert.Equal(["가.epub", "나.EPUB"], result.Books.Select(x => x.FileName).Order());
        Assert.All(result.Books, x => Assert.Equal(BookStatus.Ready, x.Status));
    }

    [Fact]
    public async Task Subfolder_option_and_excluded_folders_are_respected()
    {
        _temp.Write("a.epub", Book);
        _temp.Write("제외/b.epub", Book);
        _temp.Write("제외2/c.epub", Book);
        Assert.Equal(["a.epub"], (await Scan(subfolders: false)).Books.Select(x => x.FileName));
        var result = await Scan(excluded: [_temp.At("제외") + "\\"]);
        Assert.Equal(["a.epub", "c.epub"], result.Books.Select(x => x.FileName).Order());
    }

    [Fact]
    public async Task Problem_files_are_separated_and_do_not_stop_the_scan()
    {
        _temp.Write("정상.epub", Book);
        _temp.Write("빈.epub", []);
        _temp.Write("깨짐.epub", [1, 2, 3]);
        _temp.Write("암호.pdf", SampleBooks.Pdf(10, encrypted: true));
        var cloud = _temp.Write("클라우드.epub", Book);
        File.SetAttributes(cloud, FileAttributes.Offline);
        var locked = _temp.Write("사용중.epub", Book);
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = await Scan();
        Assert.Equal(BookStatus.Ready, Find(result, "정상.epub").Status);
        Assert.Equal(BookStatus.Damaged, Find(result, "빈.epub").Status);
        Assert.Equal(BookStatus.Damaged, Find(result, "깨짐.epub").Status);
        Assert.Equal(BookStatus.Protected, Find(result, "암호.pdf").Status);
        Assert.Equal(BookStatus.CloudOnly, Find(result, "클라우드.epub").Status);
        Assert.Equal(BookStatus.Inaccessible, Find(result, "사용중.epub").Status);
        Assert.Equal("다른 프로그램에서 사용 중", Find(result, "사용중.epub").Reason);
    }

    [Theory]
    [InlineData(0x1000, true)]
    [InlineData(0x40000, true)]
    [InlineData(0x400000, true)]
    [InlineData(0x400, false)] // 내려받아 둔 OneDrive 파일
    [InlineData(0x20, false)]
    public void Cloud_only_attributes(int attributes, bool expected) =>
        Assert.Equal(expected, BookScanner.IsCloudOnly((FileAttributes)attributes));

    [Fact]
    public async Task Linked_folders_are_not_followed()
    {
        _temp.Write("책/a.epub", Book);
        var link = _temp.At("책\\순환");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, _temp.Root]) { CreateNoWindow = true })!)
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(Directory.Exists(link));
        try { Assert.Single((await Scan()).Books); }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task Long_paths_are_scanned()
    {
        var deep = string.Join('\\', Enumerable.Repeat(new string('가', 60), 6));
        _temp.Write(deep + "\\긴 경로.epub", Book);
        Assert.Equal(BookStatus.Ready, Assert.Single((await Scan()).Books).Status);
    }

    [Fact]
    public async Task Scan_writes_nothing()
    {
        _temp.Write("a.epub", Book);
        _temp.Write("하위/b.pdf", SampleBooks.Pdf(6));
        _temp.Write("하위/c.txt", Encoding.UTF8.GetBytes("짧은 글"));
        string Snapshot() => string.Join('\n', new DirectoryInfo(_temp.Root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .OrderBy(x => x.FullName).Select(x => $"{x.FullName}|{x.LastWriteTimeUtc.Ticks}|{x.Attributes}|{(x is FileInfo f ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.FullName))) : "")}"));
        // 시각을 과거로 고정해, 스캔이 무엇이든 쓰면 반드시 드러나게 한다.
        var past = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var file in Directory.GetFiles(_temp.Root, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, past);
        foreach (var folder in Directory.GetDirectories(_temp.Root, "*", SearchOption.AllDirectories).Append(_temp.Root)) Directory.SetLastWriteTimeUtc(folder, past);
        var before = Snapshot();
        await Scan();
        Assert.Equal(before, Snapshot());
        Assert.Equal(past, Directory.GetLastWriteTimeUtc(_temp.Root));
    }

    [Fact]
    public async Task Books_are_reported_in_the_order_they_were_found()
    {
        for (var i = 0; i < 300; i++) _temp.Write($"{i:D3}.epub", Book);
        var reported = new List<string>();
        var result = await new BookScanner(new MetadataService()).ScanAsync(
            new ScanOptions { Source = _temp.Root }, x => reported.Add(x.FileName), null, TestContext.Current.CancellationToken);
        Assert.Equal(300, reported.Count);
        Assert.Equal(result.Books.Select(x => x.FileName), reported);
    }

    [Fact]
    public async Task Cancel_stops_quickly()
    {
        for (var i = 0; i < 1500; i++) _temp.Write($"{i}.epub", Book);
        using var cancel = new CancellationTokenSource();
        var progress = new Immediate(x => { if (x.Stage == "책 정보 읽는 중" && x.Done > 0) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scan(progress: progress, cancel: cancel));
    }

    private sealed class Immediate(Action<JobProgress> action) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => action(value);
    }

    [Theory]
    [InlineData("readme.txt", 5_000, null, true)]
    [InlineData("읽어보세요.txt", 5_000, null, true)]
    [InlineData("메모.txt", 500, null, true)]
    [InlineData("무협 소설.txt", 900_000, null, false)]
    [InlineData("안내.txt", 900_000, null, false)]
    [InlineData("안내자의 밤.txt", 50_000, null, false)]
    [InlineData("카드 영수증.pdf", 90_000, 1, true)]
    [InlineData("계약서 모음.pdf", 90_000, 12, true)]
    [InlineData("결혼 계약서.pdf", 900_000, 320, false)]
    [InlineData("냉장고 사용설명서.pdf", 900_000, 48, true)]
    [InlineData("내 몸 사용설명서.pdf", 900_000, 400, false)]
    [InlineData("Manuel의 여행.pdf", 900_000, 60, false)]
    [InlineData("결혼 계약서.epub", 900, null, false)]
    public void Not_book_detection(string name, long size, int? pages, bool suspicious) =>
        Assert.Equal(suspicious, NotBookDetector.FindReason(name, size, new BookMetadata { PageCount = pages }) is not null);

    [Fact]
    public void Isbn_overrides_suspicious_name() =>
        Assert.Null(NotBookDetector.FindReason("매뉴얼.pdf", 1, new BookMetadata { Isbn = SampleBooks.Isbn, PageCount = 3 }));

    [Fact]
    public void Remaining_time_is_estimated_after_warm_up()
    {
        Assert.Null(ProgressReporter.EstimateRemaining(TimeSpan.FromSeconds(1), 100, 1000));
        Assert.Equal(TimeSpan.FromSeconds(90), ProgressReporter.EstimateRemaining(TimeSpan.FromSeconds(10), 100, 1000));
    }
}
