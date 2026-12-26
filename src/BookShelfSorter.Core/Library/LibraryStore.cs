using System.Text.Json;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Library;

/// <param name="CheckedAt">대상 폴더와 마지막으로 비교를 끝낸 때. 한 번도 끝내지 못했으면 null.</param>
public sealed record LibrarySnapshot(string Root, DateTime? CheckedAt, IReadOnlyList<ScannedBook> Books);

/// <param name="Read">새로 생겼거나 바뀌어 정보를 읽은 파일 수.</param>
/// <param name="SkippedFolders">열지 못한 폴더. 그 안의 책은 저장된 정보를 그대로 둔다.</param>
public sealed record LibraryChange(int Read, int Removed, IReadOnlyList<string> SkippedFolders);

/// <summary>대상 폴더의 책 현황을 저장해 두고 바뀐 파일만 다시 읽는다(R52). 대상 폴더에는 아무것도 쓰지 않는다.</summary>
public sealed class LibraryStore(string dataDirectory)
{
    private const int BatchSize = 200;
    private readonly DataFile _data = new(dataDirectory);
    private readonly BookScanner _scanner = new(new MetadataService());

    private sealed record Saved(long Size, long Modified, BookStatus Status);

    private static string Key(string root) => root.ToUpperInvariant();

    public LibrarySnapshot Load(string target)
    {
        var root = PathRules.Normalize(target);
        if (!_data.Exists) return new LibrarySnapshot(root, null, []);
        using var db = _data.Open();
        DateTime? saved = null;
        using (var check = Query(db, "SELECT saved FROM library_checks WHERE root=$a", root))
        using (var reader = check.ExecuteReader())
            if (reader.Read()) saved = new DateTime(reader.GetInt64(0), DateTimeKind.Utc).ToLocalTime();
        var rows = new List<(string Path, long Size, long Modified, BookStatus Status, string? Reason, string Metadata)>();
        using (var command = Query(db, "SELECT path,size,modified,status,reason,metadata FROM library_books WHERE root=$a ORDER BY path", root))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                rows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), (BookStatus)reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
        return new LibrarySnapshot(root, saved, [.. rows.AsParallel().AsOrdered().Select(x => new ScannedBook
        {
            FullPath = Path.Combine(root, x.Path), Extension = Path.GetExtension(x.Path).ToLowerInvariant(), Size = x.Size, LastWriteTimeUtc = new DateTime(x.Modified, DateTimeKind.Utc),
            Status = x.Status, Reason = x.Reason, Metadata = JsonSerializer.Deserialize<BookMetadata>(x.Metadata) ?? BookMetadata.Empty,
        })]);
    }

    /// <summary>대상 폴더와 비교해 바뀐 부분만 고친다. 취소해도 그때까지 읽은 정보는 남는다.</summary>
    public async Task<LibraryChange> RefreshAsync(string target, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var root = PathRules.Normalize(target);
        // 드라이브가 빠졌을 때 저장된 현황을 모두 지우지 않는다.
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("대상 폴더를 찾을 수 없습니다.");
        var library = TargetLibrary.Read(root, progress, ct);
        using var db = _data.Open();
        var saved = new Dictionary<string, Saved>(StringComparer.Ordinal);
        using (var command = Query(db, "SELECT path,size,modified,status FROM library_books WHERE root=$a", root))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) saved[reader.GetString(0)] = new Saved(reader.GetInt64(1), reader.GetInt64(2), (BookStatus)reader.GetInt32(3));

        var changed = library.Files.Where(x => !IsSame(x, saved.GetValueOrDefault(x.RelativePath))).ToList();
        var found = library.Files.Select(x => x.RelativePath).ToHashSet(StringComparer.Ordinal);
        var removed = saved.Keys.Where(x => !found.Contains(x) && !library.SkippedFolders.Any(f => PathRules.IsSameOrInside(Path.Combine(root, x), f))).ToList();
        using (var transaction = db.BeginTransaction())
        {
            foreach (var path in removed) DataFile.Run(db, transaction, "DELETE FROM library_books WHERE root=$a AND path=$b", Key(root), path);
            transaction.Commit();
        }

        var reporter = new ProgressReporter(progress);
        reporter.StartStage("서재의 책 정보 읽는 중", changed.Count);
        var done = 0;
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        foreach (var batch in changed.Chunk(BatchSize))
        {
            var books = new ScannedBook[batch.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, batch.Length), parallel, async (i, token) =>
            {
                books[i] = await _scanner.ReadAsync(new FileInfo(batch[i].FullPath), token).ConfigureAwait(false);
                reporter.Report(Interlocked.Increment(ref done), books[i].FileName);
            }).ConfigureAwait(false);
            using var transaction = db.BeginTransaction();
            for (var i = 0; i < batch.Length; i++)
                DataFile.Run(db, transaction, "INSERT OR REPLACE INTO library_books(root,path,size,modified,status,reason,metadata) VALUES($a,$b,$c,$d,$e,$f,$g)",
                    Key(root), batch[i].RelativePath, batch[i].Size, batch[i].LastWriteTimeUtc.Ticks, (int)books[i].Status, books[i].Reason, JsonSerializer.Serialize(books[i].Metadata));
            transaction.Commit();
        }
        DataFile.Run(db, null, "INSERT OR REPLACE INTO library_checks(root,saved) VALUES($a,$b)", Key(root), DateTime.UtcNow.Ticks);
        return new LibraryChange(changed.Count, removed.Count, library.SkippedFolders);
    }

    private static bool IsSame(ShelfFile file, Saved? saved) => saved is not null && saved.Size == file.Size && saved.Modified == file.LastWriteTimeUtc.Ticks &&
        saved.Status != BookStatus.Inaccessible && (saved.Status != BookStatus.CloudOnly || file.IsCloudOnly); // 잠시 못 읽은 파일과 내려받은 파일은 다시 읽는다.

    private static SqliteCommand Query(SqliteConnection db, string sql, string root)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$a", Key(root));
        return command;
    }
}
