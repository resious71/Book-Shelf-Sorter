using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Metadata;

/// <summary>책 옆에 따로 저장된 표지 그림. 책과 이름이 같은 그림이나 calibre의 cover.jpg다.</summary>
internal static class CoverFile
{
    private static readonly string[] Types = [".jpg", ".jpeg", ".png", ".webp"];

    public static IEnumerable<CoverCandidate> Find(string bookPath)
    {
        var folder = Path.GetDirectoryName(bookPath)!;
        var stem = Path.GetFileNameWithoutExtension(bookPath);
        foreach (var type in Types)
            if (Read(Path.Combine(folder, stem + type)) is { } data) yield return new(data);
        var shared = Types.Select(x => Path.Combine(folder, "cover" + x)).FirstOrDefault(File.Exists);
        if (shared is not null && IsOnlyBook(folder, stem) && Read(shared) is { } cover) yield return new(cover);
    }

    /// <summary>여러 책이 섞인 폴더에서는 어느 책의 파일인지 알 수 없다.</summary>
    public static bool IsOnlyBook(string folder, string stem) => Directory.EnumerateFiles(folder).Where(BookFormats.IsSupported)
        .All(x => Path.GetFileNameWithoutExtension(x).Equals(stem, StringComparison.OrdinalIgnoreCase));

    private static byte[]? Read(string path)
    {
        if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= CoverReader.MaxImage } file || BookScanner.IsCloudOnly(file.Attributes)) return null;
        using var stream = MetadataService.OpenShared(path);
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }
}
