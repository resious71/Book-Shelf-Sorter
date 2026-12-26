using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Planning;

/// <summary>분류 결과와 대상 폴더의 현재 상태로 이동 계획을 만든다. 파일과 폴더를 바꾸지 않는다.</summary>
public sealed class MovePlanner(ContentComparer comparer)
{
    private const int MaxNameLength = 255;

    /// <param name="skipped">정리하지 않는 파일. 이유와 함께 계획에 남긴다.</param>
    /// <param name="toDuplicates">유사 중복을 비교해 사용자가 중복 폴더로 보내기로 한 파일.</param>
    /// <param name="classifiedOnly">장르를 찾지 못한 새 책과 그 사본은 소스 폴더에 남긴다(R77).</param>
    public MovePlan Build(string source, TargetLibrary library, IReadOnlyList<ClassifiedBook> books, IReadOnlyList<ScannedBook> skipped,
        IProgress<JobProgress>? progress, CancellationToken ct, IReadOnlySet<string>? toDuplicates = null, bool classifiedOnly = false)
    {
        // "책 (1).epub"보다 "책.epub"을 남기도록 순서를 정한다.
        var added = books.Where(x => x.Item.CurrentFolder is null).OrderBy(x => x.Item.FileNameInfo.Doubt == NumberDoubt.CopyNumber).ThenBy(x => x.Item.Book.FileName.Length)
            .Select(x => new ComparedFile(x.Item.Book.FullPath, x.Item.Book.Size, x.Item.Book.LastWriteTimeUtc)).ToList();
        var existing = library.Files.Select(x => new ComparedFile(x.FullPath, x.Size, x.LastWriteTimeUtc, !x.IsCloudOnly)).ToList();
        var duplicates = comparer.FindDuplicates(added, existing, progress, ct);

        // 사본만 중복 폴더로 가면 짝을 잃으므로, 남기는 책의 사본도 함께 남긴다.
        var left = !classifiedOnly ? [] : books.Where(x => x is { Classification.Genre: null, Item.CurrentFolder: null })
            .Select(x => x.Item.Book.FullPath).Where(x => !duplicates.ContainsKey(x) && toDuplicates?.Contains(x) != true).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new NameTable(library);
        var moves = new List<PlannedMove>();
        MoveShelvedVolumes(books, library, duplicates, names, moves);
        foreach (var book in books)
        {
            ct.ThrowIfCancellationRequested();
            var file = book.Item.Book;
            if (left.Contains(file.FullPath))
                moves.Add(new PlannedMove(file, MoveKind.Left, null, book, "장르를 찾지 못해 소스 폴더에 그대로 둠"));
            else if (duplicates.TryGetValue(file.FullPath, out var original) && left.Contains(original))
                moves.Add(new PlannedMove(file, MoveKind.Left, null, book, $"소스 폴더에 그대로 두는 책의 사본: {original}") { Original = original });
            else if (original is not null)
                moves.Add(names.Place(file, MoveKind.Duplicate, GenreCatalog.Duplicates, book, $"내용이 같은 책: {original}") with { Original = original });
            else if (toDuplicates?.Contains(file.FullPath) == true)
                moves.Add(names.Place(file, MoveKind.Duplicate, GenreCatalog.Duplicates, book, "유사 중복에서 골라 중복 폴더로 보냄"));
            else if (book.StaysInPlace)
                moves.Add(new PlannedMove(file, MoveKind.Keep, null, book, "이미 맞는 위치에 있음"));
            else if (book.Item.CurrentFolder is not null)
                moves.Add(names.Place(file, MoveKind.Reshelve, book.Folder, book, null));
            else
                moves.Add(names.Place(file, MoveKind.Shelve, book.Folder, book, null));
        }
        moves.AddRange(skipped.Select(x => new PlannedMove(x, MoveKind.Skipped, null, null, x.Reason ?? "정리 대상에서 뺀 파일")));

        return new MovePlan(source, library.Root, moves, DiskSpace.Check(source, library.Root, moves, isCopy: false)) { Similar = SimilarBooks.Find(books, duplicates) };
    }

