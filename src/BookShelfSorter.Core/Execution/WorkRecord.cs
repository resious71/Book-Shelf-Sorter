using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;

namespace BookShelfSorter.Core.Execution;

// 숫자로 저장하므로 순서를 바꾸지 않는다.
public enum ItemState
{
    Pending = 0,
    /// <summary>옮기기 시작했지만 끝났는지 아직 기록하지 않았다. 비정상 종료 뒤에 남는다.</summary>
    Started = 1,
    Done = 2,
    /// <summary>오류가 나서 원래 위치에 두었다.</summary>
    Failed = 3,
    /// <summary>계획에 따라, 또는 그사이 바뀌어서 옮기지 않았다.</summary>
    Skipped = 4,
    /// <summary>취소해서 처리하지 않았다.</summary>
    NotRun = 5,
    /// <summary>원본과 대상이 기대와 달라 사용자가 확인해야 한다. 파일은 그대로 두었다.</summary>
    NeedsCheck = 6,
}

public enum UndoState { None = 0, Started = 1, Done = 2, Failed = 3 }

public enum JobState { Running = 0, Finished = 1, Cancelled = 2 }

/// <summary>작업 하나의 기록.</summary>
/// <param name="Total">옮기려던 파일 수. 처음부터 그대로 두기로 한 파일은 뺀다.</param>
public sealed record WorkJob(long Id, string Token, string Source, string Target, bool IsCopy, bool RemoveEmptyFolders,
    DateTime StartedAt, DateTime? FinishedAt, JobState State, JobState? Undo, int Total, int Done, int Undone)
{
    public bool IsUnfinished => State == JobState.Running || Undo == JobState.Running;
    public bool CanUndo => !IsUnfinished && Done > Undone;
}

/// <summary>파일 하나의 기록.</summary>
/// <param name="To">옮기지 않는 파일이면 null.</param>
/// <param name="Book">같은 책의 여러 형식은 같은 번호다.</param>
/// <param name="Hash">복사했을 때만 안다.</param>
/// <param name="ModifiedAfter">옮긴 뒤의 수정 시각.</param>
public sealed record WorkItem(long Id, int Seq, MoveKind Kind, string From, string? To, long Size, DateTime Modified, int Book, bool IsCopy,
    ItemState State, string? Note, string? Hash, DateTime? ModifiedAfter, UndoState Undo, string? UndoNote)
{
    public string FileName => Path.GetFileName(From);
    public bool IsMoved => State == ItemState.Done && Undo != UndoState.Done;
    /// <summary>파일이 지금 있는 곳. 복사했으면 원본도 그대로 있다.</summary>
    public string CurrentPath => IsMoved ? To! : From;
}

public enum ResultKind { Shelved, Unclassified, Duplicate, ShelfMove, Failed, Skipped, NeedsCheck, NotRun, Undone }

/// <summary>결과의 분류. 화면과 CSV, 통계가 함께 쓴다(R32).</summary>
public static class WorkResults
{
    public static ResultKind KindOf(WorkItem item, WorkJob job) => item switch
    {
        { Undo: UndoState.Done } => ResultKind.Undone,
        { State: ItemState.Failed } => ResultKind.Failed,
        { State: ItemState.NeedsCheck or ItemState.Started } or { Undo: UndoState.Started } => ResultKind.NeedsCheck,
        { State: ItemState.Pending or ItemState.NotRun } => ResultKind.NotRun,
        { Kind: MoveKind.Duplicate } when item.State == ItemState.Done || job.IsCopy => ResultKind.Duplicate,
        { State: ItemState.Skipped } => ResultKind.Skipped,
        { Kind: MoveKind.ShelfMove } => ResultKind.ShelfMove,
        _ when IsUnclassified(item, job) => ResultKind.Unclassified,
        _ => ResultKind.Shelved,
    };

    /// <summary>계획대로 모두 옮겼을 때의 결과(R51).</summary>
    public static ResultKind ExpectedKindOf(WorkItem item, WorkJob job) =>
        KindOf(item with { State = item.To is null ? ItemState.Skipped : ItemState.Done, Undo = UndoState.None }, job);

    private static bool IsUnclassified(WorkItem item, WorkJob job) =>
        item.To is not null && Path.GetRelativePath(job.Target, Path.GetDirectoryName(item.To)!).Equals(GenreCatalog.Unclassified, StringComparison.OrdinalIgnoreCase);

    public static string Label(ResultKind kind) => kind switch
    {
        ResultKind.Shelved => "성공",
        ResultKind.Unclassified => "미분류",
        ResultKind.Duplicate => "중복",
        ResultKind.ShelfMove => "기존 책 이동",
        ResultKind.Failed => "실패",
        ResultKind.Skipped => "건너뜀",
        ResultKind.NeedsCheck => "확인 필요",
        ResultKind.NotRun => "처리 안 함",
        _ => "되돌림",
    };

    /// <summary>사용자에게 보여줄 설명. 되돌리기에서 생긴 문제를 함께 적는다.</summary>
    public static string NoteOf(WorkItem item) => string.Join(" / ", new[] { item.Note, item.UndoNote }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>결과별 권수. 같은 책의 여러 형식은 한 권으로 센다(R19).</summary>
    public static IReadOnlyList<(ResultKind Kind, int Books, int Files)> Count(WorkJob job, IEnumerable<WorkItem> items) =>
        [.. items.GroupBy(x => KindOf(x, job)).OrderBy(x => x.Key).Select(x => (x.Key, x.Select(y => y.Book).Distinct().Count(), x.Count()))];
}
