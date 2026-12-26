using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Planning;

/// <param name="Path">대상 폴더를 기준으로 한 상대 경로. 맨 위는 빈 문자열.</param>
/// <param name="Books">정리한 뒤의 권수. 이미 있던 책도 포함한다.</param>
/// <param name="Added">이번에 들어오는 권수.</param>
public sealed record ShelfNode(string Name, string Path, int Books, int Added, IReadOnlyList<ShelfNode> Children);

/// <summary>정리가 끝난 뒤의 폴더 구조(R44).</summary>
public static class ShelfTree
{
    private sealed class Folder
    {
        public readonly SortedDictionary<string, Folder> Children = new(StringComparer.CurrentCultureIgnoreCase);
        public readonly HashSet<object> Books = [];
        public readonly HashSet<object> Added = [];
    }

    /// <summary>폴더와 책의 열쇠로 트리를 만든다.</summary>
    /// <param name="keep">책이 없어도 남겨 둘 폴더. 검색 결과가 바뀌어도 고른 폴더가 사라지지 않게 한다.</param>
    public static ShelfNode Build(IEnumerable<(string Folder, object Key)> books, string keep = "")
    {
        var root = new Folder();
        foreach (var (folder, key) in books) Add(root, folder, key, isNew: false);
        var kept = root;
        foreach (var name in keep.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!kept.Children.TryGetValue(name, out var next)) kept.Children.Add(name, next = new Folder());
            kept = next;
        }
        return Convert("", "", root);
    }

    public static ShelfNode Build(MovePlan plan, TargetLibrary library)
    {
        var root = new Folder();
        var moving = plan.Moves.Where(x => x.To is not null && PathRules.IsSameOrInside(x.File.FullPath, plan.Target)).Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in library.Files.Where(x => !moving.Contains(x.FullPath)))
        {
            var folder = Path.GetDirectoryName(file.RelativePath) ?? "";
            Add(root, folder, MovePlan.StemKey(folder, file.RelativePath), isNew: false);
        }
        foreach (var move in plan.Moves.Where(x => x.To is not null))
            // 이름이 같고 형식만 다르면 한 권으로 센다(R19).
            Add(root, move.ToFolder!, MovePlan.StemKey(move.ToFolder!, move.To!), !moving.Contains(move.File.FullPath));
        return Convert("", "", root);
    }

    private static void Add(Folder folder, string path, object key, bool isNew)
    {
        foreach (var name in path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Prepend(null))
        {
            if (name is not null)
            {
                if (!folder.Children.TryGetValue(name, out var child)) folder.Children[name] = child = new Folder();
                folder = child;
            }
            if (folder.Books.Add(key) && isNew) folder.Added.Add(key);
        }
    }

    private static ShelfNode Convert(string name, string path, Folder folder) => new(name, path, folder.Books.Count, folder.Added.Count,
        [.. folder.Children.OrderBy(x => path.Length > 0 ? 0 : x.Key switch { GenreCatalog.Unclassified => 1, GenreCatalog.Duplicates => 2, _ => 0 })
            .Select(x => Convert(x.Key, System.IO.Path.Combine(path, x.Key), x.Value))]);
}