    /// <summary>사용자가 정한 폴더로 옮기는 계획(R83). 같은 폴더 안에서만 옮긴다.</summary>
    /// <param name="files">파일과, <paramref name="library"/>를 기준으로 한 새 폴더.</param>
    public MovePlan Relocate(TargetLibrary library, IEnumerable<(ScannedBook File, string Folder)> files)
    {
        var names = new NameTable(library);
        var moves = files.Select(x => Path.GetDirectoryName(Path.GetRelativePath(library.Root, x.File.FullPath))!.Equals(x.Folder, StringComparison.OrdinalIgnoreCase)
            ? new PlannedMove(x.File, MoveKind.Keep, null, null, "이미 맞는 위치에 있음")
            : names.Place(x.File, MoveKind.Reshelve, x.Folder, null, "책장에서 옮김")).ToList();
        return new MovePlan(library.Root, library.Root, moves, DiskSpace.Check(library.Root, library.Root, moves, isCopy: false));
    }

    /// <summary>단권으로 정리했던 앞 권을 새로 생기는 시리즈 폴더로 함께 옮긴다.</summary>
    private static void MoveShelvedVolumes(IReadOnlyList<ClassifiedBook> books, TargetLibrary library,
        IReadOnlyDictionary<string, string> duplicates, NameTable names, List<PlannedMove> moves)
    {
        var present = library.Files.Select(x => x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in books.Where(x => x.Series is not null && !duplicates.ContainsKey(x.Item.Book.FullPath)).DistinctBy(x => x.Group))
        {
            foreach (var shelved in group.Group.Where(x => x is { Shelf.Series: null, CurrentFolder: null } && x.Shelf is not null && present.Contains(x.Book.FullPath)))
            {
                var book = group with { Item = shelved, ReviewReasons = ["이미 정리된 책을 새 시리즈 폴더로 함께 옮김"], Classification = group.Classification with { Basis = "이미 정리된 책" } };
                moves.Add(shelved.Book.Status == BookStatus.CloudOnly
                    ? new PlannedMove(shelved.Book, MoveKind.Blocked, null, book, "클라우드에만 있는 파일이라 시리즈 폴더로 옮길 수 없음")
                    : names.Place(shelved.Book, MoveKind.ShelfMove, group.Folder, book, "이미 정리된 책의 이동"));
            }
        }
    }

    /// <summary>이미 쓰인 이름과 이번에 쓸 이름을 기억해, 겹치면 번호를 붙인다.</summary>
    private sealed class NameTable(TargetLibrary library)
    {
        private readonly HashSet<string> _used = new(library.Entries, StringComparer.OrdinalIgnoreCase);

        public PlannedMove Place(ScannedBook file, MoveKind kind, string folder, ClassifiedBook? book, string? note)
        {
            for (var parent = folder; !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (library.FileEntries.Contains(parent))
                    return new PlannedMove(file, MoveKind.Blocked, null, book, $"폴더를 만들 자리에 같은 이름의 파일이 있음: {parent}");

            var to = Path.Combine(folder, file.FileName);
            if (_used.Add(to)) return new PlannedMove(file, kind, to, book, note);
            var stem = Path.GetFileNameWithoutExtension(file.FileName);
            var extension = Path.GetExtension(file.FileName);
            for (var number = 2; ; number++)
            {
                var name = $"{stem} [{number}]{extension}";
                if (name.Length > MaxNameLength) return new PlannedMove(file, MoveKind.Blocked, null, book, "이름이 겹치지만 파일명이 너무 길어 번호를 붙일 수 없음");
                to = Path.Combine(folder, name);
                if (!_used.Add(to)) continue;
                var renamed = $"같은 이름이 있어 '{name}'(으)로 저장";
                return new PlannedMove(file, kind, to, book, note is null ? renamed : $"{note} / {renamed}") { IsRenamed = true };
            }
        }
    }
}
