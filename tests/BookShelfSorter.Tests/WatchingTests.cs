using System.Collections.Concurrent;
using System.Diagnostics;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Watching;

namespace BookShelfSorter.Tests;

/// <summary>폴더 감시(R67). 시간을 줄여 임시 폴더에서 실제로 감시한다.</summary>
public sealed class WatchingTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly ConcurrentQueue<IReadOnlyList<string>> _notices = new();
    private readonly List<FolderWatcher> _watchers = [];

    public WatchingTests() => _temp.Folder("src");

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
            watcher.Running.Wait(5000, CancellationToken.None);
        }
        _temp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static byte[] Content(string text) => SampleBooks.Epub("", ("body.txt", text));
    private string Write(string name) => _temp.Write("src/" + name, Content(name));
    private IEnumerable<string> Names => _notices.SelectMany(x => x).Select(x => Path.GetFileName(x)!).Order(StringComparer.Ordinal);

    private async Task<FolderWatcher> Watch(ScanOptions? options = null)
    {
        var watcher = new FolderWatcher(options ?? new ScanOptions { Source = _temp.At("src") }, new WatchOptions
        {
            Interval = TimeSpan.FromMilliseconds(500), CheckInterval = TimeSpan.FromMilliseconds(50),
            StableTime = TimeSpan.FromMilliseconds(400), GroupTime = TimeSpan.FromMilliseconds(500), LongestWait = TimeSpan.FromSeconds(20),
        }, _notices.Enqueue);
        _watchers.Add(watcher);
        await Until(() => watcher.IsReady);
        return watcher;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var clock = Stopwatch.StartNew(); !done(); await Task.Delay(20, Ct)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "시간 초과");
    }

    private static Task Quiet() => Task.Delay(1800, Ct);

    [Fact]
    public async Task Slowly_copied_file_is_not_noticed_until_it_is_finished()
    {
        await Watch();
        var data = new byte[60_000];
        // 크기가 계속 늘어나는 동안, 그리고 다 쓴 뒤에도 파일을 쥐고 있는 동안에는 알리지 않는다.
        await using (var file = new FileStream(_temp.At("src/천천히.epub"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        {
            for (var i = 0; i < 10; i++)
            {
                file.Write(data);
                file.Flush();
                await Task.Delay(200, Ct);
            }
            await Quiet();
            Assert.Empty(_notices);
        }
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["천천히.epub"], Names);
    }

    [Fact]
    public async Task File_written_in_pieces_without_a_lock_is_not_noticed_early()
    {
        await Watch();
        var path = _temp.At("src/조각.epub");
        for (var i = 0; i < 12; i++)
        {
            await using (var file = new FileStream(path, FileMode.Append)) file.Write(new byte[1000]);
            Assert.Empty(_notices);
            await Task.Delay(150, Ct);
        }
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(12_000, new FileInfo(path).Length);
    }

    [Fact]
    public async Task Browser_downloads_are_noticed_after_the_partial_file_is_gone()
    {
        await Watch();
        _temp.Write("src/크롬.epub.crdownload", Content("a"));
        _temp.Write("src/파이어폭스.epub", []);
        _temp.Write("src/파이어폭스.epub.part", Content("b"));
        _temp.Write("src/이어받기.pdf", Content("c"));
        _temp.Write("src/이어받기.pdf.aria2", [1]);
        await Quiet();
        Assert.Empty(_notices);
        File.Move(_temp.At("src/크롬.epub.crdownload"), _temp.At("src/크롬.epub"));
        File.Move(_temp.At("src/파이어폭스.epub.part"), _temp.At("src/파이어폭스.epub"), overwrite: true);
        File.Delete(_temp.At("src/이어받기.pdf.aria2"));
        await Until(() => Names.Count() == 3);
        Assert.Equal(["이어받기.pdf", "크롬.epub", "파이어폭스.epub"], Names);
    }

    [Fact]
    public async Task Many_books_arriving_together_make_one_notice()
    {
        await Watch();
        for (var i = 0; i < 12; i++)
        {
            Write($"묶음/책 {i:00}.epub");
            await Task.Delay(100, Ct);
        }
        await Until(() => !_notices.IsEmpty);
        await Quiet();
        Assert.Equal(12, Assert.Single(_notices).Count);
    }

    [Fact]
    public async Task Existing_renamed_and_other_files_are_not_new()
    {
        Write("전부터 있던 책.epub");
        Write("이름 바꿀 책.epub");
        _temp.Folder("src/제외");
        await Watch(new ScanOptions { Source = _temp.At("src"), ExcludedFolders = [_temp.At("src/제외")] });
        File.Move(_temp.At("src/이름 바꿀 책.epub"), _temp.At("src/바뀐 책.epub"));
        _temp.Write("src/사진.jpg", [1, 2, 3]);
        Write("제외/책.epub");
        await Quiet();
        Assert.Empty(_notices);
        Write("새 책.epub");
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["새 책.epub"], Names);
    }

    [Fact]
    public async Task Old_empty_file_does_not_delay_notices()
    {
        File.SetLastWriteTimeUtc(_temp.Write("src/빈 책.epub", []), DateTime.UtcNow.AddDays(-1));
        await Watch();
        Write("새 책.epub");
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["새 책.epub"], Names);
    }

    [Fact]
    public async Task Watching_never_moves_or_changes_files()
    {
        for (var i = 0; i < 3; i++) Write($"책 {i}.epub");
        // 폴더 목록에 담긴 수정 시각은 Windows가 늦게 갱신하므로, 하나씩 다시 읽는다.
        string State() => string.Join('\n', new DirectoryInfo(_temp.Root).GetFileSystemInfos("*", SearchOption.AllDirectories).OrderBy(x => x.FullName, StringComparer.Ordinal)
            .Select(x => { x.Refresh(); return x; })
            .Select(x => $"{x.FullName}|{x.LastWriteTimeUtc.Ticks}|{(x is FileInfo f ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.FullName))) : "")}"));
        await Watch();
        Write("새 책 1.epub");
        Write("하위/새 책 2.epub");
        var before = State();
        await Until(() => Names.Count() == 2);
        // 알림에 담긴 책만 읽어 목록을 만들어도 그대로다.
        var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At("src"), Files = [.. _notices.SelectMany(x => x), _temp.At("src/사라진 책.epub")] }, null, null, Ct);
        Assert.Equal(["새 책 1.epub", "새 책 2.epub"], scan.Books.Select(x => x.FileName).Order(StringComparer.Ordinal));
        await Quiet();
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Files_returned_by_undo_are_not_new()
    {
        var path = Write("정리한 책.epub");
        _temp.Folder("dst");
        var watcher = await Watch();
        watcher.Pause();
        File.Move(path, _temp.At("dst/정리한 책.epub"));
        watcher.Resume([path]);
        await Quiet();
        watcher.Pause();
        File.Move(_temp.At("dst/정리한 책.epub"), path);
        await Quiet();
        watcher.Resume([path]);
        await Quiet();
        Assert.Empty(_notices);
        Write("다른 책.epub");
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["다른 책.epub"], Names);
    }

    [Fact]
    public async Task Disconnected_folder_comes_back_without_false_notices()
    {
        Write("있던 책.epub");
        await Watch();
        // 감시 중인 폴더는 이름을 바꿀 수 있다. 드라이브를 뺐다 다시 꽂은 것과 같다.
        Directory.Move(_temp.At("src"), _temp.At("away"));
        await Quiet();
        Directory.Move(_temp.At("away"), _temp.At("src"));
        await Quiet();
        Assert.Empty(_notices);
        Write("새 책.epub");
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["새 책.epub"], Names);
    }

    [Fact]
    public async Task Download_in_progress_when_watching_starts_is_noticed_later()
    {
        FolderWatcher watcher;
        await using (var file = new FileStream(_temp.At("src/받는 중.epub"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        {
            file.Write(new byte[1000]);
            file.Flush();
            watcher = await Watch();
            file.Write(new byte[1000]);
        }
        await Until(() => !_notices.IsEmpty);
        Assert.Equal(["받는 중.epub"], Names);
    }
}
