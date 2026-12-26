using System.Text;

namespace BookShelfSorter.Core.Classification;

/// <summary>대상 폴더 안의 저장 위치를 정한다(R16). 저자는 넣지 않는다.</summary>
public static class ShelfPath
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(x => new[] { $"COM{x}", $"LPT{x}" })], StringComparer.OrdinalIgnoreCase);

    /// <param name="isFlat">세부 장르 폴더 없이 2단계로 정리해 둔 위치(R76).</param>
    public static string For(string? genre, string? subGenre, string? series, bool isFlat = false)
    {
        if (genre is null) return GenreCatalog.Unclassified;
        var folder = subGenre is null ? Path.Combine(genre, GenreCatalog.Other)
            : isFlat || GenreCatalog.DetailOf(subGenre) is not null ? Path.Combine(genre, subGenre) : Path.Combine(genre, subGenre, GenreCatalog.Other);
        return series is null ? folder : Path.Combine(folder, CleanFolderName(series));
    }

    public static bool IsValidFolderName(string name) =>
        name.Length > 0 && name.IndexOfAny(Invalid) < 0 && name[^1] is not ('.' or ' ') && name[0] != ' ' && !IsReserved(name);

    public static string CleanFolderName(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
            if (!Invalid.Contains(c)) text.Append(c);
        var clean = string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        if (clean.Length > 100) clean = clean[..100].TrimEnd('.', ' ');
        if (clean.Length == 0) return "이름 없음";
        return IsReserved(clean) ? "_" + clean : clean;
    }

    private static bool IsReserved(string name) => Reserved.Contains(name.Split('.')[0].Trim());
}
