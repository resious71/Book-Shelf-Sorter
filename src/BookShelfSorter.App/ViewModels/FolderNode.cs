using BookShelfSorter.Core.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>정리 후 폴더 트리의 한 줄. 다시 계산해도 펼친 상태와 선택을 유지한다.</summary>
public sealed partial class FolderNode : ObservableObject
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Name;
    public FolderNode(ShelfNode node, IReadOnlySet<string> expanded, string? selected, string root = "대상 폴더")
    {
        Name = node.Path.Length == 0 ? root : node.Name;
        Path = node.Path;
        Books = node.Books;
        Added = node.Added;
        Children = [.. node.Children.Select(x => new FolderNode(x, expanded, selected))];
        IsExpanded = Path.Length == 0 || expanded.Contains(Path);
        IsSelected = Path == selected;
    }

    public string Name { get; }
    public string Path { get; }
    public int Books { get; }
    public int Added { get; }
    public IReadOnlyList<FolderNode> Children { get; }
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>끌고 있는 책을 놓을 수 있는 폴더로 가리키고 있는지 여부(R92).</summary>
    [ObservableProperty] public partial bool IsDropTarget { get; set; }

    public IEnumerable<FolderNode> All => Children.SelectMany(x => x.All).Prepend(this);
}
