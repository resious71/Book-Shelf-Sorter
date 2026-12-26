using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Library;

/// <summary>실행한 작업의 결과 통계(R51). 예상은 옮기기 전에 저장한 계획이다.</summary>
public static class WorkStats
{
    public const string Results = "예상과 실제", Causes = "실패 원인";

    public static StatReport Build(WorkJob job, IReadOnlyList<WorkItem> items)
    {
        var rows = items.AsParallel().AsOrdered().Select(x => (Item: x, Kind: WorkResults.KindOf(x, job), Expected: WorkResults.ExpectedKindOf(x, job), Book: Make(x, job))).ToList();
        var total = rows.Select(x => x.Item.Book).Distinct().Count();
        var kinds = rows.SelectMany(x => new[] { x.Kind, x.Expected }).Distinct().Order();
        var genres = rows.Where(x => x.Expected is ResultKind.Shelved or ResultKind.Unclassified).ToList();
        var problems = rows.Where(x => CauseOf(x.Item) is not null).ToList();
        var causes = problems.ToDictionary(x => (object)x.Book, x => CauseOf(x.Item)!, ReferenceEqualityComparer.Instance);
        return new StatReport("실행 결과",
        [
            new StatTable(Results, "예상은 실행하기 전에 세운 계획입니다.", [.. kinds.Select(kind =>
                new StatRow(WorkResults.Label(kind), [.. rows.Where(x => x.Kind == kind).Select(x => x.Book)], total) { Expected = Count(rows.Where(x => x.Expected == kind).Select(x => x.Item)) })]),
            new StatTable("장르별 예상과 실제", "정리하려던 책 기준입니다. 되돌린 책은 실제 권수에서 뺍니다.", [.. genres.GroupBy(x => x.Book.Genre).Select(x =>
                new StatRow(x.Key, [.. x.Where(y => y.Item.IsMoved).Select(y => y.Book)], total) { Expected = Count(x.Select(y => y.Item)) })
                .OrderBy(x => x.Name == GenreCatalog.Unclassified).ThenByDescending(x => x.Expected).ThenBy(x => x.Name, StringComparer.CurrentCulture)]),
            StatTable.GroupBy(Causes, "옮기거나 되돌리지 못한 책 기준입니다. 처음부터 제외한 책은 뺍니다.", [.. problems.Select(x => x.Book)], x => causes[x]),
        ]) { Books = [.. rows.Select(x => x.Book)] };

        static int Count(IEnumerable<WorkItem> items) => items.Select(x => x.Book).Distinct().Count();
    }

    /// <summary>계획대로 되지 않은 이유. 계획대로 되었거나 취소해서 처리하지 않았으면 null.</summary>
    public static string? CauseOf(WorkItem item)
    {
        if (item.Undo is UndoState.Failed) return First(item.UndoNote) ?? "되돌리지 못함";
        return item switch
        {
            { State: ItemState.Failed or ItemState.NeedsCheck } or { State: ItemState.Skipped, To: not null } => First(item.Note) ?? "알 수 없음",
            { State: ItemState.Started } or { Undo: UndoState.Started } => "중단되어 확인하지 못함",
            _ => null,
        };
        static string? First(string? note) => string.IsNullOrEmpty(note) ? null : note.Split(" / ")[0]; // 뒤쪽은 계획할 때 적은 설명이다.
    }

    /// <summary>작업에 걸린 시간. 일시정지하거나 껐다가 이어서 한 시간도 포함한다. 되돌리기는 넣지 않는다.</summary>
    public static TimeSpan? Duration(WorkJob job) => job.State == JobState.Running ? null : job.FinishedAt - job.StartedAt;

    private static StatBook Make(WorkItem item, WorkJob job)
    {
        var path = item.CurrentPath;
        var file = new ScannedBook { FullPath = path, Extension = Path.GetExtension(path).ToLowerInvariant(), Size = item.Size, LastWriteTimeUtc = item.Modified, Status = BookStatus.Ready };
        var folder = item.To is null ? [] : (Path.GetDirectoryName(Path.GetRelativePath(job.Target, item.To)) ?? "").Split(Path.DirectorySeparatorChar);
        var book = new BookItem(file);
        return new StatBook(file, item.Book, book.Title, string.Join(", ", book.DisplayAuthors), folder.ElementAtOrDefault(0) ?? "", folder.ElementAtOrDefault(1) ?? "",
            folder.ElementAtOrDefault(2) ?? "", book.Volume?.Text ?? "", WorkResults.Label(WorkResults.KindOf(item, job)), Place(path, job), WorkResults.NoteOf(item)) { VolumeOrder = book.Volume?.Order ?? -1 };
    }

    private static string Place(string path, WorkJob job)
    {
        var folder = Path.GetDirectoryName(path)!;
        var (name, root) = PathRules.IsSameOrInside(folder, job.Target) ? ("[대상]", job.Target) : ("[소스]", job.Source);
        return Path.GetRelativePath(root, folder) is var relative && relative == "." ? name : $"{name} {relative}";
    }
}
