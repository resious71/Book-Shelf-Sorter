using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.Common;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

/// <summary>목록 위의 필터. 해당하는 권수를 함께 보여준다.</summary>
public sealed partial class BookFilter(string name, Func<BookRow, bool> matches, string tone = "") : ObservableObject
{
    public string Name { get; } = name;
    public Func<BookRow, bool> Matches { get; } = matches;
    /// <summary>이름 앞에 붙는 점의 색. 비어 있으면 점이 없다.</summary>
    public string Tone { get; } = tone;
    [ObservableProperty] public partial int Count { get; set; }
}

/// <summary>목록 위에 보여줄 핵심 숫자.</summary>
public sealed record SummaryItem(string Label, string Value, string Tone);

/// <summary>감시에서 찾은 새 책만 분류하라는 요청(R67).</summary>
public sealed record NewBooks(IReadOnlyList<string> Files);

public sealed record RangeOption(string Name, int? Limit);

/// <summary>
/// 확인 목록 하나. 실제 작업과 시뮬레이션 탭이 하나씩 가진다.
/// 스캔 → 분류 → 이동 계획을 만들 뿐, 파일을 옮기는 기능은 없다.
/// </summary>
public sealed partial class BookListViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly BookScanner _scanner = new(new MetadataService());
    private readonly ConcurrentQueue<ScannedBook> _incoming = new();
    private readonly DispatcherTimer _flush;
    /// <summary>온라인 조회 등에서 방금 확인한 책의 예상 결과(R72).</summary>
    private readonly ConcurrentQueue<ClassifiedBook> _found = new();
    private Dictionary<BookItem, BookRow> _rowOf = [];
    private Task _preview = Task.CompletedTask;
    private CancellationToken _running;
    private long _summaryAt;
    private bool _changedWhileRunning;
    private bool _isClassifying;
    private bool _classifyAgain;
    private TargetLibrary? _library;
    private string _source = "";
    private string _target = "";
    private bool _hasResult;
    private bool _isOutdated;
    private CancellationTokenSource? _coverLoad;
    private bool _usesOnline;
    private bool _usesAi;
    private CancellationTokenSource? _stopOnline;
    /// <summary>유사 중복을 비교해 중복 폴더로 보내기로 한 파일.</summary>
    private readonly HashSet<string> _toDuplicates = new(StringComparer.OrdinalIgnoreCase);

    public BookListViewModel(MainViewModel main, string name, bool isSimulation)
    {
        _main = main;
        IsSimulation = isSimulation;
        ClassifiedOnly = !isSimulation && main.Settings.ClassifiedOnly;
        Job = new JobViewModel(name);
        Job.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(JobViewModel.IsRunning)) _main.OnJobChanged(this);
        };
        CoverImage.Changed += OnCoverTurned;
        SelectedFilter = Filters[0];
        Range = Ranges[0];
        BooksView = CollectionViewSource.GetDefaultView(Books);
        BooksView.Filter = x => Matches((BookRow)x);
        // 책마다 화면을 갱신하면 느려지므로 모아서 넣는다.
        _flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _flush.Tick += (_, _) =>
        {
            FlushIncoming(300);
            FlushFound(1000);
        };
    }

    public bool IsSimulation { get; }
    public JobViewModel Job { get; }
    public string StartHint => IsSimulation ? "[시뮬레이션 시작]을 누르면 파일을 옮기지 않고 결과만 미리 보여줍니다." : "[바로 분류]를 누르면 장르와 시리즈를 정해 보여줍니다.";
    public ObservableCollection<BookRow> Books { get; } = [];
    public ICollectionView BooksView { get; }

    private const string MovingFilter = "옮길 책";

    public IReadOnlyList<BookFilter> Filters { get; } =
    [
        new("전체", _ => true),
        new(MovingFilter, x => x.Move is { To: not null, Book.Item.CurrentFolder: not null }, "Target"),
        new("확인 필요", x => x.NeedsReview, "Caution"),
        new("신뢰도 낮음", x => x.Result?.Classification.Confidence == Confidence.Low, "Caution"),
        new("미분류", x => x.Result is { Classification.Genre: null } && x.Move?.Kind != MoveKind.Duplicate, "Bad"),
        new("중복", x => x.Move?.Kind == MoveKind.Duplicate, "Caution"),
        new("유사 중복", x => x.HasSimilar, "Caution"),
        new("이름 충돌", x => x.Move?.IsRenamed == true, "Caution"),
        new("기존 책 이동", x => x.Move?.Kind == MoveKind.ShelfMove, "Target"),
        new("직접 수정", x => x.IsEdited, "Good"),
        new("이북 아님(의심)", x => x.Book.Status == BookStatus.NotBook, "Caution"),
        new("문제 파일", x => x.IsProblem, "Bad"),
    ];

    public IReadOnlyList<RangeOption> Ranges { get; } =
        [new("모든 책", null), new("앞에서 50개", 50), new("앞에서 100개", 100), new("앞에서 500개", 500), new("앞에서 1,000개", 1000)];

    [ObservableProperty] public partial RangeOption Range { get; set; }
    /// <summary>온라인 도서 정보와 OCR, 켜 둔 AI까지 쓰는 전체 시뮬레이션인지 여부(R46).</summary>
    [ObservableProperty] public partial bool IsFull { get; set; }
    /// <summary>온라인이나 AI에 묻는 중이라 남은 조회를 건너뛸 수 있다.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SkipOnlineCommand))] public partial bool IsAsking { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";
    /// <summary>AI 사용량처럼 문제가 아닌 알림.</summary>
    [ObservableProperty] public partial string Notice { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SummaryItem> Summary { get; set; } = [];
    /// <summary>공간 부족처럼 실행 전에 알아야 할 문제.</summary>
    [ObservableProperty] public partial string Warning { get; set; } = "";
    /// <summary>대상 폴더의 책을 다시 분류한 목록인지 여부(R4).</summary>
    [ObservableProperty] public partial bool IsReclassify { get; set; }
    /// <summary>나눠서 실행하고 남은 책을 이어서 정리하는 목록인지 여부(R31).</summary>
    [ObservableProperty] public partial bool IsRemaining { get; set; }
    /// <summary>유사 중복 안내. 없으면 비어 있다.</summary>
    [ObservableProperty] public partial string SimilarText { get; set; } = "";
    /// <summary>분류가 끝나 먼저 옮길 수 있는 파일과, 나중으로 남길 파일의 수.</summary>
    public (int Ready, int Waiting) Split { get; private set; }
    [ObservableProperty] public partial BookFilter SelectedFilter { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<FolderNode> Tree { get; set; } = [];
    [ObservableProperty] public partial FolderNode? SelectedNode { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveResultCommand), nameof(SendToWorkCommand))]
    public partial MovePlan? Plan { get; set; }
    /// <summary>고친 내용을 다시 계산하는 중이면 true.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveResultCommand), nameof(SendToWorkCommand), nameof(RemoveBooksCommand))]
    public partial bool IsUpdating { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveResultCommand), nameof(SendToWorkCommand))]
    public partial bool IsStale { get; set; }

    partial void OnSelectedFilterChanged(BookFilter value) => BooksView?.Refresh();
    partial void OnSearchChanged(string value) => BooksView.Refresh();
    partial void OnSelectedNodeChanged(FolderNode? value) => BooksView.Refresh();

    private bool Matches(BookRow row) => SelectedFilter.Matches(row) && row.MatchesSearch(Search) &&
        (string.IsNullOrEmpty(SelectedNode?.Path) || row.Move?.ToFolder is { } folder && PathIsInside(folder, SelectedNode.Path));

    private static bool PathIsInside(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == Path.DirectorySeparatorChar);

    /// <summary>폴더를 바꾸면 이전 결과에 "다시 실행 필요"를 표시한다(R58).</summary>
    public void CheckStale() => IsStale = _hasResult && !Job.IsRunning && (_isOutdated || !((IsReclassify || Same(_source, _main.Source)) && Same(_target, _main.Target)));

    /// <summary>실제 작업이 파일을 옮겨 이 목록이 더는 맞지 않는다.</summary>
    public void MarkOutdated()
    {
        _isOutdated = true;
        CheckStale();
    }

    /// <summary>실행이 끝난 목록을 비운다. 같은 계획을 두 번 실행하지 않게 한다.</summary>
    public void Clear() => Reset(_source, _target);

    private static bool Same(string a, string b)
    {
        static string Clean(string x)
        {
            try { return string.IsNullOrWhiteSpace(x) ? "" : PathRules.Normalize(x); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return x; }
        }
        return Clean(a).Equals(Clean(b), StringComparison.OrdinalIgnoreCase);
    }

    // ── 스캔과 분류 ──

    private bool CanRun => !_main.IsBusy;

    [RelayCommand(IncludeCancelCommand = true, CanExecute = nameof(CanRun))]
    private async Task RunAsync(object? start, CancellationToken ct)
    {
        if (start is ReclassifyScope scope)
        {
            _running = ct;
            await ReclassifyTargetAsync(scope, ct);
            await ApplyChangesAsync();
            return;
        }
        _running = ct;
        var remaining = start as SimulationResult;
        var newBooks = start as NewBooks;
        var problem = PathRules.CheckSource(_main.Source);
        if (problem is null && IsSimulation && string.IsNullOrWhiteSpace(_main.Target)) problem = "대상 폴더를 지정해 주세요.";
        if (problem is null && !string.IsNullOrWhiteSpace(_main.Target)) problem = PathRules.CheckPair(_main.Source, _main.Target);
        if (problem is not null)
        {
            Message = problem;
            return;
        }
        if (IsSimulation && IsFull && await _main.PrepareOnlineAsync() is { } reason)
        {
            Message = reason;
            return;
        }
        _main.RememberFolders();
        await RunJobAsync(async progress =>
        {
            Reset(_main.Source, _main.Target);
            _usesOnline = (!IsSimulation || IsFull) && _main.CanUseOnline;
            _usesAi = (!IsSimulation || IsFull) && _main.CanUseAi;
            var settings = _main.Settings;
            var options = new ScanOptions
            {
                Source = _source,
                IncludeSubfolders = settings.IncludeSubfolders,
                ExcludedFolders = settings.ExcludedFolders,
                Limit = IsSimulation ? Range.Limit : null,
                Files = newBooks?.Files,
            };
            if (remaining is not null) return await ContinueAsync(remaining, progress, ct);
            if (newBooks is null) return await ScanAsync(options, IsSimulation ? "시뮬레이션 완료" : "분류 완료", progress, ct);
            var text = await ScanAsync(options, "새 책 분류 완료", progress, ct);
            Notice = $"새로 들어온 책만 담은 목록입니다. 소스 폴더 전체를 보려면 [바로 분류]를 눌러 주세요. {Notice}".Trim();
            return text;
        });
        await ApplyChangesAsync();
    }

    /// <summary>진행 중에 사용자가 고친 장르나 포함 여부를 목록에 반영한다.</summary>
    private Task ApplyChangesAsync()
    {
        var isChanged = _changedWhileRunning && _hasResult;
        _changedWhileRunning = false;
        return isChanged ? ReclassifyAsync() : Task.CompletedTask;
    }

    /// <summary>대상 폴더의 책을 다시 분류한다. 실행하기 전에는 옮기지 않는다(R4).</summary>
    private async Task ReclassifyTargetAsync(ReclassifyScope scope, CancellationToken ct)
    {
        if (Reclassification.Check(_main.Target, scope) is { } problem)
        {
            Message = problem;
            return;
        }
        var target = PathRules.Normalize(_main.Target);
        await RunJobAsync(async progress =>
        {
            Reset(target, target);
            IsReclassify = true;
            IsCopy = false;
            (_usesOnline, _usesAi) = (_main.CanUseOnline, _main.CanUseAi);
            var text = await ScanAsync(Reclassification.Options(target, scope), $"재분류 완료 ({scope.Name})", progress, ct);
            var moving = Plan!.Movable.Count();
            if (moving > 0) SelectedFilter = Filters.First(x => x.Name == MovingFilter);
            return $"{text}  {(moving == 0 ? "모두 맞는 위치에 있어 옮길 책이 없습니다" : $"옮길 파일 {moving:N0}개")}";
        });
    }

    /// <summary>나눠서 실행하고 남은 책을 다시 분류한다. 이미 찾은 정보는 저장된 것을 쓴다(R31).</summary>
    private async Task<string> ContinueAsync(SimulationResult remaining, IProgress<JobProgress> progress, CancellationToken ct)
    {
        IsRemaining = true;
        _main.Comparer.Import(remaining.Hashes);
        _toDuplicates.UnionWith(remaining.ToDuplicates);
        await AddSavedAsync(remaining);
        await ReadLibraryAsync(progress, ct);
        var report = await ClassifyOnlineAsync(progress, ct);
        _hasResult = true;
        var changed = await Task.Run(() => MovePlan.FindChanged(remaining.Classified.Select(x => x.Item.Book), ct), ct);
        if (changed.Count > 0) report = $"{report} 그사이 바뀐 파일 {changed.Count:N0}개는 실행할 때 건너뜁니다. 함께 정리하려면 [바로 분류]를 눌러 주세요.".Trim();
        Message = report;
        return $"남은 책을 분류했습니다  파일 {remaining.Classified.Count:N0}개";
    }

    private async Task AddSavedAsync(SimulationResult saved)
    {
        foreach (var (book, item) in saved.Classified.Select(x => (x.Item.Book, (BookItem?)x.Item)).Concat(saved.Skipped.Select(x => (x, (BookItem?)null))))
        {
            var row = NewRow(book);
            row.Restore(item);
            Books.Add(row);
            if (Books.Count % 500 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    private async Task<string> ScanAsync(ScanOptions options, string doneText, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var settings = _main.Settings;
        try
        {
            var result = await _scanner.ScanAsync(options, _incoming.Enqueue, progress, ct);
            await DrainAsync();
            await ReadLibraryAsync(progress, ct);
            var report = await ClassifyOnlineAsync(progress, ct);
            _hasResult = true;
            var skipped = result.SkippedFolders.Concat(_library?.SkippedFolders ?? []).ToList();
            if (!IsSimulation || IsFull)
            {
                if (settings.UseOnline && !_usesOnline) report = $"켜져 있고 인증키가 있는 서비스가 없어 온라인 조회를 하지 않았습니다. {report}".Trim();
                if (settings.UseAi && !_usesAi) report = $"{report} API 키가 없어 AI 분류를 하지 않았습니다.".Trim();
            }
            if (skipped.Count > 0) report = $"{report} 열지 못한 폴더 {skipped.Count:N0}개를 건너뛰었습니다. {string.Join(" / ", skipped.Take(3))}".Trim();
            Message = report;
            return $"{doneText}  파일 {result.Books.Count:N0}개";
        }
        finally
        {
            await DrainAsync();
        }
    }

    /// <param name="work">끝난 뒤 보여줄 말을 돌려준다.</param>
    private async Task RunJobAsync(Func<IProgress<JobProgress>, Task<string>> work, bool notify = true)
    {
        Message = Notice = "";
        _changedWhileRunning = false;
        StartFollowing();
        Job.Start();
        _flush.Start();
        using var awake = _main.StayAwake();
        try
        {
            Job.Finish(await work(new Progress<JobProgress>(Job.Update)), completed: true);
            if (notify) _main.NotifyDone(IsSimulation ? "시뮬레이션을 마쳤습니다" : "분류를 마쳤습니다", $"{Job.Text}{Environment.NewLine}아직 옮기지 않았습니다.", always: false);
        }
        catch (OperationCanceledException)
        {
            Job.Finish($"취소됨  파일 {Books.Count:N0}개까지 확인", completed: false);
        }
        catch (DbException e)
        {
            Job.Finish("실패", completed: false);
            Message = $"저장된 자료를 읽거나 쓸 수 없습니다. {e.Message}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Job.Finish("실패", completed: false);
            Message = $"폴더를 읽을 수 없습니다. {e.Message}";
        }
        finally
        {
            _flush.Stop();
            FlushFound(int.MaxValue);
            await _preview; // 취소했어도 읽은 책까지는 예상 결과를 남긴다.
            CurrentRow = null;
            UpdateSummary();
            CheckStale();
            if (notify && Job.Text == "실패") _main.NotifyDone(IsSimulation ? "시뮬레이션이 멈췄습니다" : "분류가 멈췄습니다", Message, always: true);
        }
    }

    /// <summary>분류했지만 아직 실행하지 않은 목록이 있는지 여부.</summary>
    public bool HasUnfinishedList => Plan is not null && !IsStale && Books.Count > 0;

    private void Reset(string source, string target)
    {
        _source = source;
        _target = target;
        _hasResult = _isOutdated = _usesOnline = _usesAi = IsReclassify = IsRemaining = false;
        _toDuplicates.Clear();
        if (SelectedFilter.Name == MovingFilter) SelectedFilter = Filters[0];
        _library = null;
        SelectedNode = null;
        SetSelection([]);
        CurrentRow = null;
        Books.Clear();
        _incoming.Clear();
        _found.Clear();
        ApplyPlan(null);
        UpdateSummary();
        CheckStale();
    }

    private async Task ReadLibraryAsync(IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var target = _target;
        _library = string.IsNullOrWhiteSpace(target) ? null : await Task.Run(() => TargetLibrary.Read(target, progress, ct), ct);
        if (IsReclassify && _library is not null) _library.Listed = Books.Select(x => x.Book.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>스캔은 그대로 두고 분류와 계획만 다시 만든다. 도중에 또 바뀌면 끝난 뒤 한 번 더 한다.</summary>
    public async Task ReclassifyAsync()
    {
        if (Job.IsRunning) _changedWhileRunning = true; // 이미 지나간 단계일 수 있으므로 끝난 뒤에 반영한다.
        if (Job.IsRunning || Books.Count == 0) return;
        _classifyAgain = true;
        if (_isClassifying) return;
        _isClassifying = IsUpdating = true;
        try
        {
            while (_classifyAgain && !Job.IsRunning)
            {
                _classifyAgain = false;
                // 고칠 때마다 외부에 묻지 않도록 저장된 조회 결과만 쓴다.
                await ClassifyAsync(null, _main.Closing, [.. _usesOnline ? _main.Online.CreateSavedStages() : [], .. _usesAi ? [_main.Ai.CreateSavedStage(_main.Settings)] : Array.Empty<IAutoStage>()]);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Message = $"분류하지 못했습니다. {e.Message}";
        }
        finally
        {
            _isClassifying = IsUpdating = false;
        }
    }

    /// <returns>온라인 조회, OCR, AI에서 사용자에게 알릴 내용.</returns>
    private async Task<string> ClassifyOnlineAsync(IProgress<JobProgress> progress, CancellationToken ct)
    {
        if (!_usesOnline && !_usesAi)
        {
            await ClassifyAsync(progress, ct, []);
            return "";
        }
        using var stop = new CancellationTokenSource();
        var stages = new List<IAutoStage>();
        if (_usesOnline)
        {
            var (online, ocr) = _main.Online.CreateStages(_main.Settings, stop.Token);
            stages.AddRange([online, ocr]);
        }
        var ai = _usesAi ? _main.Ai.CreateStage(_main.Settings, stop.Token, _main.ConfirmAiAsync) : null;
        if (ai is not null) stages.Add(ai);
        _stopOnline = stop;
        IsAsking = true;
        try
        {
            await ClassifyAsync(progress, ct, stages);
            Notice = ai?.UsageText ?? "";
            return string.Join(" ", stages.Select(x => x.Report).Where(x => x.Length > 0));
        }
        finally
        {
            IsAsking = false;
            _stopOnline = null;
        }
    }

    /// <summary>남은 조회를 건너뛰고 지금까지 찾은 정보로 분류를 끝낸다.</summary>
    [RelayCommand(CanExecute = nameof(IsAsking))]
    private void SkipOnline()
    {
        _stopOnline?.Cancel();
        IsAsking = false;
    }

    private async Task ClassifyAsync(IProgress<JobProgress>? progress, CancellationToken ct, IReadOnlyList<IAutoStage> more)
    {
        await _preview;
        ct.ThrowIfCancellationRequested();
        var rows = Books.Where(x => !x.IsShelved).ToList();
        var included = rows.Where(x => x.IsIncluded && x.CanInclude).ToList();
        var skipped = rows.Except(included).Select(x => x.Book).ToList();
        var (settings, library, source, toDuplicates) = (_main.Settings, _library, _source, _toDuplicates.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var classifiedOnly = ClassifiedOnly;
        // 고친 내용을 다시 계산할 때는 금방 끝나므로 도중의 결과를 보여주지 않는다.
        var isLive = progress is not null && more.Count > 0;
        var (results, plan, tree) = await Task.Run(async () =>
        {
            var items = included.AsParallel().AsOrdered().WithCancellation(ct).Select(x => x.Item).ToList();
            if (isLive) _rowOf = included.ToDictionary(x => x.Item);
            var results = await _main.Classifier.ClassifyAsync(items, settings, progress, ct, library, more, isLive ? ShowFound : null);
            if (library is null) return (results, (MovePlan?)null, (ShelfNode?)null);
            var plan = _main.Planner.Build(source, library, results, skipped, progress, ct, toDuplicates, classifiedOnly);
            return (results, (MovePlan?)plan, (ShelfNode?)ShelfTree.Build(plan, library));
        }, ct);
        _found.Clear(); // 이제 확정된 결과를 보여준다.
        if (!rows.SequenceEqual(Books.Where(x => !x.IsShelved))) return; // 그사이 새로 스캔했다.
        Show(results, plan, tree);
        _main.FillHashes();
    }

    private void Show(IReadOnlyList<ClassifiedBook> results, MovePlan? plan, ShelfNode? tree)
    {
        var found = results.ToDictionary(x => x.Item);
        var moves = plan?.Moves.Where(x => !IsShelved(x)).ToDictionary(x => x.File.FullPath, StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var row in Books)
            if (!row.IsShelved) row.SetResult(row.IsIncluded && row.CanInclude ? found.GetValueOrDefault(row.Item) : null, moves.GetValueOrDefault(row.Book.FullPath));

        var similar = plan?.Similar.SelectMany(x => x.Books).Select(x => x.Book.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var row in Books) row.HasSimilar = similar.Contains(row.Book.FullPath);

        // 함께 옮기는 기존 책은 소스에 없으므로 줄을 따로 넣는다.
        var old = Books.Where(x => x.IsShelved).ToDictionary(x => x.Book.FullPath, StringComparer.OrdinalIgnoreCase);
        foreach (var move in plan?.Moves.Where(IsShelved) ?? [])
        {
            if (!old.Remove(move.File.FullPath, out var row)) Books.Add(row = new BookRow(move.File, _source, null) { ShelfRoot = plan!.Target });
            row.SetResult(move.Book, move);
        }
        foreach (var row in old.Values) Books.Remove(row);
        ApplyPlan(plan, tree);
        UpdateSummary();
        if (SelectedFilter != Filters[0] || Search.Length > 0 || SelectedNode is not null) BooksView.Refresh();
        LoadEditor();

        static bool IsShelved(PlannedMove move) => move.Book?.Item is { Shelf: not null, CurrentFolder: null };
    }

    /// <summary>복사로 실행할지 여부(R24). 책 분류 탭에서만 바꾼다.</summary>
    [ObservableProperty] public partial bool IsCopy { get; set; }

    partial void OnIsCopyChanged(bool value)
    {
        if (Plan is null) return;
        Plan = WithSpace(Plan);
        ShowSpace();
        UpdateSummary();
    }

    /// <summary>장르를 찾은 책만 정리할지 여부(R77). 책 분류 탭에서만 바꾼다.</summary>
    [ObservableProperty] public partial bool ClassifiedOnly { get; set; }

    partial void OnClassifiedOnlyChanged(bool value)
    {
        if (IsSimulation || value == _main.Settings.ClassifiedOnly) return;
        _main.SaveSettings(_main.Settings with { ClassifiedOnly = value });
        _ = ReclassifyAsync();
    }

    private MovePlan WithSpace(MovePlan plan) => plan with { Space = DiskSpace.Check(plan.Source, plan.Target, plan.Moves, IsCopy) };

    private void ShowSpace() => Warning = Plan is { Space: { IsEnough: false } space }
        ? $"대상 드라이브의 공간이 부족합니다. 필요한 공간 {BookRow.FormatSize(space.Required)}, 남은 공간 {BookRow.FormatSize(space.Available!.Value)}"
        : "";

    private void ApplyPlan(MovePlan? plan, ShelfNode? tree = null)
    {
        var selected = SelectedNode?.Path;
        Plan = plan is not null && IsCopy ? WithSpace(plan) : plan;
        var expanded = Tree.SelectMany(x => x.All).Where(x => x.IsExpanded).Select(x => x.Path).ToHashSet();
        Tree = tree is null ? [] : [new FolderNode(tree, expanded, selected)];
        SelectedNode = Tree.SelectMany(x => x.All).FirstOrDefault(x => x.IsSelected);
        var undecided = plan?.Similar.Count(x => x.Books.Count(b => !_toDuplicates.Contains(b.Book.FullPath)) > 1) ?? 0;
        SimilarText = plan is not { Similar.Count: > 0 } ? "" : undecided > 0 ? $"제목·저자·권수·형식은 같지만 내용이 다른 책이 {undecided:N0}묶음 있습니다. 자동으로 정하지 않으니 비교해서 골라 주세요."
            : "유사 중복을 모두 골랐습니다.";
        var ready = plan?.FindSettled(_toDuplicates).Count ?? 0;
        Split = plan is null || plan.IsReclassify ? default : (ready, plan.Moves.Count(x => x.Kind is MoveKind.Shelve or MoveKind.Duplicate or MoveKind.Left) - ready);
        ShowSpace();
    }

    private void FlushIncoming(int limit)
    {
        var added = new List<BookRow>();
        for (var i = 0; i < limit && _incoming.TryDequeue(out var book); i++) added.Add(NewRow(book));
        if (added.Count == 0) return;
        foreach (var row in added) Books.Add(row);
        Follow(added[^1]);
        _preview = PreviewAsync(_preview, added, _running);
    }

    // ── 진행 중 표시 (R72, R73) ──

    /// <summary>방금 읽은 책의 장르와 위치를 파일 정보만으로 먼저 정해 보여준다. 다른 책과의 관계는 뒤에서 확정한다.</summary>
    private async Task PreviewAsync(Task before, IReadOnlyList<BookRow> rows, CancellationToken ct)
    {
        await before;
        var settings = _main.Settings;
        var included = rows.Where(x => x.IsIncluded && x.CanInclude).ToList();
        if (included.Count == 0 || ct.IsCancellationRequested) return;
        try
        {
            var results = await Task.Run(() => _main.Classifier.ClassifyAsync([.. included.Select(x => x.Item)], settings, null, ct), ct);
            foreach (var (row, result) in included.Zip(results))
                if (row.Result is null && row.IsIncluded) row.SetResult(result, null);
            UpdateLiveSummary();
        }
        catch (Exception e) when (e is OperationCanceledException or DbException or IOException or UnauthorizedAccessException) { } // 이어지는 분류에서 다시 하고, 문제가 있으면 그때 알린다.
    }

    /// <summary>분류하는 스레드에서 부른다. 화면은 모아서 고친다.</summary>
    private void ShowFound(IReadOnlyList<ClassifiedBook> books)
    {
        foreach (var book in books) _found.Enqueue(book);
    }

    private void FlushFound(int limit)
    {
        BookRow? last = null;
        for (var i = 0; i < limit && _found.TryDequeue(out var result); i++)
            if (_rowOf.TryGetValue(result.Item, out var row) && row.IsIncluded) (last = row).SetResult(result, null);
        if (last is null) return;
        Follow(last);
        UpdateLiveSummary();
    }

    private void UpdateLiveSummary()
    {
        if (Environment.TickCount64 - _summaryAt < 500) return;
        UpdateSummary();
        _summaryAt = Environment.TickCount64;
    }

    /// <summary>지금 처리하는 책의 줄. 화면이 이 줄을 따라 스크롤한다.</summary>
    [ObservableProperty] public partial BookRow? CurrentRow { get; set; }
    /// <summary>자동 스크롤을 하는지 여부. 작업을 시작할 때마다 켜고, 사용자가 체크를 풀 때만 꺼진다.</summary>
    [ObservableProperty] public partial bool IsFollowing { get; set; } = true;

    partial void OnCurrentRowChanged(BookRow? oldValue, BookRow? newValue)
    {
        oldValue?.IsCurrent = false;
        newValue?.IsCurrent = true;
    }

    public void StartFollowing() => IsFollowing = true;
    private void Follow(BookRow row) => CurrentRow = row;

    private Dictionary<string, BookRow> _rowByPath = [];
    private readonly ConcurrentQueue<(string Path, ItemState? State)> _files = new();
    private DispatcherTimer? _runTimer;

    /// <summary>실행하는 동안 목록에서 지금 옮기는 책을 따라간다.</summary>
    public Action<string, ItemState?> StartRun()
    {
        StartFollowing();
        _files.Clear();
        _rowByPath = Books.ToDictionary(x => x.Book.FullPath, StringComparer.OrdinalIgnoreCase);
        _runTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _runTimer.Tick += (_, _) => FlushRun();
        _runTimer.Start();
        return (path, state) => _files.Enqueue((path, state));
    }

    public void EndRun()
    {
        _runTimer?.Stop();
        _runTimer = null;
        FlushRun();
        CurrentRow = null;
        _rowByPath = [];
    }

    private void FlushRun()
    {
        BookRow? last = null;
        while (_files.TryDequeue(out var file))
        {
            if (!_rowByPath.TryGetValue(file.Path, out var row)) continue;
            last = row;
            var (text, tone) = file.State switch
            {
                null => (IsCopy ? "복사하는 중" : "옮기는 중", "Target"),
                ItemState.Done => (IsCopy ? "복사함" : "옮김", "Good"),
                ItemState.Skipped => ("건너뜀", "Caution"),
                ItemState.NeedsCheck => ("확인 필요", "Caution"),
                _ => ("실패", "Bad"),
            };
            row.SetRun(text, tone);
        }
        if (last is not null) Follow(last);
    }

    private BookRow NewRow(ScannedBook book)
    {
        var target = _target;
        return new(book, _source, () => _ = ReclassifyAsync(), IsReclassify ? x => Reclassification.MakeItem(x, target, new GenreCatalog(_main.Settings.Genres)) : null);
    }

    /// <summary>남은 책을 나눠 넣어, 끝날 때 화면이 멈추지 않게 한다.</summary>
    private async Task DrainAsync()
    {
        while (!_incoming.IsEmpty)
        {
            FlushIncoming(300);
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    private void UpdateSummary()
    {
        foreach (var filter in Filters) filter.Count = Books.Count(filter.Matches);
        if (Books.Count == 0)
        {
            Summary = !Job.IsRunning && _hasResult ? [new("찾은 책이", "없습니다", "Caution")] : [];
            return;
        }
        var classified = Books.Count(x => x.Result?.Classification.Genre is not null && !x.IsShelved);
        var series = Plan is { } now ? SimulationStats.SeriesGroups(now).Count : Books.Where(x => x.Result?.Series is not null).Select(x => x.Result!.Group).Distinct().Count();
        if (Plan is not { } plan)
        {
            Summary = [new("장르를 찾은 책", $"{classified:N0}권", "Target"), new("시리즈", $"{series:N0}개", "Series")];
            return;
        }
        if (IsReclassify)
        {
            Summary =
            [
                new("옮길 책", $"{plan.CountBooks(x => x.To is not null):N0}권", "Target"), new("그대로 둘 책", $"{plan.CountBooks(x => x.Kind == MoveKind.Keep):N0}권", "Normal"),
                new("시리즈", $"{series:N0}개", "Series"),
            ];
            return;
        }
        var books = plan.CountBooks(x => x.Kind == MoveKind.Shelve);
        var files = plan.Moves.Count(x => x.Kind == MoveKind.Shelve);
        List<SummaryItem> summary =
        [
            new("정리할 책", $"{books:N0}권{(files == books ? "" : $" (파일 {files:N0}개)")}", "Target"),
            new("시리즈", $"{series:N0}개", "Series"),
        ];
        if (plan.Moves.Count(x => x.Kind == MoveKind.Left) is var left and > 0) summary.Add(new("남길 파일", $"{left:N0}개", "Normal"));
        if (plan.Space.Required > 0 && plan.Space.Available is { } free)
            summary.Add(new("필요한 공간", $"{BookRow.FormatSize(plan.Space.Required)} (남은 공간 {BookRow.FormatSize(free)})", plan.Space.IsEnough ? "Source" : "Bad"));
        Summary = summary;
    }

    // ── 저장, 불러오기, 내보내기 ──

    private bool CanUseResult => Plan is not null && !IsUpdating && !IsStale && !_main.IsBusy;

    /// <summary>분류가 끝난 책만 담은 계획과, 나중에 이어서 할 수 있도록 저장할 전체 목록(R31).</summary>
    public async Task<(MovePlan Plan, SimulationResult List)?> SplitAsync()
    {
        if (Plan is not { } plan || _library is not { } library || Snapshot() is not { } list) return null;
        var toDuplicates = _toDuplicates.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var part = await Task.Run(() => _main.Planner.Build(plan.Source, library, plan.FindSettled(toDuplicates), [], null, _main.Closing, toDuplicates));
        return (IsCopy ? WithSpace(part) : part, list);
    }

    // ── 유사 중복 (R64) ──

    public SimilarViewModel? CompareSimilar() => Plan is { Similar.Count: > 0 } plan && !IsUpdating && !_main.IsBusy ? new SimilarViewModel(plan, Books, _toDuplicates) : null;

    /// <summary>고른 내용을 목록에 반영한다. 파일은 옮기지 않는다.</summary>
    public Task ApplySimilarAsync(SimilarViewModel choices)
    {
        foreach (var file in choices.Groups.SelectMany(x => x.Files).Where(x => x.CanChoose))
        {
            var path = file.Row!.Book.FullPath;
            if (file.Choice == SimilarChoice.ToDuplicates) _toDuplicates.Add(path);
            else _toDuplicates.Remove(path);
            if (file.Choice == SimilarChoice.Leave) file.Row.SetIncluded(false);
        }
        return ReclassifyAsync();
    }

    // ── 중복 골라 삭제 (R78) ──

    /// <summary>지금 목록과 대상 폴더의 '중복' 폴더에서, 내용이 같은 책이 따로 있는 파일을 찾는다.</summary>
    public async Task<DuplicatesViewModel?> FindDuplicatesAsync()
    {
        var plan = IsStale || IsUpdating ? null : Plan;
        var target = _main.Target.Trim();
        if (target.Length > 0 && !Directory.Exists(target)) target = "";
        if (plan is null && target.Length == 0)
        {
            Message = "대상 폴더를 지정하거나 [바로 분류]를 먼저 해 주세요.";
            return null;
        }
        IReadOnlyList<DuplicateFile>? found = null;
        await RunJobAsync(async progress =>
        {
            var ct = _main.Closing;
            found = await Task.Run(() => new DuplicateRemover(_main.Comparer).Find(plan, target.Length == 0 ? null : TargetLibrary.Read(target, progress, ct), progress, ct), ct);
            return found.Count == 0 ? "지울 수 있는 중복이 없습니다" : $"중복 {found.Count:N0}개를 찾았습니다";
        }, notify: false);
        if (found is { Count: 0 }) Notice = "내용이 완전히 같은 책이 없습니다.";
        return found is { Count: > 0 } ? new DuplicatesViewModel(found, plan is null ? "" : _source, target) : null;
    }

    public async Task RemoveDuplicatesAsync(IReadOnlyList<DuplicateFile> chosen)
    {
        IReadOnlyList<RemovedDuplicate> results = [];
        await RunJobAsync(async progress =>
        {
            results = await Task.Run(() => new DuplicateRemover(_main.Comparer).Remove(chosen, progress, _main.Closing));
            return $"중복 {results.Count(x => x.Reason is null):N0}개를 휴지통으로 보냈습니다";
        }, notify: false);
        await ShowRemovedAsync([.. results.Select(x => (x.File.Path, x.Reason))]);
    }

    // ── 고른 책 삭제 (R82) ──

    /// <summary>삭제 단추의 글. 여러 권을 골랐으면 몇 개인지 보여준다.</summary>
    public string RemoveText => _selection.Count > 1 ? $"고른 책 {_selection.Count:N0}개 삭제" : "고른 책 삭제";

    private bool CanRemoveBooks => !IsSimulation && _selection.Count > 0 && !IsUpdating && _main.Execution?.CanRemoveDuplicates == true;

    [RelayCommand(CanExecute = nameof(CanRemoveBooks))]
    private async Task RemoveBooksAsync()
    {
        var chosen = _selection.ToList();
        var names = chosen.Take(5).Select(x => $"· {x.FileName}").ToList();
        if (chosen.Count > names.Count) names.Add($"외 {chosen.Count - names.Count:N0}개");
        if (chosen.Count(x => x.IsShelved || IsReclassify) is var shelved and > 0) names.Add($"{Environment.NewLine}대상 폴더에 이미 정리된 책 {shelved:N0}개가 들어 있습니다.");
        var text = $"""
            파일 {chosen.Count:N0}개({BookRow.FormatSize(chosen.Sum(x => x.Size))})를 지웁니다.

            {string.Join(Environment.NewLine, names)}

            [되돌리기]로는 되살릴 수 없습니다. 필요하면 Windows 휴지통에서 복원하세요.
            """;
        if (!await _main.Confirm("고른 책을 휴지통으로 보낼까요?", text, "휴지통으로 보내기", "취소") || _main.Execution?.CanRemoveDuplicates != true) return;
        await ShowRemovedAsync(await RemoveFilesAsync([.. chosen.Select(x => x.Book)]));
    }

    /// <summary>사용자가 확인한 파일을 휴지통으로 보낸다. 책장(R85)도 함께 쓴다.</summary>
    public async Task<IReadOnlyList<(string Path, string? Reason)>> RemoveFilesAsync(IReadOnlyList<ScannedBook> files)
    {
        IReadOnlyList<RemovedBook> results = [];
        await RunJobAsync(async progress =>
        {
            results = await Task.Run(() => new BookRemover().Remove(files, progress, _main.Closing));
            return $"파일 {results.Count(x => x.Reason is null):N0}개를 휴지통으로 보냈습니다";
        }, notify: false);
        return [.. results.Select(x => (x.Book.FullPath, x.Reason))];
    }

    /// <summary>지우지 않은 파일과 이유. 모두 지웠으면 빈 글.</summary>
    public static string DescribeKept(IReadOnlyList<(string Path, string? Reason)> results) => results.Where(x => x.Reason is not null).ToList() is { Count: > 0 } kept
        ? $"{kept.Count:N0}개는 지우지 않았습니다. {string.Join(" / ", kept.Take(3).Select(x => $"{Path.GetFileName(x.Path)}: {x.Reason}"))}" : "";

    /// <summary>지운 책을 목록에서 빼고, 남은 책의 시리즈와 중복을 다시 계산한다.</summary>
    public async Task ShowRemovedAsync(IReadOnlyList<(string Path, string? Reason)> results)
    {
        var removed = results.Where(x => x.Reason is null).Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (DescribeKept(results) is { Length: > 0 } kept) Message = kept;
        if (removed.Count == 0) return;
        _main.Simulation.MarkOutdated();
        if (Books.Count == 0) return;
        SetSelection([]);
        _toDuplicates.ExceptWith(removed);
        foreach (var row in Books.Where(x => removed.Contains(x.Book.FullPath)).ToList()) Books.Remove(row);
        if (Books.Count == 0)
        {
            Clear();
            return;
        }
        await RereadLibraryAsync();
    }

    /// <summary>책장에서 책을 옮긴 뒤, 목록의 이동할 위치를 바뀐 폴더에 맞춘다(R83).</summary>
    public async Task OnShelfMovedAsync(IReadOnlySet<string> files)
    {
        if (Plan is null) return;
        if (IsReclassify || Books.Any(x => !x.IsShelved && files.Contains(x.Book.FullPath))) MarkOutdated();
        else await RereadLibraryAsync();
    }

    private async Task RereadLibraryAsync()
    {
        try { await ReadLibraryAsync(null, _main.Closing); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MarkOutdated();
            return;
        }
        await ReclassifyAsync();
    }

    private SimulationResult? Snapshot()
    {
        if (Plan is not { } plan) return null;
        var books = Books.Where(x => !x.IsShelved).ToList();
        var files = plan.Moves.Select(x => x.File).Concat(books.Select(x => x.Book)).Select(x => new ComparedFile(x.FullPath, x.Size, x.LastWriteTimeUtc));
        return new SimulationResult(_source, _target, [.. books.Select(x => x.Result).OfType<ClassifiedBook>()],
            [.. books.Where(x => x.Result is null).Select(x => x.Book)], _main.Comparer.Export(files)) { UsesOnline = _usesOnline, UsesAi = _usesAi, ToDuplicates = [.. _toDuplicates] };
    }

    [RelayCommand(CanExecute = nameof(CanUseResult))]
    private async Task SaveResultAsync()
    {
        var result = Snapshot()!;
        try
        {
            await Task.Run(() => _main.Simulations.Save(result));
            Job.Text = $"결과를 저장했습니다  {DateTime.Now:HH:mm}";
            Message = "";
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Message = $"결과를 저장하지 못했습니다. {e.Message}";
        }
    }

    /// <summary>책 분류 탭에 목록만 넘긴다. 파일은 옮기지 않는다(R56).</summary>
    [RelayCommand(CanExecute = nameof(CanUseResult))]
    private Task SendToWorkAsync() => _main.SendToWorkAsync(Snapshot()!);

    /// <summary>저장한 분류를 그대로 쓰고, 대상 폴더의 지금 상태로 계획만 다시 만든다(R48).</summary>
    public Task RestoreAsync(SimulationResult saved, string doneText) => RunJobAsync(async progress =>
    {
        Reset(saved.Source, saved.Target);
        (_usesOnline, _usesAi) = (saved.UsesOnline, saved.UsesAi);
        _main.Comparer.Import(saved.Hashes);
        _toDuplicates.UnionWith(saved.ToDuplicates);
        await AddSavedAsync(saved);
        var ct = _main.Closing;
        await ReadLibraryAsync(progress, ct);
        var library = _library!;
        var (changed, plan, tree) = await Task.Run(() =>
        {
            var changed = MovePlan.FindChanged(saved.Classified.Select(x => x.Item.Book), ct);
            var plan = _main.Planner.Build(saved.Source, library, saved.Classified, saved.Skipped, progress, ct, _toDuplicates, ClassifiedOnly);
            return (changed, plan, ShelfTree.Build(plan, library));
        });
        Show(saved.Classified, plan, tree);
        _hasResult = true;
        if (changed.Count > 0)
            Message = $"결과를 만든 뒤 바뀌었거나 사라진 파일이 {changed.Count:N0}개 있습니다. {(IsSimulation ? "다시 실행해 주세요." : "실행하면 건너뛰므로, 함께 정리하려면 다시 분류해 주세요.")} {string.Join(", ", changed.Take(3).Select(x => x.FileName))}";
        return $"{doneText}  파일 {Books.Count(x => !x.IsShelved):N0}개";
    });

    /// <param name="Changed">목록을 만든 뒤 바뀌었거나 사라진 파일.</param>
    /// <param name="IsDifferent">대상 폴더가 바뀌어 이동할 위치가 달라졌는지 여부.</param>
    public sealed record Recheck(IReadOnlyList<ScannedBook> Changed, bool IsDifferent);

    /// <summary>실행 직전에 파일과 대상 폴더를 다시 확인하고, 달라졌으면 목록을 고친다(R48). 확인하지 못하면 null.</summary>
    public async Task<Recheck?> RecheckAsync()
    {
        Recheck? result = null;
        await RunJobAsync(async progress =>
        {
            var (old, source, ct) = (Plan!, _source, _main.Closing);
            await ReadLibraryAsync(progress, ct);
            var library = _library!;
            var rows = Books.Where(x => !x.IsShelved).ToList();
            var classified = rows.Select(x => x.Result).OfType<ClassifiedBook>().ToList();
            var skipped = rows.Where(x => x.Result is null).Select(x => x.Book).ToList();
            var (plan, tree, changed) = await Task.Run(() =>
            {
                var plan = _main.Planner.Build(source, library, classified, skipped, progress, ct, _toDuplicates, ClassifiedOnly);
                return (plan, ShelfTree.Build(plan, library), MovePlan.FindChanged(plan.Movable.Select(x => x.File), ct));
            }, ct);
            var isDifferent = !Places(old).SetEquals(Places(plan));
            if (isDifferent) Show(classified, plan, tree);
            else ApplyPlan(plan, tree);
            result = new Recheck(changed, isDifferent);
            return isDifferent ? "목록을 고쳤습니다" : "실행할 준비가 되었습니다";
        });
        return result;

        static HashSet<(string, MoveKind, string?)> Places(MovePlan plan) => [.. plan.Moves.Select(x => (x.File.FullPath, x.Kind, x.To))];
    }

    public async Task ExportCsvAsync(string path)
    {
        var plan = Plan!;
        try
        {
            await Task.Run(() =>
            {
                using var stream = File.Create(path);
                PlanCsv.Write(stream, plan);
            });
            Job.Text = $"CSV로 저장했습니다  {Path.GetFileName(path)}";
            Message = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = $"CSV 파일을 저장하지 못했습니다. Excel에서 열려 있으면 닫고 다시 시도해 주세요. {e.Message}";
        }
    }

    public void OnBusyChanged()
    {
        RunCommand.NotifyCanExecuteChanged();
        SaveResultCommand.NotifyCanExecuteChanged();
        SendToWorkCommand.NotifyCanExecuteChanged();
        RemoveBooksCommand.NotifyCanExecuteChanged();
    }

    // ── 선택한 책의 정보와 수정 ──

    private IReadOnlyList<BookRow> _selection = [];

    public IReadOnlyList<GenreDefinition> Genres => _main.Settings.Genres;
    [ObservableProperty] public partial IReadOnlyList<string> SubGenres { get; set; } = [];
    /// <summary>정보를 보여줄 책. 여러 권을 골랐으면 null.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenFileCommand), nameof(OpenFolderCommand))]
    public partial BookRow? SelectedBook { get; set; }
    [ObservableProperty] public partial bool HasSelection { get; set; }
    [ObservableProperty] public partial string SelectionText { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TurnCoverCommand))] public partial ImageSource? Cover { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyGenreCommand))]
    public partial GenreDefinition? EditGenre { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyGenreCommand))]
    public partial string? EditSubGenre { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Details { get; set; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyGenreCommand))]
    public partial string? EditDetail { get; set; }
    [ObservableProperty] public partial string EditScope { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(BindSeriesCommand), nameof(RenameSeriesCommand))]
    public partial string EditSeries { get; set; } = "";

    public void SetSelection(IReadOnlyList<BookRow> rows)
    {
        _selection = rows;
        HasSelection = rows.Count > 0;
        OnPropertyChanged(nameof(RemoveText));
        RemoveBooksCommand.NotifyCanExecuteChanged();
        MakeSeriesCommand.NotifyCanExecuteChanged();
        SelectedBook = rows.Count == 1 ? rows[0] : null;
        SelectionText = rows.Count > 1 ? $"{rows.Count:N0}개를 골랐습니다" : "";
        LoadEditor();
        LoadCover();
    }

    partial void OnEditGenreChanged(GenreDefinition? value)
    {
        SubGenres = value is null ? [] : [.. value.Parents, GenreCatalog.Other];
        EditSubGenre = value is null ? null : GenreCatalog.Other;
    }

    partial void OnEditSubGenreChanged(string? value)
    {
        Details = value is null || EditGenre is null ? [] : [.. EditGenre.DetailsOf(value), GenreCatalog.Other];
        EditDetail = value is null ? null : GenreCatalog.Other;
    }

    private List<ClassifiedBook> SelectedResults => [.. _selection.Select(x => x.Result).OfType<ClassifiedBook>()];

    private void LoadEditor()
    {
        var results = SelectedResults;
        var genre = results.Select(x => x.Classification.Genre).Distinct().ToList() is [var one] ? one : null;
        EditGenre = Genres.FirstOrDefault(x => x.Name == genre);
        if (EditGenre is not null)
        {
            var subs = results.Select(x => x.Classification.SubGenre).Distinct().ToList();
            EditSubGenre = subs.Select(x => x is null ? GenreCatalog.Other : GenreCatalog.ParentOf(x)).Distinct().ToList() is [var parent] ? parent : null;
            if (EditSubGenre is not null) EditDetail = subs is [var sub] ? GenreCatalog.DetailOf(sub) ?? GenreCatalog.Other : null;
        }
        EditSeries = SuggestSeries(results);
        var files = results.Select(x => x.Group).Distinct().Sum(x => x.Count);
        EditScope = results.Count switch
        {
            0 => _selection.Any(x => x.CanInclude) ? "정리 대상에 포함하면 장르를 정할 수 있습니다." : "",
            _ when files > results.Count => $"시리즈 등 관련 파일 {files:N0}개에 함께 적용",
            1 => "",
            _ => $"고른 책 {results.Count:N0}개에 적용됩니다.",
        };
        ApplyGenreCommand.NotifyCanExecuteChanged();
        ClearEditsCommand.NotifyCanExecuteChanged();
        BindSeriesCommand.NotifyCanExecuteChanged();
        MakeSeriesCommand.NotifyCanExecuteChanged();
        RenameSeriesCommand.NotifyCanExecuteChanged();
        UnbindSeriesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>대상 폴더의 시리즈 폴더에 이미 있는 책. 재분류 목록이 아니면 옮길 수 없다.</summary>
    private static bool IsFixed(BookItem x) => x is { Shelf.Series: not null, CurrentFolder: null };
    private bool CanApplyGenre => EditGenre is not null && EditSubGenre is not null && EditDetail is not null && _selection.Any(x => x.Result is not null);
    private bool CanClearEdits => _selection.Any(x => x.IsEdited);
    private bool HasSeriesName => TextKey.ForTitle(EditSeries).Length > 0;
    private bool CanBindSeries => HasSeriesName && _selection.Any(x => x.Result is not null);
    private bool CanUnbindSeries => _selection.Any(x => x.Result is not null);
    /// <summary>시리즈 하나만 골랐을 때 이름을 바꿀 수 있다.</summary>
    private bool CanRenameSeries => HasSeriesName && SelectedResults is { Count: > 0 } results &&
        results.All(x => x.Series is not null && ReferenceEquals(x.Group, results[0].Group)) && EditSeries.Trim() != results[0].Series;

    [RelayCommand(CanExecute = nameof(CanApplyGenre))]
    private Task ApplyGenreAsync()
    {
        var groups = SelectedResults.DistinctBy(x => x.Group).Select(x => (x.Group, x.Series)).ToList();
        var genre = EditGenre!.Name;
        var sub = EditSubGenre == GenreCatalog.Other ? null : EditDetail == GenreCatalog.Other ? EditSubGenre : GenreNode.PathOf(EditSubGenre!, EditDetail!);
        return _main.ChangeCorrectionsAsync(this, x => x.Save(groups, genre, sub));
    }

    [RelayCommand(CanExecute = nameof(CanClearEdits))]
    private Task ClearEditsAsync()
    {
        var books = _selection.Where(x => x.IsEdited).SelectMany(x => x.Result!.Group).Distinct().ToList();
        return _main.ChangeCorrectionsAsync(this, x => x.Remove(books));
    }

    private static string SuggestSeries(IReadOnlyList<ClassifiedBook> books) => SeriesName.Suggest(books.Select(x => x.Series), [.. books.Select(x => x.Item)]);
    private bool CanMakeSeries => SelectedResults.Count(x => !IsFixed(x.Item)) > 0 && SelectedResults.Count > 1;

    /// <summary>고른 여러 권을 시리즈로 묶는다. 이름을 묻는 창을 연다(R87).</summary>
    [RelayCommand(CanExecute = nameof(CanMakeSeries))]
    private Task MakeSeriesAsync()
    {
        var results = SelectedResults;
        var all = results.SelectMany(x => x.Group).Distinct().Count();
        var request = new SeriesRequest($"고른 책 {results.Count:N0}개를 시리즈로 묶습니다", [.. results.Select(x => x.Item.Book.FileName)],
            (all > results.Count ? $"함께 묶여 있던 책까지 모두 {all:N0}개가 한 시리즈가 됩니다. " : "") + "파일은 아직 옮기지 않습니다. 목록의 이동할 위치만 바뀝니다.") { Name = SuggestSeries(results) };
        if (!_main.AskSeries(request)) return Task.CompletedTask;
        EditSeries = request.Name;
        return BindSeriesAsync();
    }

    [RelayCommand(CanExecute = nameof(CanBindSeries))]
    private Task BindSeriesAsync()
    {
        var name = EditSeries.Trim();
        var key = TextKey.ForTitle(name);
        // 같은 책의 다른 형식과, 함께 고른 시리즈의 다른 권도 묶는다. 이미 시리즈 폴더에 있는 책은 그대로 둔다.
        var books = SelectedResults.SelectMany(x => x.Group).Distinct().Where(x => !IsFixed(x)).ToList();
        if (books.Count == 1 && !Books.Any(x => x.Result?.Series is { } series && TextKey.ForTitle(series) == key && !x.Result.Group.Contains(books[0])))
        {
            Message = $"'{name}' 시리즈에 함께 묶을 책이 없습니다. 두 권 이상을 고르거나, 이미 있는 시리즈 이름을 적어 주세요.";
            return Task.CompletedTask;
        }
        return _main.ChangeCorrectionsAsync(this, x => x.SaveSeries(books, name, isRename: false));
    }

    [RelayCommand(CanExecute = nameof(CanRenameSeries))]
    private Task RenameSeriesAsync()
    {
        var result = SelectedResults[0];
        if (result.Group.Any(IsFixed))
        {
            Message = $"'{result.Series}' 시리즈 폴더가 대상 폴더에 이미 있어 이름을 바꿀 수 없습니다.";
            return Task.CompletedTask;
        }
        var name = EditSeries.Trim();
        return _main.ChangeCorrectionsAsync(this, x => x.SaveSeries(result.Group, name, isRename: true));
    }

    [RelayCommand(CanExecute = nameof(CanUnbindSeries))]
    private Task UnbindSeriesAsync()
    {
        var books = SelectedResults.Select(x => x.Item).Where(x => !IsFixed(x)).ToList();
        return _main.ChangeCorrectionsAsync(this, x => x.SaveSeries(books, null, isRename: false));
    }

    public void OnSettingsChanged()
    {
        if (IsReclassify)
            foreach (var row in Books) if (!row.IsShelved) row.ForgetItem();
        OnPropertyChanged(nameof(Genres));
        LoadEditor();
    }

    // ── 표지와 열기 (R61) ──

    /// <param name="isTurned">보고 있는 표지를 돌렸는지 여부. 새 그림이 나올 때까지 지금 그림을 둔다.</param>
    private async void LoadCover(bool isTurned = false)
    {
        _coverLoad?.Cancel();
        if (!isTurned) Cover = null;
        if (SelectedBook is not { } row) return;
        var load = _coverLoad = new CancellationTokenSource();
        try
        {
            if (!isTurned) await Task.Delay(120, load.Token); // 방향키로 빠르게 넘길 때 모두 읽지 않는다.
            var image = await CoverImage.LoadAsync(row.Book, load.Token);
            if (!load.IsCancellationRequested) Cover = image;
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>누운 표지를 90도 돌린다(R109). 책 파일은 고치지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanTurnCover))]
    private async Task TurnCoverAsync()
    {
        if (SelectedBook is { } row && await CoverImage.TurnAsync(row.Book) is { Length: > 0 } problem) Message = problem;
    }

    private bool CanTurnCover => Cover is not null;

    private void OnCoverTurned(IReadOnlyList<ScannedBook> books)
    {
        if (SelectedBook is { } row && books.Any(x => CoverTurnStore.IsSame(row.Book, x))) LoadCover(isTurned: true);
    }

    private bool CanOpen => SelectedBook is not null;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenFile() => Message = BookOpener.OpenFile(SelectedBook!.Book.FullPath);

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenFolder() => Message = BookOpener.OpenFolder(SelectedBook!.Book.FullPath);
}
