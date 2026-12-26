using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Watching;

public sealed record WatchOptions
{
    /// <summary>변화가 없어도 이만큼마다 폴더를 다시 본다. 변화를 알려 주지 않는 네트워크 드라이브를 위해서다.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>기다리는 파일이 있을 때 다시 확인하는 간격.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>크기와 수정 시각이 이만큼 그대로여야 다운로드가 끝난 것으로 본다.</summary>
    public TimeSpan StableTime { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>마지막 책이 들어온 뒤 이만큼 기다려 여러 권을 한 번에 알린다.</summary>
    public TimeSpan GroupTime { get; init; } = TimeSpan.FromSeconds(8);
    /// <summary>책이 계속 들어와도 이보다 오래 미루지 않는다.</summary>
    public TimeSpan LongestWait { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// 소스 폴더에 새로 들어온 책을 알린다(R67). 읽기만 하고 옮기지 않는다.
/// 감시를 시작할 때 이미 있던 책은 새 책이 아니다.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    /// <summary>받는 중에 옆에 두는 임시 파일. 있으면 아직 끝나지 않은 것이다.</summary>
    private static readonly string[] PartialSuffixes = [".part", ".crdownload", ".partial", ".download", ".opdownload", ".aria2", ".!ut", ".!qB", ".tmp"];

    private sealed record Seen(long Size, DateTime Modified);
    private sealed record Waiting(Seen State, DateTime Since);

    private readonly ScanOptions _options;
    private readonly WatchOptions _watch;
    private readonly Action<IReadOnlyList<string>> _onNewBooks;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Seen> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Waiting> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _ready = [];
    private DateTime _firstReady, _lastReady;
    private FileSystemWatcher? _events;
    private bool _hasBaseline;
    private volatile bool _isPaused;

    /// <param name="onNewBooks">다운로드가 끝난 새 책들. 다른 스레드에서 부른다.</param>
    public FolderWatcher(ScanOptions options, WatchOptions watch, Action<IReadOnlyList<string>> onNewBooks)
    {
        (_options, _watch, _onNewBooks) = (options, watch, onNewBooks);
        Running = Task.Run(RunAsync);
    }

    public Task Running { get; }
    /// <summary>처음에 있던 책을 모두 확인해, 이제부터 들어오는 책을 알 수 있다.</summary>
    public bool IsReady { get { lock (_lock) return _hasBaseline; } }

    /// <summary>앱이 파일을 옮기는 동안에는 보지 않는다. 화면이 멈추지 않도록 지금 보고 있는 것이 끝나기를 기다리지 않는다.</summary>
    public void Pause() => _isPaused = true;

    /// <param name="returned">앱이 되돌려 놓은 파일. 새 책으로 알리지 않는다.</param>
    public void Resume(IEnumerable<string> returned)
    {
        lock (_lock)
        {
            foreach (var path in returned)
            {
                if (new FileInfo(path) is not { Exists: true } file) continue;
                _known[file.FullName] = new Seen(file.Length, file.LastWriteTimeUtc);
                _waiting.Remove(file.FullName);
                _ready.RemoveAll(x => x.Equals(file.FullName, StringComparison.OrdinalIgnoreCase));
            }
            _isPaused = false;
        }
        Wake();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _events?.Dispose();
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { } // 이미 깨우기로 되어 있다.
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            IReadOnlyList<string> found = [];
            var isWaiting = false;
            try
            {
                Listen();
                lock (_lock)
                {
                    if (!_isPaused)
                    {
                        Look();
                        found = TakeReady();
                    }
                    isWaiting = IsReceiving || _ready.Count > 0;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 드라이브가 빠졌을 수 있다. 알고 있던 책은 그대로 두고 다시 나타나기를 기다린다.
                _events?.Dispose();
                _events = null;
            }
            if (found.Count > 0) _onNewBooks(found);
            try
            {
                await _wake.WaitAsync(isWaiting ? _watch.CheckInterval : _watch.Interval, _stop.Token).ConfigureAwait(false);
                if (!isWaiting) await Task.Delay(TimeSpan.FromMilliseconds(100), _stop.Token).ConfigureAwait(false); // 잇달아 오는 변화를 한 번에 본다.
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Listen()
    {
        if (_events is not null) return;
        var events = new FileSystemWatcher(_options.Source)
        {
            IncludeSubdirectories = _options.IncludeSubfolders, InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
        };
        events.Created += (_, _) => Wake();
        events.Renamed += (_, _) => Wake();
        events.Changed += (_, _) => Wake();
        events.Error += (_, _) =>
        {
            _events = null;
            events.Dispose();
            Wake();
        };
        events.EnableRaisingEvents = true;
        _events = events;
    }

    private void Look()
    {
        var skipped = new List<string>();
        var files = BookScanner.FindFiles(_options, skipped, new ProgressReporter(null), _stop.Token);
        var now = DateTime.UtcNow;
        var current = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files) current.TryAdd(file.FullName, file);
        if (!_hasBaseline)
        {
            foreach (var file in current.Values)
                if (IsFinished(file)) _known[file.FullName] = new Seen(file.Length, file.LastWriteTimeUtc);
                else _waiting[file.FullName] = new Waiting(new Seen(file.Length, file.LastWriteTimeUtc), file.LastWriteTimeUtc); // 켜는 순간에 받고 있던 책이거나, 전부터 있던 빈 파일
            _hasBaseline = true;
            return;
        }

        var gone = new List<Seen>();
        if (skipped.Count == 0) // 잠시 열지 못한 폴더의 책을 없어진 것으로 보지 않는다.
            foreach (var path in _known.Keys.Where(x => !current.ContainsKey(x)).ToList())
            {
                gone.Add(_known[path]);
                _known.Remove(path);
            }
        foreach (var path in _waiting.Keys.Where(x => !current.ContainsKey(x)).ToList()) _waiting.Remove(path);
        _ready.RemoveAll(x => !current.ContainsKey(x));

        foreach (var (path, file) in current)
        {
            if (_known.ContainsKey(path)) continue;
            file.Refresh(); // 폴더 목록의 크기는 늦게 갱신될 수 있다.
            if (!file.Exists) continue;
            var state = new Seen(file.Length, file.LastWriteTimeUtc);
            if (state.Size > 0 && gone.Remove(state)) // 이름이나 폴더만 바꾼 책은 새 책이 아니다.
            {
                _known[path] = state;
                continue;
            }
            if (!_waiting.TryGetValue(path, out var waiting) || waiting.State != state)
            {
                _waiting[path] = new Waiting(state, now);
                continue;
            }
            if (now - waiting.Since < _watch.StableTime || !IsFinished(file)) continue;
            _waiting.Remove(path);
            _known[path] = state;
            if (_ready.Count == 0) _firstReady = now;
            _lastReady = now;
            _ready.Add(path);
        }
    }

    /// <summary>방금까지 바뀐 파일이 있는지 여부. 오래 멈춘 다운로드 때문에 폴더를 자주 보거나 알림을 미루지 않는다.</summary>
    private bool IsReceiving => _waiting.Values.Any(x => DateTime.UtcNow - x.Since < TimeSpan.FromMinutes(1));

    private IReadOnlyList<string> TakeReady()
    {
        var now = DateTime.UtcNow;
        if (_ready.Count == 0 || now - _firstReady < _watch.LongestWait && (IsReceiving || now - _lastReady < _watch.GroupTime)) return [];
        List<string> found = [.. _ready];
        _ready.Clear();
        return found;
    }

    /// <summary>받고 있는 프로그램이 파일을 쥐고 있으면 아직 끝나지 않은 것이다.</summary>
    private static bool IsFinished(FileInfo file)
    {
        try
        {
            if (BookScanner.IsCloudOnly(file.Attributes)) return true; // 열면 내려받게 되므로 확인하지 않는다.
            if (file.Length == 0) return false;
            if (PartialSuffixes.Any(x => File.Exists(file.FullName + x))) return false;
            using var _ = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
