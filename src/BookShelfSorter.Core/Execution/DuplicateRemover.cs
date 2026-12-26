using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;

namespace BookShelfSorter.Core.Execution;

/// <summary>내용이 완전히 같은 책이 따로 있어 지워도 되는 파일(R78).</summary>
/// <param name="Keep">남길 파일.</param>
public sealed record DuplicateFile(string Path, long Size, DateTime LastWriteTimeUtc, string Keep);

/// <param name="Reason">지우지 않은 이유. 지웠으면 null.</param>
public sealed record RemovedDuplicate(DuplicateFile File, string? Reason);

/// <summary>사용자가 고른 중복만 휴지통으로 보낸다(R78). 스스로 고르지 않는다.</summary>
public sealed class DuplicateRemover(ContentComparer comparer, WorkOptions? options = null)
{
    private readonly WorkOptions _options = options ?? new WorkOptions();

    /// <param name="plan">지금 확인 목록의 계획. 없으면 대상 폴더의 '중복' 폴더만 찾는다.</param>
    /// <param name="library">대상 폴더. 지정하지 않았으면 null.</param>
    public IReadOnlyList<DuplicateFile> Find(MovePlan? plan, TargetLibrary? library, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        // 유사 중복은 내용이 다르므로 Original이 없고, 여기에 넣지 않는다.
        var listed = plan?.Moves.Where(x => x is { Kind: MoveKind.Duplicate or MoveKind.Left, Original: not null })
            .Select(x => new DuplicateFile(x.File.FullPath, x.File.Size, x.File.LastWriteTimeUtc, x.Original!)).ToList() ?? [];
        if (library is null) return listed;
        var folder = GenreCatalog.Duplicates + Path.DirectorySeparatorChar;
        var files = library.Files.ToLookup(x => x.RelativePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        static ComparedFile Compared(ShelfFile x) => new(x.FullPath, x.Size, x.LastWriteTimeUtc, !x.IsCloudOnly);
        var found = comparer.FindDuplicates([.. files[true].Select(Compared)], [.. files[false].Select(Compared)], progress, ct);
        return [.. listed, .. files[true].Where(x => found.ContainsKey(x.FullPath)).Select(x => new DuplicateFile(x.FullPath, x.Size, x.LastWriteTimeUtc, found[x.FullPath]))];
    }

    /// <summary>한 권씩 확인하고 지운다. 남길 책이 없거나 내용이 달라졌으면 지우지 않으므로, 같은 내용이 적어도 하나는 남는다.</summary>
    /// <param name="ct">취소하면 지금 책까지만 처리하고 그때까지의 결과를 돌려준다.</param>
    public IReadOnlyList<RemovedDuplicate> Remove(IReadOnlyList<DuplicateFile> chosen, IProgress<JobProgress>? progress, CancellationToken ct) =>
        [.. BookRemover.RemoveEach(chosen, x => x.Path, x => Check(x, ct), _options, "중복을 휴지통으로 보내는 중", progress, ct).Select(x => new RemovedDuplicate(x.Item, x.Reason))];

    private string? Check(DuplicateFile file, CancellationToken ct)
    {
        if (!_options.CanRecycle(file.Path)) return "휴지통이 없는 드라이브";
        var now = new FileInfo(file.Path);
        if (!now.Exists) return "파일을 찾을 수 없음";
        if (now.Length != file.Size || now.LastWriteTimeUtc != file.LastWriteTimeUtc) return "그사이 바뀐 파일";
        if (!File.Exists(file.Keep)) return "남길 책을 찾을 수 없음";
        // 혼자 열어 두면, 남길 책이 다른 이름의 같은 파일일 때 열리지 않는다.
        using var copy = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var keep = MetadataService.OpenShared(file.Keep);
        return HasSameContent(copy, keep, ct) ? null : "남길 책과 내용이 다름";
    }

    private static bool HasSameContent(Stream a, Stream b, CancellationToken ct)
    {
        if (a.Length != b.Length) return false;
        byte[] left = new byte[1024 * 1024], right = new byte[left.Length];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var count = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (b.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != count || !left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            if (count < left.Length) return true;
        }
    }
}
