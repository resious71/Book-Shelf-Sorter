using System.Collections.Concurrent;
using System.Security.Cryptography;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Progress;

namespace BookShelfSorter.Core.Planning;

/// <param name="CanRead">클라우드에만 있는 파일처럼 열면 안 되면 false.</param>
public sealed record ComparedFile(string Path, long Size, DateTime LastWriteTimeUtc, bool CanRead = true);

/// <summary>
/// 내용이 완전히 같은 파일을 찾는다. 크기가 같은 파일만 앞부분을 비교하고, 앞부분도 같으면 전체를 비교한다.
/// 결과를 기억하므로 분류를 고칠 때마다 다시 읽지 않는다.
/// </summary>
public sealed class ContentComparer
{
    private const int HeadSize = 64 * 1024;
    private readonly ConcurrentDictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Export(IEnumerable<ComparedFile> files) =>
        files.SelectMany(x => new[] { Key(x, "H"), Key(x, "F") }).Distinct().Where(_hashes.ContainsKey).ToDictionary(x => x, x => _hashes[x]);

    public void Import(IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var (key, value) in hashes) _hashes.TryAdd(key, value);
    }

    /// <summary>중복인 새 파일 → 남길 파일. 기존 책이 있으면 기존 책을, 없으면 <paramref name="added"/>에서 앞에 있는 파일을 남긴다(R25).</summary>
    public IReadOnlyDictionary<string, string> FindDuplicates(
        IReadOnlyList<ComparedFile> added, IReadOnlyList<ComparedFile> existing, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var sizes = added.Select(x => x.Size).ToHashSet();
        var groups = existing.Where(x => sizes.Contains(x.Size)).Concat(added).Where(x => x.CanRead)
            .GroupBy(x => x.Size).Where(x => x.Skip(1).Any()).ToList();
        var reporter = new ProgressReporter(progress);
        reporter.StartStage("중복 확인하는 중", groups.Sum(x => x.Count()));
        var isNew = added.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 };
        foreach (var group in groups)
        {
            var heads = Hash(group, "H");
            foreach (var same in heads.GroupBy(x => x.Hash).Where(x => x.Skip(1).Any()))
            {
                var full = group.Key <= HeadSize ? same : Hash(same.Select(x => x.File), "F").GroupBy(x => x.Hash).SelectMany(x => x);
                foreach (var equal in full.GroupBy(x => x.Hash).Where(x => x.Skip(1).Any()))
                {
                    var keep = equal.First().File.Path; // 기존 책을 앞에 두었다.
                    foreach (var (file, _) in equal.Skip(1))
                        if (isNew.Contains(file.Path)) result[file.Path] = keep;
                }
            }
            done += group.Count();
            reporter.Report(done, Path.GetFileName(group.First().Path));
        }
        return result;

        List<(ComparedFile File, string Hash)> Hash(IEnumerable<ComparedFile> files, string part)
        {
            var list = files.ToList();
            var hashes = new string?[list.Count];
            Parallel.For(0, list.Count, options, i => hashes[i] = Get(list[i], part, ct));
            return [.. list.Zip(hashes).Where(x => x.Second is not null).Select(x => (x.First, x.Second!))];
        }
    }

    private static string Key(ComparedFile file, string part) => $"{part}|{file.Size}|{file.LastWriteTimeUtc.Ticks}|{file.Path}";

    private string? Get(ComparedFile file, string part, CancellationToken ct)
    {
        var key = Key(file, part);
        if (_hashes.TryGetValue(key, out var known)) return known;
        try
        {
            using var stream = MetadataService.OpenShared(file.Path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[part == "H" ? HeadSize : 1024 * 1024];
            if (part == "H") sha.AppendData(buffer, 0, stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
            else
                for (int read; (read = stream.Read(buffer)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, read);
                }
            return _hashes[key] = Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // 읽지 못한 파일은 중복으로 보지 않는다.
        }
    }
}
