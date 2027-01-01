using System.Collections.ObjectModel;
using System.Data.Common;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BookShelfSorter.Core.Ai;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;
using BookShelfSorter.Core.Watching;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

/// <summary>Windows 알림 하나.</summary>
/// <param name="OnClick">알림을 눌러 창을 연 뒤에 할 일.</param>
public sealed record AppNotice(string Title, string Text, Action? OnClick = null);

/// <summary>두 탭이 함께 쓰는 폴더, 설정, 직접 수정한 분류를 관리한다(R58).</summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>화면 오른쪽 위에 보여주는 버전(R86). Directory.Build.props의 값이 그대로 나온다.</summary>
    public static string Version { get; } = $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    private readonly SettingsStore _store;
    private readonly CorrectionStore _corrections;
    private readonly CancellationTokenSource _closing = new();
    private Task _hashing = Task.CompletedTask;

    public MainViewModel(SettingsStore store)
    {
        _store = store;
        _corrections = new CorrectionStore(store.DataDirectory);
        Simulations = new SimulationStore(store.DataDirectory);
        Classifier = new ClassificationService(_corrections, [new FileInfoStage()]);
        Online = new OnlineAccess(store.DataDirectory);
        Ai = new AiAccess(store.DataDirectory, Online.Keys);
        Planner = new MovePlanner(Comparer);
        Settings = store.Load();
        CoverImage.UseStores(new CoverTurnStore(store.DataDirectory), new CoverPickStore(store.DataDirectory));
        Work = new BookListViewModel(this, "책 분류", isSimulation: false);
        Simulation = new BookListViewModel(this, "분류 시뮬레이션", isSimulation: true);
        Execution = new ExecutionViewModel(this, store.DataDirectory);
        Statistics = new StatisticsViewModel(this, store.DataDirectory);
        Bookshelf = new BookshelfViewModel(this, store.DataDirectory);
        Desk = new ReadingDeskViewModel(this, store.DataDirectory);
        ActiveJob = Work.Job;
        Source = Settings.Source;
        Target = Settings.Target;
        RecentSources = new(Settings.RecentSources);
        RecentTargets = new(Settings.RecentTargets);
        Backups = new BackupService(store, _corrections);
        _sourceChanged.Tick += (_, _) => UpdateWatcher();
    }

    public BookListViewModel Work { get; }
    public BookListViewModel Simulation { get; }
    public ExecutionViewModel Execution { get; }
    public StatisticsViewModel Statistics { get; }
    public BookshelfViewModel Bookshelf { get; }
    public ReadingDeskViewModel Desk { get; }
    public const int StatisticsTab = 2, BookshelfTab = 3, DeskTab = 4;
    public ClassificationService Classifier { get; }
    public OnlineAccess Online { get; }
    public AiAccess Ai { get; }
    /// <summary>제목, 내용, 실행 단추와 취소 단추의 이름을 받아 사용자에게 확인한다.</summary>
    public Func<string, string, string, string, Task<bool>> Confirm { get; set; } = (_, _, _, _) => Task.FromResult(false);
    /// <summary>시리즈 이름을 묻는다. 취소하면 false.</summary>
    public Func<SeriesRequest, bool> AskSeries { get; set; } = _ => false;
    /// <summary>고른 책을 넣을 시리즈를 묻는다(R93).</summary>
    public Func<AddToSeriesRequest, bool> AskAddToSeries { get; set; } = _ => false;
    /// <summary>온라인에서 찾은 표지를 보여주고 고르게 한다(R116).</summary>
    public Func<CoverSearchViewModel, bool> AskCovers { get; set; } = _ => false;
    /// <summary>PC의 그림 파일을 고르게 한다(R115). 취소하면 null.</summary>
    public Func<string?> AskPicture { get; set; } = () => null;
    public ContentComparer Comparer { get; } = new();
    public MovePlanner Planner { get; }
    public SimulationStore Simulations { get; }
    public AppSettings Settings { get; private set; }
    public CancellationToken Closing => _closing.Token;

    public ObservableCollection<string> RecentSources { get; }
    public ObservableCollection<string> RecentTargets { get; }

    [ObservableProperty] public partial string Source { get; set; } = "";
    [ObservableProperty] public partial string Target { get; set; } = "";
    [ObservableProperty] public partial int SelectedTab { get; set; }
    /// <summary>창 아래쪽에 보여줄 작업. 마지막에 시작한 작업이다(R60).</summary>
    [ObservableProperty] public partial JobViewModel ActiveJob { get; set; }
    /// <summary>실제 작업과 시뮬레이션은 동시에 실행하지 않는다(R59).</summary>
    [ObservableProperty] public partial bool IsBusy { get; set; }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == StatisticsTab) Statistics.OnShown();
        if (value == BookshelfTab) Bookshelf.OnShown();
        if (value == DeskTab) Desk.OnShown();
    }

    partial void OnSourceChanged(string value)
    {
        CheckStale();
        _sourceChanged.Stop();
        _sourceChanged.Start(); // 입력하는 동안에는 기다린다.
    }
    partial void OnTargetChanged(string value) => CheckStale();

    private void CheckStale()
    {
        Work.CheckStale();
        Simulation.CheckStale();
    }

    public void OnJobChanged(BookListViewModel list)
    {
        if (list.Job.IsRunning) ActiveJob = list.Job;
        var wasBusy = IsBusy;
        IsBusy = Work.Job.IsRunning || Simulation.Job.IsRunning;
        Work.OnBusyChanged();
        Simulation.OnBusyChanged();
        Execution?.OnStateChanged();
        if (IsBusy == wasBusy) return;
        Statistics?.OnBusyChanged();
        Bookshelf?.OnBusyChanged();
        OpenNewBooksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>직접 수정한 내용을 저장하고 두 탭에 모두 반영한다.</summary>
    /// <returns>저장했으면 true.</returns>
    public async Task<bool> ChangeCorrectionsAsync(BookListViewModel? list, Action<CorrectionStore> change)
    {
        var shown = list ?? Work;
        try
        {
            await Task.Run(() => change(_corrections));
            shown.Message = "";
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            shown.Message = $"수정한 내용을 저장하지 못했습니다. {e.Message}";
            return false;
        }
        await ReclassifyAsync(list);
        return true;
    }

    /// <summary>책장에서 옮기는 책의 장르를 기억한다(R83). 옮긴 뒤에도 기록이 새 위치를 따라간다.</summary>
    public void RememberGenre(IReadOnlyList<(IReadOnlyList<BookItem> Books, string? SeriesName)> groups, string genre, string? subGenre) => _corrections.Save(groups, genre, subGenre);

    /// <summary>책장에서 묶은 시리즈를 기억한다(R90). 저자가 달라도 재분류할 때 나뉘지 않는다.</summary>
    public void RememberSeries(IReadOnlyList<(IReadOnlyList<BookItem> Books, string? SeriesName)> groups, string genre, string? subGenre)
    {
        _corrections.Save(groups, genre, subGenre);
        foreach (var (books, name) in groups) _corrections.SaveSeries(books, name, isRename: false);
    }

    /// <summary>책장에서 푼 책을 기억한다(R110).</summary>
    public void RememberUnbound(IReadOnlyList<ShelfBook> books) => ShelfMove.RememberUnbound(_corrections, books);

    private async Task ReclassifyAsync(BookListViewModel? first)
    {
        first ??= Work;
        await first.ReclassifyAsync();
        await (first == Work ? Simulation : Work).ReclassifyAsync();
    }

    /// <summary>파일을 옮겨도 수정 기록을 찾을 수 있도록 내용의 해시를 뒤에서 구한다.</summary>
    public void FillHashes()
    {
        if (!_hashing.IsCompleted) return;
        _hashing = Task.Run(() =>
        {
            try { _corrections.FillHashes(_closing.Token); }
            catch (Exception e) when (e is OperationCanceledException or DbException or IOException or UnauthorizedAccessException) { } // 다음 분류 때 다시 시도한다.
        });
    }

    public bool CanUseOnline => Settings.UseOnline && Online.CanAsk(Settings);
    /// <summary>AI는 켜 둔 경우에만 쓴다(R8, R46).</summary>
    public bool CanUseAi => Settings.UseAi && Ai.LoadKey() is not null;

    /// <summary>AI에 묻기 전에 권수와 예상 비용을 보여준다. 분류하는 스레드에서 부른다.</summary>
    public Task<bool> ConfirmAiAsync(AiEstimate estimate) =>
        Application.Current.Dispatcher.InvokeAsync(() => Confirm("AI로 분류할까요?", AiAccess.Describe(estimate), "AI로 분류", "건너뛰기")).Task.Unwrap();

    /// <summary>전체 시뮬레이션을 시작할 수 있는지 확인하고, 처음이면 동의를 받는다(R9).</summary>
    /// <returns>시작할 수 없는 이유. 동의하지 않았으면 빈 문자열, 시작할 수 있으면 null.</returns>
    public async Task<string?> PrepareOnlineAsync()
    {
        // 온라인 키가 없어도 AI를 켜 두었으면 AI만으로 진행한다.
        if (!Online.CanAsk(Settings)) return CanUseAi ? null : "조회할 수 있는 온라인 서비스가 없습니다. 설정의 [온라인 조회]에서 서비스를 켜고 인증키를 입력하거나, [빠른]을 골라 주세요.";
        if (Settings.UseOnline) return null;
        if (!await Confirm(OnlineAccess.ConsentTitle, OnlineAccess.ConsentText, "동의하고 사용", "취소")) return "";
        SaveSettings(Settings with { UseOnline = true });
        return null;
    }

    /// <summary>설정에서 끄지 않았으면 작업하는 동안 절전 모드를 막는다(R62).</summary>
    public IDisposable? StayAwake() => Settings.KeepAwake ? new KeepAwake("이북을 정리하는 중입니다.") : null;

    public async Task SendToWorkAsync(SimulationResult result)
    {
        Execution.CloseRecord();
        SelectedTab = 0;
        await Work.RestoreAsync(result, "시뮬레이션 결과를 받았습니다");
    }

    public async Task LoadSimulationAsync(long id, BookListViewModel list)
    {
        SimulationResult? saved;
        try
        {
            saved = await Task.Run(() => Simulations.Load(id));
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            list.Message = $"저장한 결과를 읽지 못했습니다. {e.Message}";
            return;
        }
        if (saved is null)
        {
            list.Message = "저장한 결과를 읽을 수 없습니다. 이 버전에서 만들지 않았거나 손상되었습니다.";
            return;
        }
        Source = saved.Source;
        Target = saved.Target;
        await list.RestoreAsync(saved, "저장한 결과를 불러왔습니다");
    }

    public void RememberFolders()
    {
        Source = PathRules.Normalize(Source);
        if (!string.IsNullOrWhiteSpace(Target)) Target = PathRules.Normalize(Target);
        SaveRecent(Source, Target);
    }

    /// <summary>폴더를 고르면 바로 저장해, 다음에 폴더 찾기를 그 자리에서 연다(R81).</summary>
    public void PickSource(string? folder)
    {
        if (folder is null) return;
        Source = folder;
        SaveRecent(folder, "");
    }

    public void PickTarget(string? folder)
    {
        if (folder is null) return;
        Target = folder;
        SaveRecent("", folder);
    }

    private void SaveRecent(string usedSource, string usedTarget)
    {
        SaveSettings(Settings with
        {
            RecentSources = AppSettings.AddRecent(Settings.RecentSources, usedSource),
            RecentTargets = AppSettings.AddRecent(Settings.RecentTargets, usedTarget),
        });
        // 최근 목록에서 고른 항목이 빠지면 입력 상자가 비워지므로, 목록을 바꾼 뒤 다시 넣는다.
        var (source, target) = (Source, Target);
        Replace(RecentSources, Settings.RecentSources);
        Replace(RecentTargets, Settings.RecentTargets);
        Source = source;
        Target = target;
    }

    /// <summary>목록을 비우지 않고 자리만 맞춘다.</summary>
    private static void Replace(ObservableCollection<string> list, IReadOnlyList<string> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            var old = list.IndexOf(values[i]);
            if (old < 0) list.Insert(i, values[i]);
            else if (old != i) list.Move(old, i);
        }
        while (list.Count > values.Count) list.RemoveAt(list.Count - 1);
    }

    public void SaveSettings(AppSettings settings)
    {
        Settings = settings with { Source = Source.Trim(), Target = Target.Trim() };
        try
        {
            _store.Save(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Work.Message = Simulation.Message = $"설정을 저장하지 못했습니다. {e.Message}";
        }
    }

    /// <param name="rename">장르 이름을 바꿨으면 이전 이름을 새 이름으로 바꾸는 함수.</param>
    public async Task ApplySettingsAsync(AppSettings settings, Func<string, string?, (string, string?)>? rename)
    {
        SaveSettings(settings);
        UpdateWatcher();
        Work.OnSettingsChanged();
        Simulation.OnSettingsChanged();
        Statistics.OnSettingsChanged();
        Bookshelf.OnSettingsChanged();
        if (rename is null) await ReclassifyAsync(null);
        else await ChangeCorrectionsAsync(null, x => x.Rename(rename));
    }

    // ── 백업과 복원 (R65) ──

    public BackupService Backups { get; }

    public Task<int> CountCorrectionsAsync() => Task.Run(() => _corrections.Export().Count);

    /// <returns>복원하기 전에 자동으로 만든 백업 파일.</returns>
    public async Task<string> RestoreAsync(SettingsBackup backup)
    {
        var current = Settings with { Source = Source.Trim(), Target = Target.Trim() };
        var (restored, savedAs) = await Task.Run(() => Backups.Restore(backup, current));
        await ApplySettingsAsync(restored, null);
        return savedAs;
    }

    // ── 알림 (R62) ──

    public event Action<AppNotice>? Notified;
    /// <summary>창이 앞에 있어 사용자가 보고 있는지 알려 준다.</summary>
    public Func<bool> IsInFront { get; set; } = () => true;

    /// <param name="always">보고 있어도 알린다. 분류처럼 자주 하는 일은 다른 창을 볼 때만 알린다.</param>
    public void NotifyDone(string title, string text, bool always)
    {
        if (Settings.NotifyWhenDone && (always || !IsInFront())) Notified?.Invoke(new AppNotice(title, text));
    }

    // ── 폴더 감시 (R67) ──

    private readonly DispatcherTimer _sourceChanged = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly HashSet<string> _newBooks = new(StringComparer.OrdinalIgnoreCase);
    private FolderWatcher? _watcher;
    private ScanOptions? _watched;

    /// <summary>아래쪽 상태 표시줄에 보여줄 감시 상태. 꺼져 있으면 비어 있다.</summary>
    [ObservableProperty] public partial string WatchText { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenNewBooksCommand))] public partial string NewBooksText { get; set; } = "";

    /// <summary>설정과 소스 폴더에 맞춰 감시를 시작하거나 멈춘다.</summary>
    public void UpdateWatcher()
    {
        _sourceChanged.Stop();
        var source = Source.Trim();
        if (!Settings.WatchSource || PathRules.CheckSource(source) is not null)
        {
            StopWatcher();
            WatchText = Settings.WatchSource ? "폴더 감시: 소스 폴더를 찾을 수 없어 기다리는 중" : "";
            return;
        }
        source = PathRules.Normalize(source);
        if (_watcher is not null && _watched is { } old && old.Source.Equals(source, StringComparison.OrdinalIgnoreCase) &&
            old.IncludeSubfolders == Settings.IncludeSubfolders && old.ExcludedFolders.SequenceEqual(Settings.ExcludedFolders)) return;
        StopWatcher();
        _watched = new ScanOptions { Source = source, IncludeSubfolders = Settings.IncludeSubfolders, ExcludedFolders = Settings.ExcludedFolders };
        FolderWatcher? watcher = null;
        watcher = new FolderWatcher(_watched, new WatchOptions(), x => Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (watcher == _watcher) OnNewBooks(x);
        }));
        _watcher = watcher;
        if (Execution.IsExecuting) watcher.Pause();
        WatchText = $"폴더 감시 중: {source}";
    }

    private void StopWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        _watched = null;
        _newBooks.Clear();
        ShowNewBooks();
    }

    public void PauseWatcher() => _watcher?.Pause();

    /// <param name="files">방금 옮기거나 되돌린 파일의 원래 위치. 모르면 null이고, 처음부터 다시 감시한다.</param>
    public async Task ResumeWatcherAsync(IReadOnlyList<string>? files)
    {
        if (_watcher is { } watcher && files is not null) await Task.Run(() => watcher.Resume(files));
        else if (_watcher is not null)
        {
            StopWatcher();
            UpdateWatcher();
        }
        await Task.Run(() => _newBooks.RemoveWhere(x => !File.Exists(x)));
        ShowNewBooks();
    }

    private void OnNewBooks(IReadOnlyList<string> files)
    {
        _newBooks.UnionWith(files);
        ShowNewBooks();
        var names = string.Join(", ", files.Take(2).Select(Path.GetFileName));
        Notified?.Invoke(new AppNotice($"새 책 {files.Count:N0}개가 들어왔습니다", $"{names}{(files.Count > 2 ? $" 외 {files.Count - 2:N0}개" : "")}{Environment.NewLine}누르면 확인 목록을 엽니다. 자동으로 옮기지 않습니다.",
            () => OpenNewBooksCommand.Execute(null)));
    }

    private void ShowNewBooks() => NewBooksText = _newBooks.Count == 0 ? "" : $"소스 폴더에 새 책 {_newBooks.Count:N0}개가 들어왔습니다. 아직 옮기지 않았습니다.";

    private bool CanOpenNewBooks => !IsBusy && _newBooks.Count > 0;

    /// <summary>새 책만 담은 확인 목록을 책 분류 탭에 만든다. 옮기지는 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenNewBooks))]
    private async Task OpenNewBooksAsync()
    {
        SelectedTab = 0;
        if (Work.HasUnfinishedList && !await Confirm("새 책 목록을 열까요?", $"지금 책 분류 탭에 있는 목록을 닫고, 새 책 {_newBooks.Count:N0}개만 담은 목록을 만듭니다. 책 파일과 직접 고친 장르는 그대로 남습니다.", "새 책 보기", "취소")) return;
        if (!CanOpenNewBooks) return;
        var files = _newBooks.Order(StringComparer.CurrentCulture).ToList();
        Execution.CloseRecord();
        await Work.RunCommand.ExecuteAsync(new NewBooks(files));
        if (Work.Plan is null) return; // 취소했으면 안내를 남겨 다시 열 수 있게 한다.
        _newBooks.ExceptWith(files);
        ShowNewBooks();
    }

    [RelayCommand]
    private void ForgetNewBooks()
    {
        _newBooks.Clear();
        ShowNewBooks();
    }

    public void RememberShelf(string folder) => SaveSettings(Settings with { ShelfFolder = folder });

    /// <summary>창을 숨기기 전에 폴더 위치를 저장한다.</summary>
    public void SaveFolders() => SaveSettings(Settings);

    public void OnClosing()
    {
        Desk.OnClosing();
        _closing.Cancel();
        _sourceChanged.Stop();
        StopWatcher();
        Work.RunCancelCommand.Execute(null);
        Simulation.RunCancelCommand.Execute(null);
        SaveSettings(Settings);
    }
}
