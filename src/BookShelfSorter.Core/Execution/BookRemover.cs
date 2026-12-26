using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Execution;

/// <param name="Reason">지우지 않은 이유. 지웠으면 null.</param>
public sealed record RemovedBook(ScannedBook Book, string? Reason);

/// <summary>사용자가 목록에서 골라 확인한 책만 휴지통으로 보낸다(R82).</summary>
public sealed class BookRemover(WorkOptions? options = null)
{
    private readonly WorkOptions _options = options ?? new WorkOptions();

    /// <summary>한 권씩 확인하고 지운다. 목록을 만든 뒤 바뀐 파일은 사용자가 확인한 그 책이 아닐 수 있어 지우지 않는다.</summary>
    /// <param name="ct">취소하면 지금 책까지만 처리하고 그때까지의 결과를 돌려준다.</param>
    public IReadOnlyList<RemovedBook> Remove(IReadOnlyList<ScannedBook> chosen, IProgress<JobProgress>? progress, CancellationToken ct) =>
        [.. RemoveEach(chosen, x => x.FullPath, Check, _options, "책을 휴지통으로 보내는 중", progress, ct).Select(x => new RemovedBook(x.Item, x.Reason))];

    private string? Check(ScannedBook book)
    {
        if (!_options.CanRecycle(book.FullPath)) return "휴지통이 없는 드라이브";
        var now = new FileInfo(book.FullPath);
        if (!now.Exists) return "파일을 찾을 수 없음";
        if (BookScanner.IsCloudOnly(now.Attributes)) return "클라우드에만 있는 파일";
        if (now.Length != book.Size || now.LastWriteTimeUtc != book.LastWriteTimeUtc) return "그사이 바뀐 파일";
        // 다른 프로그램에서 읽고 있으면 열리지 않는다.
        using var file = new FileStream(book.FullPath, FileMode.Open, FileAccess.Read, FileShare.None);
        return null;
    }

    /// <summary>하나씩 <paramref name="check"/>로 확인하고, 문제가 없는 파일만 휴지통으로 보낸다.</summary>
    internal static List<(T Item, string? Reason)> RemoveEach<T>(IReadOnlyList<T> chosen, Func<T, string> pathOf, Func<T, string?> check, WorkOptions options, string stage,
        IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var reporter = new ProgressReporter(progress);
        reporter.StartStage(stage, chosen.Count);
        var results = new List<(T, string?)>();
        foreach (var item in chosen)
        {
            if (ct.IsCancellationRequested) break;
            var path = pathOf(item);
            string? reason;
            try
            {
                reason = check(item);
                if (reason is null)
                {
                    options.RecycleOrAsk(path);
                    if (File.Exists(path)) reason = "휴지통으로 보낼 수 없음";
                }
            }
            catch (OperationCanceledException) { break; }
            catch (MoveRefusedException e) { reason = e.Message; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = "다른 프로그램에서 쓰고 있거나 열 수 없음"; }
            results.Add((item, reason));
            reporter.Report(results.Count, Path.GetFileName(path));
        }
        return results;
    }
}
