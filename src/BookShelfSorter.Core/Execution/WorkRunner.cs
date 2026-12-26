using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Execution;

/// <summary>
/// 이동 계획을 실제로 실행하고 되돌린다. 앱에서 사용자의 파일을 바꾸는 곳은 여기뿐이다.
/// 파일마다 "시작"을 저장한 뒤 옮기므로, 어디서 끊겨도 이어서 하거나 되돌릴 수 있다.
/// </summary>
public sealed class WorkRunner(string dataDirectory, WorkOptions? options = null)
{
    /// <summary>복사할 때 파일마다 드는 시간을 크기로 어림한 값. 남은 시간 계산에만 쓴다.</summary>
    private const long CostPerFile = 256 * 1024;
    private readonly FileMover _mover = new(options ?? new WorkOptions());
    private readonly WorkOptions _options = options ?? new WorkOptions();
    private readonly string _lockFile = Path.Combine(Path.GetFullPath(dataDirectory), "work.lock");

    public WorkJournal Journal { get; } = new(dataDirectory);

    /// <summary>기록만 만든다. 파일은 <see cref="Run"/>에서 옮긴다.</summary>
    public long Create(MovePlan plan, bool isCopy, bool removeEmptyFolders)
    {
        if (CheckFolders(plan.Source, plan.Target) is { } problem) throw new IOException(problem);
        if (plan.IsReclassify && isCopy) throw new InvalidOperationException("재분류는 복사로 실행할 수 없습니다.");
        foreach (var move in plan.Moves.Where(x => x.To is not null))
        {
            // 계획이 잘못되어도 정해진 폴더 밖의 파일은 건드리지 않는다.
            var root = move.Kind == MoveKind.ShelfMove ? plan.Target : plan.Source;
            if (!PathRules.IsSameOrInside(move.File.FullPath, root) || !PathRules.IsSameOrInside(Path.Combine(plan.Target, move.To!), plan.Target))
                throw new InvalidOperationException($"계획에 폴더 밖의 파일이 있습니다: {move.File.FullPath}");
        }
        using var gate = Lock();
        if (Journal.FindUnfinished() is not null) throw new IOException("끝나지 않은 작업이 있습니다. 이어서 하거나 그만둔 뒤 다시 시도해 주세요.");
        return Journal.Create(plan, isCopy, removeEmptyFolders);
    }

    /// <summary>소스와 대상이 같은 작업은 재분류뿐이다. 이때는 모든 파일이 대상 폴더 안에서만 움직인다(R4).</summary>
    private static string? CheckFolders(string source, string target) => MovePlan.IsSameFolder(source, target)
        ? Directory.Exists(target) ? null : "대상 폴더를 찾을 수 없습니다."
        : PathRules.CheckPair(source, target);

    /// <summary>다른 창에서 작업하는 중인지 확인한다. 강제로 종료되면 저절로 풀린다.</summary>
    public bool IsLocked()
    {
        try
        {
            using var gate = Lock();
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_lockFile)!);
        try
        {
            return new FileStream(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException("다른 Book Shelf Sorter 창에서 작업 중입니다.", e);
        }
    }

    /// <summary>새 작업을 실행하거나, 중단된 작업을 이어서 한다.</summary>
    /// <param name="onFile">파일을 시작할 때(null)와 끝냈을 때(결과) 원래 위치와 함께 알린다(R73).</param>
    public WorkJob Run(long id, RunControl control, IProgress<JobProgress>? progress, Action<string, ItemState?>? onFile = null)
    {
        using var gate = Lock();
        var job = Journal.Find(id) is { State: JobState.Running } found ? found : throw new InvalidOperationException("이미 끝난 작업입니다.");
        if (CheckFolders(job.Source, job.Target) is { } problem) throw new IOException(problem);
        var items = Journal.Items(id).Where(x => x.State is ItemState.Pending or ItemState.Started).ToList();
        using var session = Journal.Open(id);
        var completed = Process(job, items, isUndo: false, "정리하는 중", control, session, progress, onFile);
        if (!completed && control.Stop == StopKind.Suspend) return Journal.Find(id)!;
        if (!completed) session.SkipRest();
        session.Flush();
        if (job.RemoveEmptyFolders) RemoveSourceFolders(job, session);
        RemoveCreatedFolders(session);
        session.SetState(completed ? JobState.Finished : JobState.Cancelled);
        return Journal.Find(id)!;
    }

