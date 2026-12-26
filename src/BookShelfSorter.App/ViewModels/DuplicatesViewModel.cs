using System.IO;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Scanning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

public sealed partial class DuplicateRow(DuplicateFile file, string place, string keep) : ObservableObject
{
    public DuplicateFile File { get; } = file;
    public string FileName { get; } = Path.GetFileName(file.Path);
    public string Place { get; } = place;
    public string Keep { get; } = keep;
    public string SizeText { get; } = BookRow.FormatSize(file.Size);
    [ObservableProperty] public partial bool IsChosen { get; set; }
}

/// <summary>지울 중복을 고르는 창(R78). 처음에는 아무것도 고르지 않는다.</summary>
public sealed partial class DuplicatesViewModel : ObservableObject
{
    private bool _isChanging;

    public DuplicatesViewModel(IReadOnlyList<DuplicateFile> files, string source, string target)
    {
        Rows = [.. files.Select(x => new DuplicateRow(x, Show(Path.GetDirectoryName(x.Path)!), Show(x.Keep)))];
        foreach (var row in Rows)
            row.PropertyChanged += (_, _) => { if (!_isChanging) Update(); };
        Update();

        string Show(string path) => target.Length > 0 && PathRules.IsSameOrInside(path, target) ? $"[대상] {Path.GetRelativePath(target, path)}"
            : source.Length > 0 && PathRules.IsSameOrInside(path, source) ? $"[소스] {Path.GetRelativePath(source, path)}" : path;
    }

    public IReadOnlyList<DuplicateRow> Rows { get; }
    public string Heading => $"내용이 완전히 같은 책이 {Rows.Count:N0}개 있습니다";
    public List<DuplicateFile> Chosen => [.. Rows.Where(x => x.IsChosen).Select(x => x.File)];
    [ObservableProperty] public partial string ChosenText { get; set; } = "";
    [ObservableProperty] public partial bool HasChosen { get; set; }
    /// <summary>일부만 골랐으면 null.</summary>
    [ObservableProperty] public partial bool? AllChosen { get; set; } = false;

    partial void OnAllChosenChanged(bool? value)
    {
        if (_isChanging || value is not { } all) return;
        _isChanging = true;
        foreach (var row in Rows) row.IsChosen = all;
        _isChanging = false;
        Update();
    }

    private void Update()
    {
        var chosen = Rows.Where(x => x.IsChosen).ToList();
        HasChosen = chosen.Count > 0;
        ChosenText = HasChosen ? $"{chosen.Count:N0}개를 골랐습니다 ({BookRow.FormatSize(chosen.Sum(x => x.File.Size))})" : "지울 책을 골라 주세요";
        _isChanging = true;
        AllChosen = chosen.Count == 0 ? false : chosen.Count == Rows.Count ? true : null;
        _isChanging = false;
    }
}
