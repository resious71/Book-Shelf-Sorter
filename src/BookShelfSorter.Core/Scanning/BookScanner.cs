using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Progress;

namespace BookShelfSorter.Core.Scanning;

public sealed record ScanOptions
{
    public required string Source { get; init; }
    public bool IncludeSubfolders { get; init; } = true;
    public IReadOnlyList<string> ExcludedFolders { get; init; } = [];
    /// <summary>앞에서부터 이만큼만 읽는다(R46). null이면 전체.</summary>
    public int? Limit { get; init; }
    /// <summary>폴더를 찾지 않고 이 파일만 읽는다. 감시에서 찾은 새 책에 쓴다(R67).</summary>
    public IReadOnlyList<string>? Files { get; init; }
}

/// <param name="SkippedFolders">권한 등의 문제로 열지 못한 폴더와 이유.</param>
public sealed record ScanResult(IReadOnlyList<ScannedBook> Books, IReadOnlyList<string> SkippedFolders);

/// <summary>폴더에서 책을 찾아 정보를 읽는다. 어떤 파일도 만들거나 바꾸지 않는다.</summary>
public sealed class BookScanner(MetadataService metadata)
{
    /// <summary>한 파일이 전체 작업을 멈추지 않도록 하는 제한 시간.</summary>
    public TimeSpan FileTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public Task<ScanResult> ScanAsync(
        ScanOptions options, Action<ScannedBook>? onBook, IProgress<JobProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ScanCoreAsync(options, onBook, new ProgressReporter(progress), ct), ct);

    private async Task<ScanResult> ScanCoreAsync(
        ScanOptions options, Action<ScannedBook>? onBook, ProgressReporter progress, CancellationToken ct)
    {
        progress.StartStage("파일 찾는 중", null);
        var skipped = new List<string>();
        var files = options.Files is { } only ? [.. only.Select(x => new FileInfo(x)).Where(x => x.Exists)] : FindFiles(options, skipped, progress, ct);

        if (options.Limit is { } limit && files.Count > limit) files.RemoveRange(limit, files.Count - limit);

        progress.StartStage("책 정보 읽는 중", files.Count);
        var books = new ScannedBook[files.Count];
        var order = new Lock();
        var next = 0;
        var done = 0;
        var parallel = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
        };
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), parallel, async (i, token) =>
        {
            var book = await ReadAsync(files[i], token).ConfigureAwait(false);
            lock (order)
            {
                // 여러 권을 동시에 읽어도 화면에는 찾은 순서대로 전달한다.
                books[i] = book;
                while (next < books.Length && books[next] is { } ready)
                {
                    onBook?.Invoke(ready);
                    next++;
                }
            }
            progress.Report(Interlocked.Increment(ref done), book.FileName);
        }).ConfigureAwait(false);
        return new ScanResult(books, skipped);
    }

    internal static List<FileInfo> FindFiles(
        ScanOptions options, List<string> skipped, ProgressReporter progress, CancellationToken ct)
    {
        var files = new List<FileInfo>();
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(PathRules.Normalize(options.Source)));
        var root = true;
        while (folders.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            if (options.ExcludedFolders.Any(x => PathRules.IsSameOrInside(folder.FullName, x))) continue;
            var subfolders = new List<DirectoryInfo>();
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos("*", ListEverything))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry is DirectoryInfo sub)
                    {
                        if (options.IncludeSubfolders && ShouldEnter(sub)) subfolders.Add(sub);
                    }
                    else if (entry is FileInfo file && BookFormats.IsSupported(file.Name) && !IsSystemEntry(file.Attributes))
                    {
                        files.Add(file);
                        progress.Report(files.Count, file.Name);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 소스 폴더 자체를 못 여는 것은 건너뛸 문제가 아니라 실패다.
                if (root) throw;
                skipped.Add($"{folder.FullName}: {DescribeAccessError(e)}");
            }
            root = false;
            subfolders.Reverse();
            subfolders.ForEach(folders.Push);
        }
        return files;
    }

    internal static readonly EnumerationOptions ListEverything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

    /// <summary>링크 폴더는 무한 반복이나 중복을 막기 위해 들어가지 않는다. OneDrive 폴더는 링크가 아니므로 들어간다.</summary>
    internal static bool ShouldEnter(DirectoryInfo folder)
    {
        if (IsSystemEntry(folder.Attributes)) return false;
        return !folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.LinkTarget is null;
    }

    private static bool IsSystemEntry(FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.System) && attributes.HasFlag(FileAttributes.Hidden);

    internal async Task<ScannedBook> ReadAsync(FileInfo file, CancellationToken ct)
    {
        ScannedBook Make(BookStatus status, string? reason, BookMetadata? data = null) => new()
        {
            FullPath = file.FullName,
            Extension = file.Extension.ToLowerInvariant(),
            Size = file.Length,
            LastWriteTimeUtc = file.LastWriteTimeUtc,
            Status = status,
            Reason = reason,
            Metadata = data ?? BookMetadata.Empty,
        };

        try
        {
            // 클라우드 전용 파일은 열기만 해도 내려받으므로 가장 먼저 확인한다.
            if (IsCloudOnly(file.Attributes)) return Make(BookStatus.CloudOnly, "클라우드에만 있는 파일");
            if (file.Length == 0) return Make(BookStatus.Damaged, "크기가 0인 파일");

            var read = await Task.Run(() => metadata.Read(file.FullName), CancellationToken.None)
                .WaitAsync(FileTimeout, ct).ConfigureAwait(false);
            if (read.Protection is { } protection) return Make(BookStatus.Protected, protection, read.Metadata);
            var notBook = NotBookDetector.FindReason(file.FullName, file.Length, read.Metadata);
            return notBook is null
                ? Make(BookStatus.Ready, null, read.Metadata)
                : Make(BookStatus.NotBook, notBook, read.Metadata);
        }
        catch (DamagedBookException e)
        {
            return Make(BookStatus.Damaged, e.Message);
        }
        catch (TimeoutException)
        {
            return Make(BookStatus.Inaccessible, "읽는 데 시간이 너무 오래 걸림");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 목록을 만든 뒤 사라진 파일은 FileInfo에서 크기를 읽을 수 없다.
            return File.Exists(file.FullName)
                ? Make(BookStatus.Inaccessible, DescribeAccessError(e))
                : new ScannedBook
                {
                    FullPath = file.FullName,
                    Extension = file.Extension.ToLowerInvariant(),
                    Size = 0,
                    LastWriteTimeUtc = default,
                    Status = BookStatus.Inaccessible,
                    Reason = "스캔하는 동안 사라진 파일",
                };
        }
    }

    public static bool IsCloudOnly(FileAttributes attributes)
    {
        const FileAttributes recallOnOpen = (FileAttributes)0x40000;
        const FileAttributes recallOnDataAccess = (FileAttributes)0x400000;
        return (attributes & (FileAttributes.Offline | recallOnOpen | recallOnDataAccess)) != 0;
    }

    private static string DescribeAccessError(Exception e)
    {
        const int sharingViolation = unchecked((int)0x80070020), lockViolation = unchecked((int)0x80070021);
        if (e is UnauthorizedAccessException) return "읽을 권한이 없음";
        return e.HResult is sharingViolation or lockViolation ? "다른 프로그램에서 사용 중" : "읽을 수 없음";
    }
}
