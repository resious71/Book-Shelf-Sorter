using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Planning;

/// <summary>다시 분류할 범위(R4).</summary>
/// <param name="Folder">대상 폴더 바로 아래의 폴더. 전체이면 null.</param>
public sealed record ReclassifyScope(string Name, string? Folder)
{
    public static readonly ReclassifyScope All = new("대상 폴더 전체", null);
    public static readonly ReclassifyScope Unclassified = new("미분류", GenreCatalog.Unclassified);
}

/// <summary>대상 폴더의 책을 다시 분류할 준비를 한다. 읽기만 한다.</summary>
public static class Reclassification
{
    /// <summary>사용자가 이미 골라낸 중복 폴더는 다시 분류하지 않는다.</summary>
    public static ScanOptions Options(string target, ReclassifyScope scope) => new()
    {
        Source = scope.Folder is null ? target : Path.Combine(target, scope.Folder),
        ExcludedFolders = [Path.Combine(target, GenreCatalog.Duplicates)],
    };

    /// <returns>시작할 수 없는 이유. 문제가 없으면 null.</returns>
    public static string? Check(string target, ReclassifyScope scope)
    {
        if (string.IsNullOrWhiteSpace(target)) return "대상 폴더를 지정해 주세요.";
        if (!Path.IsPathFullyQualified(target)) return "대상 폴더는 드라이브부터 전체 경로로 입력해 주세요.";
        if (!Directory.Exists(target)) return "대상 폴더를 찾을 수 없습니다.";
        return Directory.Exists(Options(target, scope).Source) ? null : $"대상 폴더에 '{scope.Name}' 폴더가 없습니다.";
    }

    public static BookItem MakeItem(ScannedBook book, string target, GenreCatalog catalog)
    {
        var relative = Path.GetRelativePath(PathRules.Normalize(target), book.FullPath);
        return new BookItem(book, TargetLibrary.Locate(relative, catalog, true), Path.GetDirectoryName(relative) ?? "");
    }
}