    /// <summary>기록을 거꾸로 실행한다. 바뀐 파일과 자리가 없는 파일은 건너뛴다(R33).</summary>
    public WorkJob Undo(long id, RunControl control, IProgress<JobProgress>? progress)
    {
        using var gate = Lock();
        var job = Journal.Find(id) is { } found && (found.CanUndo || found.Undo == JobState.Running) ? found : throw new InvalidOperationException("되돌릴 파일이 없습니다.");
        var items = Journal.Items(id).Where(x => x.State == ItemState.Done && x.Undo != UndoState.Done).Reverse().ToList();
        using var session = Journal.Open(id);
        session.SetUndo(JobState.Running);
        var completed = Process(job, items, isUndo: true, "되돌리는 중", control, session, progress);
        if (!completed && control.Stop == StopKind.Suspend) return Journal.Find(id)!;
        foreach (var folder in session.Folders(removed: true))
        {
            try { Directory.CreateDirectory(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 비어 있던 폴더라 잃는 파일은 없다.
        }
        RemoveCreatedFolders(session);
        session.SetUndo(completed ? JobState.Finished : JobState.Cancelled);
        return Journal.Find(id)!;
    }

    /// <returns>끝까지 했으면 true, 중단했으면 false.</returns>
    private bool Process(WorkJob job, List<WorkItem> items, bool isUndo, string stage, RunControl control, WorkJournal.Session session, IProgress<JobProgress>? progress, Action<string, ItemState?>? onFile = null)
    {
        if (control.Stop == StopKind.None) EnsureDrives(job); // 드라이브가 없어도 그만둘 수는 있게 한다.
        var reporter = new ProgressReporter(progress);
        var mayCopy = _options.AlwaysCopy || !DiskSpace.IsSameVolume(job.Source, job.Target);
        long Cost(WorkItem x) => CostPerFile + (x.IsCopy || mayCopy && x.Kind != MoveKind.ShelfMove ? x.Size : 0);
        double total = Math.Max(1, items.Sum(Cost)), before = 0;
        var done = 0;
        reporter.StartStage(stage, items.Count);
        void Check() => control.Check(session.Flush, reporter.Exclude);

        // 끊긴 파일을 먼저 확인한다. 중단을 요청했어도 기록과 실제 위치는 맞춰 둔다.
        foreach (var item in items.Where(x => isUndo ? x.Undo == UndoState.Started : x.State == ItemState.Started).ToList())
        {
            if (!Recover(job, item, isUndo, session)) continue;
            items.Remove(item);
            before += Cost(item);
            reporter.StartStage(stage, items.Count);
        }
        session.Flush();
        try
        {
            foreach (var item in items)
            {
                Check();
                reporter.Report(done, item.FileName, before / total);
                onFile?.Invoke(item.From, null);
                var result = ProcessOne(job, item, isUndo, session, bytes => reporter.Report(done, item.FileName, (before + Math.Min(bytes, Cost(item))) / total), Check);
                if (result is ItemState state) onFile?.Invoke(item.From, state);
                before += Cost(item);
                reporter.Report(++done, item.FileName, before / total);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            session.Flush();
        }
    }

    /// <returns>기록한 결과.</returns>
    private Enum ProcessOne(WorkJob job, WorkItem item, bool isUndo, WorkJournal.Session session, Action<long> onBytes, Action check)
    {
        var (from, to) = isUndo ? (item.To!, item.From) : (item.From, item.To!);
        var folder = Path.GetDirectoryName(to)!;
        var isRecycle = isUndo && item.IsCopy;
        session.Start(item, isUndo, isUndo ? [] : MissingFolders(folder));
        _options.Checkpoint?.Invoke("started", from);
        try
        {
            MovedFile? moved = null;
            if (isRecycle) _mover.RecycleCopy(from, item.From, item.Size, item.ModifiedAfter ?? item.Modified, item.Hash, check);
            else
            {
                if (File.Exists(from)) Directory.CreateDirectory(folder);
                moved = _mover.Transfer(from, to, PartialPath(job, item, isUndo), item.Size, isUndo ? item.ModifiedAfter ?? item.Modified : item.Modified, !isUndo && item.IsCopy, onBytes, check);
            }
            return Record(isUndo ? UndoState.Done : ItemState.Done, null, moved);
        }
        catch (OperationCanceledException)
        {
            // 복사하던 파일은 원본이 그대로다. 다음에 처음부터 다시 한다.
            if (isUndo) session.FinishUndo(item, UndoState.None, null, null);
            else session.Finish(item, ItemState.Pending, item.Note, null);
            throw;
        }
        catch (NeedsCheckException e)
        {
            return Record(isUndo ? UndoState.Failed : ItemState.NeedsCheck, e.Message, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            EnsureDrives(job); // 드라이브가 빠졌으면 나머지를 모두 실패로 만들지 않고 멈춘다.
            return Record(isUndo ? UndoState.Failed : e is MoveRefusedException { IsChanged: true } ? ItemState.Skipped : ItemState.Failed, FileMover.Describe(e), null);
        }

        Enum Record(Enum state, string? problem, MovedFile? moved)
        {
            this.Record(session, item, state, problem, moved);
            return state;
        }
    }

    private void Record(WorkJournal.Session session, WorkItem item, Enum state, string? problem, MovedFile? moved)
    {
        if (state is UndoState undo) session.FinishUndo(item, undo, problem is null ? null : $"되돌리지 못함: {problem}", moved);
        else session.Finish(item, (ItemState)state, problem is null ? item.Note : item.Note is null ? problem : $"{problem} / {item.Note}", moved);
    }

    /// <summary>"시작"만 기록된 파일의 실제 위치를 보고 완료, 다시 시도, 확인 필요 중 하나로 정한다.</summary>
    /// <returns>처리가 끝났으면 true, 다시 시도하면 false.</returns>
    private bool Recover(WorkJob job, WorkItem item, bool isUndo, WorkJournal.Session session)
    {
        var (from, to) = isUndo ? (item.To!, item.From) : (item.From, item.To!);
        var partial = PartialPath(job, item, isUndo);
        var (hasSource, hasTarget) = (File.Exists(from), File.Exists(to));
        if (hasSource) FileMover.TryDelete(partial); // 원본이 있으므로 복사하다 만 파일은 필요 없다.
        if (isUndo && item.IsCopy)
        {
            if (hasSource) return false;
            Record(session, item, UndoState.Done, null, null);
            return true;
        }
        if (hasSource && !hasTarget) return false;
        try
        {
            if (hasSource)
            {
                var hash = _mover.FinishPair(from, to, !isUndo && item.IsCopy, () => { });
                if (hash is null) return Unclear("원본과 다른 파일이 대상에 있음. 둘 다 그대로 둠");
                return Finished(new MovedFile(hash, File.GetLastWriteTimeUtc(to)));
            }
            if (!hasTarget) return Unclear("원본과 대상에서 모두 찾을 수 없음");
            var file = new FileInfo(to);
            var expected = isUndo ? item.ModifiedAfter ?? item.Modified : item.Modified;
            // 파일 시스템마다 시각의 정밀도가 달라 2초까지는 같은 것으로 본다.
            if (file.Length != item.Size || (file.LastWriteTimeUtc - expected).Duration() > TimeSpan.FromSeconds(2)) return Unclear("대상에 있는 파일이 원본과 다름");
            return Finished(new MovedFile(null, file.LastWriteTimeUtc));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Unclear($"원본과 대상을 비교할 수 없음: {FileMover.Describe(e)}");
        }

        bool Finished(MovedFile moved)
        {
            Record(session, item, isUndo ? UndoState.Done : ItemState.Done, null, moved);
            return true;
        }

        bool Unclear(string reason)
        {
            Record(session, item, isUndo ? UndoState.Failed : ItemState.NeedsCheck, reason, null);
            return true;
        }
    }

    /// <summary>작업과 파일마다 다른 이름이라 다른 파일과 겹치지 않는다.</summary>
    private static string PartialPath(WorkJob job, WorkItem item, bool isUndo) =>
        Path.Combine(Path.GetDirectoryName(isUndo ? item.From : item.To!)!, $"{job.Token}-{item.Seq}{(isUndo ? "u" : "")}.bss-partial");

    private static void EnsureDrives(WorkJob job)
    {
        foreach (var folder in new[] { job.Source, job.Target })
            if (!Directory.Exists(Path.GetPathRoot(folder))) throw new IOException($"드라이브를 찾을 수 없어 멈췄습니다. 연결한 뒤 이어서 해 주세요. {folder}");
    }

    private static List<string> MissingFolders(string folder)
    {
        var missing = new List<string>();
        for (var current = folder; current is not null && !Directory.Exists(current); current = Path.GetDirectoryName(current)) missing.Add(current);
        return missing;
    }

    /// <summary>이 작업이 만든 폴더 중 비어 있는 것만 지운다.</summary>
    private static void RemoveCreatedFolders(WorkJournal.Session session)
    {
        foreach (var folder in session.Folders(removed: false).OrderByDescending(x => x.Length)) TryRemoveEmpty(folder, null);
    }

    /// <summary>책을 옮겨서 비워진 소스 폴더만 지운다(R26). 소스 폴더 자체와 원래 비어 있던 폴더는 남긴다.</summary>
    private void RemoveSourceFolders(WorkJob job, WorkJournal.Session session)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Journal.Items(job.Id).Where(x => x is { State: ItemState.Done, IsCopy: false } && (x.Kind != MoveKind.ShelfMove || MovePlan.IsSameFolder(job.Source, job.Target))))
            for (var folder = Path.GetDirectoryName(item.From); folder is not null && IsBelow(folder, job.Source); folder = Path.GetDirectoryName(folder))
                if (!folders.Add(folder)) break;
        foreach (var folder in folders.OrderByDescending(x => x.Length)) TryRemoveEmpty(folder, () => session.AddRemovedFolder(folder));

        static bool IsBelow(string folder, string root) =>
            PathRules.IsSameOrInside(folder, root) && !PathRules.Normalize(folder).Equals(PathRules.Normalize(root), StringComparison.OrdinalIgnoreCase);
    }

    private static void TryRemoveEmpty(string folder, Action? record)
    {
        try
        {
            if (!Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).Any()) return;
            record?.Invoke();
            Directory.Delete(folder, recursive: false); // 그사이 파일이 생겼으면 지워지지 않는다.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 빈 폴더가 남아도 책에는 영향이 없다.
    }
}
