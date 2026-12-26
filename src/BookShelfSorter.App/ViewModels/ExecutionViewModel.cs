using System.Data.Common;
using System.IO;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

/// <summary>실제 작업의 순서 표시(R27).</summary>
public sealed record StepItem(string Number, string Name, bool IsCurrent, bool IsFirst);

/// <summary>실제 작업 탭의 실행, 이어서 하기, 되돌리기. 파일을 옮기는 기능은 책장의 분류 이동(R83)까지 모두 여기서 시작한다(R56).</summary>
public sealed partial class ExecutionViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly WorkRunner _runner;
    private RunControl? _control;
    private readonly RemainingStore _remaining;
    private WorkJob? _undoable;

    public ExecutionViewModel(MainViewModel main, string dataDirectory)
    {
        _main = main;
        RemoveEmptyFolders = main.Settings.RemoveEmptyFolders;
        _runner = new WorkRunner(dataDirectory);
        _remaining = new RemainingStore(dataDirectory);
        Work.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(BookListViewModel.Plan) or nameof(BookListViewModel.IsUpdating) or nameof(BookListViewModel.IsStale) or nameof(BookListViewModel.IsRemaining)) OnStateChanged();
        };
        UpdateSteps();
    }

    private BookListViewModel Work => _main.Work;
    public WorkJournal Journal => _runner.Journal;
    /// <summary>제목, 내용, 실행 단추의 이름을 받아 사용자에게 확인한다.</summary>
    public Func<string, string, string, Task<bool>> Confirm { get; set; } = (_, _, _) => Task.FromResult(false);
    /// <summary>실행 중인 작업. 창을 닫을 때 끝나기를 기다린다.</summary>
    public Task Running { get; private set; } = Task.CompletedTask;

    [ObservableProperty] public partial bool RemoveEmptyFolders { get; set; }

    partial void OnRemoveEmptyFoldersChanged(bool value)
    {
        if (value != _main.Settings.RemoveEmptyFolders) _main.SaveSettings(_main.Settings with { RemoveEmptyFolders = value });
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowList))] public partial bool IsExecuting { get; set; }
    /// <summary>실행 화면에 책 목록을 함께 보여준다.</summary>
    [ObservableProperty] public partial bool ShowRunList { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty] public partial bool IsStopping { get; set; }
    [ObservableProperty] public partial string RunTitle { get; set; } = "";
    /// <summary>방금 끝난 작업의 결과. 목록 대신 보여준다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowList))] public partial WorkRecordViewModel? Record { get; set; }
    [ObservableProperty] public partial WorkJob? Unfinished { get; set; }
    [ObservableProperty] public partial string UnfinishedText { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<StepItem> Steps { get; set; } = [];
    /// <summary>나눠서 실행하고 남은 책(R31).</summary>
    [ObservableProperty] public partial RemainingWork? Remaining { get; set; }
    [ObservableProperty] public partial string RemainingText { get; set; } = "";
    public bool ShowRemaining => Remaining is not null && Unfinished is null && !IsExecuting && !Work.IsRemaining;
    public bool ShowList => !IsExecuting && Record is null;

    public void OnStateChanged()
    {
        ExecuteCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
        GiveUpCommand.NotifyCanExecuteChanged();
        ExecuteReadyCommand.NotifyCanExecuteChanged();
        ContinueRemainingCommand.NotifyCanExecuteChanged();
        ForgetRemainingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowRemaining));
        OnPropertyChanged(nameof(CanRemoveDuplicates));
        Work.RemoveBooksCommand.NotifyCanExecuteChanged();
        _main.Bookshelf?.OnExecutionChanged();
        UpdateSteps();
    }

    partial void OnRecordChanged(WorkRecordViewModel? value) => OnStateChanged();
    partial void OnIsExecutingChanged(bool value) => OnStateChanged();

    private void UpdateSteps()
    {
        var current = IsExecuting ? 3 : Record is not null ? 4 : Work.Plan is not null && !Work.Job.IsRunning ? 2 : 1;
        string[] names = ["분류", "확인·수정", "실행", "결과"];
        Steps = [.. names.Select((x, i) => new StepItem($"{i + 1}", x, i + 1 == current, i == 0))];
    }

    /// <summary>끝나지 않은 작업과 되돌릴 작업이 있는지 기록에서 확인한다.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            (Unfinished, _undoable, Remaining) = await Task.Run(() => (Journal.FindUnfinished(), Journal.FindUndoable(), _remaining.Find()));
            RemainingText = Remaining is { } left ? $"나눠서 실행하고 남은 파일이 {left.Count:N0}개 있습니다.  {left.Books.Source}" : "";
            UnfinishedText = Unfinished is not { } job ? ""
                : job.State == JobState.Running ? $"끝나지 않은 작업이 있습니다. {job.StartedAt:M월 d일 HH:mm}에 시작해 {job.Total:N0}개 중 {job.Done:N0}개를 {(job.IsCopy ? "복사했습니다" : "옮겼습니다")}."
                : $"되돌리기가 끝나지 않았습니다. {job.Done:N0}개 중 {job.Undone:N0}개를 되돌렸습니다.";
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Work.Message = $"작업 기록을 읽지 못했습니다. {e.Message}";
        }
        OnStateChanged();
    }

    // ── 실행 ──

    private bool CanExecute => !_main.IsBusy && ShowList && Unfinished is null && !Work.IsUpdating && !Work.IsStale && Work.Plan?.Movable.Any() == true;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private Task ExecuteAsync() => ExecuteAsync(readyOnly: false);

    private bool CanExecuteReady => CanExecute && Work.Split is { Ready: > 0, Waiting: > 0 };

    /// <summary>분류가 끝난 책부터 옮기고, 나머지는 저장해 두었다가 이어서 한다(R31).</summary>
    [RelayCommand(CanExecute = nameof(CanExecuteReady))]
    private Task ExecuteReadyAsync() => ExecuteAsync(readyOnly: true);

    private async Task ExecuteAsync(bool readyOnly)
    {
        if (await Work.RecheckAsync() is not { } check || Work.Plan is not { } plan) return;
        if (check.IsDifferent)
        {
            Work.Message = "그사이 대상 폴더가 바뀌어 이동할 위치를 다시 계산했습니다. 목록을 확인한 뒤 [정리 실행]을 다시 눌러 주세요.";
            return;
        }
        SimulationResult? rest = null;
        if (readyOnly)
        {
            if (await Work.SplitAsync() is not { } split) return;
            (plan, rest) = split;
            var paths = plan.Movable.Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            check = check with { Changed = [.. check.Changed.Where(x => paths.Contains(x.FullPath))] };
        }
        if (!plan.Space.IsEnough)
        {
            Work.Message = "대상 드라이브의 공간이 부족해 실행하지 않았습니다. 공간을 비우거나 정리할 책을 줄여 주세요.";
            return;
        }
        var isCopy = Work.IsCopy;
        var moves = plan.Movable.Where(x => !isCopy || x.Kind != MoveKind.Duplicate).ToList();
        if (moves.Count == check.Changed.Count || moves.Count == 0)
        {
            Work.Message = "옮길 수 있는 책이 없습니다. 다시 분류해 주세요.";
            return;
        }
        var removeEmpty = RemoveEmptyFolders && !isCopy;
        if (!await Confirm(isCopy ? "책을 복사할까요?" : "책을 옮길까요?", Describe(plan, moves, check.Changed.Count, isCopy, removeEmpty, readyOnly ? Work.Split.Waiting : 0), isCopy ? "복사 실행" : "이동 실행")) return;
        var ran = await RunAsync("정리하는 중", (control, progress, onFile) =>
        {
            if (rest is not null) _remaining.Save(rest); // 옮기기 전에 저장해, 중간에 꺼져도 남은 책을 이어서 할 수 있게 한다.
            return _runner.Run(_runner.Create(plan, isCopy, removeEmpty), control, progress, onFile);
        }, showList: true);
        if (ran) Work.Clear();
    }

    private static string Describe(MovePlan plan, List<PlannedMove> moves, int changed, bool isCopy, bool removeEmpty, int waiting)
    {
        var lines = new List<string> { plan.IsReclassify ? $"{plan.Target} 안에서 파일 {moves.Count:N0}개를 새 위치로 옮깁니다." : $"파일 {moves.Count:N0}개를 {plan.Target}(으)로 {(isCopy ? "복사합니다. 원본은 그대로 둡니다." : "옮깁니다.")}" };
        if (waiting > 0) lines.Add($"미분류이거나 확인이 필요한 {waiting:N0}개는 저장해 두었다가 이어서 합니다.");
        Add(MoveKind.Left, "장르를 찾지 못한 책과 그 사본 {0:N0}개는 소스 폴더에 그대로 둡니다.");
        Add(MoveKind.ShelfMove, "이미 정리된 책 {0:N0}개를 새 시리즈 폴더로 옮깁니다.");
        Add(MoveKind.Duplicate, isCopy ? "중복 {0:N0}개는 복사하지 않습니다." : "중복 {0:N0}개는 '중복' 폴더로 옮깁니다.");
        if (moves.Count(x => x.IsRenamed) is var renamed and > 0) lines.Add($"이름이 겹치는 {renamed:N0}개는 [2] 같은 번호를 붙입니다.");
        if (plan.Moves.Count(x => x.To is null && x.Kind is not (MoveKind.Keep or MoveKind.Left)) is var left and > 0) lines.Add($"제외했거나 문제가 있는 {left:N0}개는 그대로 둡니다.");
        if (changed > 0) lines.Add($"분류한 뒤 바뀌었거나 사라진 {changed:N0}개는 건너뜁니다.");
        if (removeEmpty) lines.Add("책이 빠져나가 비워진 폴더는 지웁니다.");
        lines.Add("");
        lines.Add("끝난 뒤 [되돌리기]로 원래대로 돌릴 수 있습니다.");
        return string.Join(Environment.NewLine, lines);

        void Add(MoveKind kind, string text)
        {
            if (plan.Moves.Count(x => x.Kind == kind) is var count and > 0) lines.Add(string.Format(text, count));
        }
    }

    private bool CanContinueRemaining => !_main.IsBusy && Unfinished is null && Remaining is not null;

    /// <summary>끝나지 않은 작업이 있으면 이어서 하거나 되돌릴 때 필요한 파일일 수 있어 막는다.</summary>
    public bool CanRemoveDuplicates => !_main.IsBusy && Unfinished is null;

    [RelayCommand(CanExecute = nameof(CanContinueRemaining))]
    private Task ContinueRemainingAsync()
    {
        var books = Remaining!.Books;
        Record = null;
        (_main.Source, _main.Target) = (books.Source, books.Target);
        return Work.RunCommand.ExecuteAsync(books);
    }

    /// <summary>남은 책의 목록만 지운다. 파일은 소스 폴더에 그대로 있다.</summary>
    [RelayCommand(CanExecute = nameof(CanContinueRemaining))]
    private async Task ForgetRemainingAsync()
    {
        var books = Remaining!.Books;
        try { await Task.Run(() => _remaining.Delete(books.Source, books.Target)); }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { Work.Message = $"목록을 지우지 못했습니다. {e.Message}"; }
        await RefreshAsync();
    }

    private bool CanContinue => !_main.IsBusy && Unfinished is not null;

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task ContinueAsync() => FinishAsync(new RunControl());

    /// <summary>남은 파일은 그대로 두고 작업을 끝낸다. 옮긴 파일은 되돌릴 수 있다.</summary>
    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task GiveUpAsync()
    {
        var control = new RunControl();
        control.RequestStop(StopKind.Cancel);
        return FinishAsync(control);
    }

    private async Task FinishAsync(RunControl start)
    {
        var job = Unfinished!;
        var isUndo = job.State != JobState.Running;
        if (await RunAsync(isUndo ? UndoTitle : "정리하는 중", (control, progress, _) => isUndo ? _runner.Undo(job.Id, control, progress) : _runner.Run(job.Id, control, progress), start)) Work.MarkOutdated();
    }

    private bool CanUndo => !_main.IsBusy && Unfinished is null && _undoable is not null;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        var job = _undoable!;
        var count = job.Done - job.Undone;
        var text = job.IsCopy
            ? $"{job.StartedAt:M월 d일 HH:mm}에 처리한 파일 {count:N0}개를 되돌립니다. 복사본은 휴지통으로 보내고, 함께 옮긴 기존 책은 원래 위치로 돌려놓습니다."
            : $"{job.StartedAt:M월 d일 HH:mm}에 옮긴 파일 {count:N0}개를 원래 위치로 되돌립니다.";
        if (!await Confirm("마지막 작업을 되돌릴까요?", $"{text}{Environment.NewLine}그 뒤에 바뀐 파일은 건너뛰고 알려 드립니다.", "되돌리기")) return;
        if (await RunAsync(UndoTitle, (control, progress, _) => _runner.Undo(job.Id, control, progress))) Work.MarkOutdated();
    }

    // ── 책장에서 분류 이동 (R83) ──

    public bool CanMoveShelved => !_main.IsBusy && Unfinished is null;

    /// <param name="remember">옮기기 전에 고른 장르를 저장한다.</param>
    /// <returns>책장에 보여줄 결과와, 하나라도 옮겼는지 여부.</returns>
    public async Task<(string Text, bool HasMoved)> MoveShelvedAsync(MovePlan plan, Action remember)
    {
        if (!CanMoveShelved) return ("다른 작업이 끝난 뒤에 다시 시도해 주세요.", false);
        _last = null;
        var removeEmpty = RemoveEmptyFolders;
        await RunAsync("책장의 책을 옮기는 중", (control, progress, _) =>
        {
            remember();
            return _runner.Run(_runner.Create(plan, false, removeEmpty), control, progress);
        }, isShelf: true);
        if (_last is not { } result) return (Work.Message, false);
        var failed = result.Items.Where(x => x.State != ItemState.Done).ToList();
        var text = $"파일 {result.Job.Done:N0}개를 옮겼습니다.";
        if (failed.Count > 0) text += $" {failed.Count:N0}개는 옮기지 못했습니다. {string.Join(" / ", failed.Take(3).Select(x => $"{x.FileName}: {x.Note}"))}";
        return (text, result.Job.Done > 0);
    }

    private (WorkJob Job, IReadOnlyList<WorkItem> Items)? _last;

    private const string UndoTitle = "되돌리는 중";

    /// <param name="showList">목록의 책을 옮기는 중이라, 목록에서 지금 옮기는 책을 보여줄 수 있는지 여부(R73).</param>
    /// <param name="isShelf">책장에서 시작해, 결과를 실제 작업 탭 대신 책장에 보여주는지 여부.</param>
    /// <returns>파일을 하나라도 처리했을 수 있으면 true.</returns>
    private async Task<bool> RunAsync(string title, Func<RunControl, IProgress<JobProgress>, Action<string, ItemState?>?, WorkJob> work, RunControl? control = null, bool showList = false, bool isShelf = false)
    {
        var finished = new TaskCompletionSource();
        Running = finished.Task;
        _control = control ?? new RunControl();
        Work.Message = "";
        Record = null;
        RunTitle = title;
        var isUndo = title == UndoTitle;
        IsPaused = IsStopping = false;
        IsExecuting = true;
        ShowRunList = showList;
        var onFile = showList ? Work.StartRun() : null;
        Work.Job.Start();
        _main.PauseWatcher();
        IReadOnlyList<string>? files = null;
        var progress = new Progress<JobProgress>(Work.Job.Update);
        try
        {
            using var awake = _main.StayAwake();
            var (job, record, paths) = await Task.Run(() =>
            {
                var job = work(_control, progress, onFile);
                var items = Journal.Items(job.Id);
                _last = (job, items);
                return (job, new WorkRecordViewModel(job, items), items.Select(x => x.From).ToList());
            });
            files = paths;
            var isStopped = IsStopping;
            Work.Job.Finish(job.IsUnfinished ? "멈춤  다음에 이어서 할 수 있습니다" : record.Title, completed: !job.IsUnfinished);
            if (!job.IsUnfinished && !isShelf) Record = record;
            if (!isStopped && !isShelf) _main.NotifyDone(job.IsUnfinished ? "작업이 멈췄습니다" : isUndo ? "되돌리기를 마쳤습니다" : "정리를 마쳤습니다", job.IsUnfinished ? "다음에 이어서 할 수 있습니다." : record.ShortSummary, always: true);
            _main.Simulation.MarkOutdated();
            return true;
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Work.Job.Finish("멈춤", completed: false);
            Work.Message = $"작업을 멈췄습니다. {e.Message}";
            _main.NotifyDone("오류로 작업을 멈췄습니다", e.Message, always: true);
            _main.Simulation.MarkOutdated();
            Work.MarkOutdated();
            return false;
        }
        finally
        {
            if (showList) Work.EndRun();
            IsExecuting = ShowRunList = false;
            _control = null;
            await _main.ResumeWatcherAsync(files);
            await RefreshAsync();
            finished.SetResult();
        }
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (_control is null || IsStopping) return;
        IsPaused = !IsPaused;
        if (IsPaused) _control.Pause();
        else _control.Resume();
        Work.Job.SetPaused(IsPaused);
    }

    [RelayCommand]
    private void CancelRun() => Stop(StopKind.Cancel);

    /// <summary>창을 닫을 때처럼, 나중에 이어서 할 수 있게 멈춘다.</summary>
    public void Suspend() => Stop(StopKind.Suspend);

    private void Stop(StopKind kind)
    {
        if (_control is null) return;
        IsStopping = true;
        IsPaused = false;
        _control.RequestStop(kind);
    }

    /// <summary>결과의 자세한 내용을 통계 탭에서 연다(R32).</summary>
    [RelayCommand]
    private Task ShowStatisticsAsync() => Record is { } record ? _main.Statistics.ShowJobAsync(record.JobId) : Task.CompletedTask;

    [RelayCommand]
    public void CloseRecord() => Record = null;
}
