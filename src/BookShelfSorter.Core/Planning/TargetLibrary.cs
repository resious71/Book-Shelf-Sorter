using System.Collections.Concurrent;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Planning;

/// <summary>대상 폴더에 이미 있는 책 파일.</summary>
public sealed record ShelfFile(string FullPath, string RelativePath, long Size, DateTime LastWriteTimeUtc, bool IsCloudOnly);

/// <summary>대상 폴더의 현재 상태. 읽기만 하며, 폴더가 아직 없으면 비어 있다.</summary>
public sealed class TargetLibrary
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, BookMetadata> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly MetadataService _reader = new();
    private (IReadOnlyList<GenreDefinition> Genres, List<BookItem> Items)? _shelved;

    private TargetLibrary(string root) => Root = root;

    public string Root { get; }
    public IReadOnlyList<ShelfFile> Files { get; private set; } = [];
    /// <summary>이미 쓰인 이름. 책이 아닌 파일과 폴더도 포함한 상대 경로다.</summary>
    public IReadOnlySet<string> Entries { get; private set; } = new HashSet<string>();
    /// <summary>폴더가 아닌 파일의 상대 경로. 같은 이름의 폴더를 만들 수 없다.</summary>
    public IReadOnlySet<string> FileEntries { get; private set; } = new HashSet<string>();
    public IReadOnlyList<string> SkippedFolders { get; private set; } = [];
    /// <summary>다시 분류하려고 목록에 넣은 파일. 이미 정리된 책으로 한 번 더 세지 않는다.</summary>
    public IReadOnlySet<string> Listed { get; set; } = new HashSet<string>();

    public static TargetLibrary Read(string target, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var library = new TargetLibrary(PathRules.Normalize(target));
        var reporter = new ProgressReporter(progress);
        reporter.StartStage("대상 폴더 확인하는 중", null);
        var files = new List<ShelfFile>();
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        var folders = new Stack<DirectoryInfo>();
        if (Directory.Exists(library.Root)) folders.Push(new DirectoryInfo(library.Root));
        var isRoot = true;
        while (folders.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos("*", BookScanner.ListEverything))
                {
                    var relative = Path.GetRelativePath(library.Root, entry.FullName);
                    entries.Add(relative);
                    if (entry is DirectoryInfo sub)
                    {
                        if (BookScanner.ShouldEnter(sub)) folders.Push(sub);
                        continue;
                    }
                    fileEntries.Add(relative);
                    if (entry is not FileInfo file || !BookFormats.IsSupported(file.Name)) continue;
                    files.Add(new ShelfFile(file.FullName, relative, file.Length, file.LastWriteTimeUtc, BookScanner.IsCloudOnly(file.Attributes)));
                    reporter.Report(files.Count, file.Name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (isRoot) throw;
                skipped.Add(folder.FullName);
            }
            isRoot = false;
        }
        library.Files = files;
        library.Entries = entries;
        library.FileEntries = fileEntries;
        library.SkippedFolders = skipped;
        return library;
    }

    /// <summary>
    /// 새 책과 제목이 같아 같은 시리즈나 같은 책일 수 있는 기존 책을 찾는다.
    /// 전체를 열면 느리므로 파일명으로 먼저 고르고, 고른 책만 저자와 권수를 읽는다.
    /// </summary>
    public IReadOnlyList<BookItem> FindRelated(IEnumerable<string> titleKeys, IReadOnlyList<GenreDefinition> genres, CancellationToken ct)
    {
        if (_shelved is not { } cached || !ReferenceEquals(cached.Genres, genres))
        {
            var catalog = new GenreCatalog(genres);
            var items = Files.AsParallel().AsOrdered().WithCancellation(ct)
                .Select(x => (File: x, Location: Locate(x.RelativePath, catalog))).Where(x => x.Location is not null)
                .Select(x => MakeItem(x.File, x.Location!, BookMetadata.Empty)).ToList();
            _shelved = cached = (genres, items);
        }
        var keys = titleKeys.Where(x => x.Length > 0).ToHashSet();
        var shelved = cached.Items.Where(x => !Listed.Contains(x.Book.FullPath)).ToList();
        var found = shelved.Where(x => keys.Contains(x.SeriesKey) || keys.Contains(x.FileTitleKey)).ToList();
        // 시리즈 폴더의 책은 제목이 달라도 함께 본다.
        var folders = found.Where(x => x.Shelf!.Series is not null).Select(x => x.Shelf!).ToHashSet();
        var related = shelved.Where(x => folders.Contains(x.Shelf!)).Union(found).ToList();
        return [.. related.AsParallel().AsOrdered().WithDegreeOfParallelism(4).WithCancellation(ct).Select(Complete)];
    }

    private BookItem Complete(BookItem item)
    {
        if (item.Book.Status == BookStatus.CloudOnly) return item; // 열면 내려받게 된다.
        var metadata = _metadata.GetOrAdd(item.Book.FullPath, path =>
        {
            try
            {
                var read = Task.Run(() => _reader.Read(path).Metadata);
                return read.Wait(ReadTimeout) ? read.Result : BookMetadata.Empty;
            }
            catch (AggregateException) { return BookMetadata.Empty; } // 읽지 못하면 파일명만 쓴다.
        });
        return new BookItem(item.Book with { Metadata = metadata }, item.Shelf);
    }

    private static BookItem MakeItem(ShelfFile file, ShelfLocation location, BookMetadata metadata) => new(new ScannedBook
    {
        FullPath = file.FullPath, Extension = Path.GetExtension(file.FullPath).ToLowerInvariant(), Size = file.Size,
        LastWriteTimeUtc = file.LastWriteTimeUtc, Status = file.IsCloudOnly ? BookStatus.CloudOnly : BookStatus.Ready, Metadata = metadata,
    }, location);

    /// <summary>우리가 만드는 구조(장르\서브 장르\세부 장르\[시리즈\]책)와 이전의 2단계 구조(장르\서브 장르\[시리즈\]책)에 있는 책만 위치를 안다.</summary>
    /// <param name="useFormerNames">이름을 바꾸기 전의 폴더도 지금 장르로 본다. 재분류에서 새 이름의 폴더로 옮기기 위해 쓴다(R71).</param>
    internal static ShelfLocation? Locate(string relative, GenreCatalog catalog, bool useFormerNames = false)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar);
        if (parts.Length < 3) return null;
        var genre = catalog.Genres.FirstOrDefault(x => x.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        var sub = genre?.Parents.FirstOrDefault(x => x.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        var isOther = parts[1] == GenreCatalog.Other;
        if (genre is null || sub is null && !isOther)
        {
            if (!useFormerNames || !catalog.TryResolve(parts[0], parts[1], out var renamed, out sub) || sub is null && !isOther) return null;
            genre = catalog.Genres.First(x => x.Name == renamed);
        }
        var folders = parts[2..^1];
        if (sub is null) return new ShelfLocation(genre.Name, null, folders.FirstOrDefault());
        if (folders.Length == 0) return new ShelfLocation(genre.Name, sub, null) { IsFlat = true };
        if (folders[0] == GenreCatalog.Other) return new ShelfLocation(genre.Name, sub, folders.ElementAtOrDefault(1));
        var path = sub + GenreCatalog.Separator + folders[0];
        if (genre.SubGenres.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } detail) return new ShelfLocation(genre.Name, detail, folders.ElementAtOrDefault(1));
        if (genre.FormerSubGenres.ContainsKey(path)) // 이름을 바꾸기 전의 세부 장르 폴더
            return useFormerNames && catalog.TryResolve(genre.Name, path, out _, out var now) ? new ShelfLocation(genre.Name, now, folders.ElementAtOrDefault(1)) : null;
        return new ShelfLocation(genre.Name, sub, folders[0]) { IsFlat = true };
    }
}
