namespace BookShelfSorter.Core.Models;

public static class BookFormats
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".mobi", ".azw", ".azw3", ".kfx", ".fb2", ".lit", ".pdb", ".djvu",
        ".cbz", ".cbr", ".cb7", ".pdf", ".txt",
    };

    public static IReadOnlyCollection<string> All => Extensions;

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));
}
