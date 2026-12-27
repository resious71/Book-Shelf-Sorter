using BookShelfSorter.Core.Series;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>고른 책을 시리즈로 묶을 때 물어볼 내용(R87, R90).</summary>
/// <param name="picker">시리즈 폴더를 둘 장르. 책장에서만 고른다.</param>
public sealed partial class SeriesRequest(string heading, IReadOnlyList<string> titles, string hint, GenrePicker? picker = null) : ObservableObject
{
    private const int MaxTitles = 6;

    public string Heading { get; } = heading;
    public string Books { get; } = string.Join(Environment.NewLine, titles.Take(MaxTitles).Select(x => $"· {x}")) + (titles.Count > MaxTitles ? $"{Environment.NewLine}외 {titles.Count - MaxTitles:N0}권" : "");
    public string Hint { get; } = hint;
    public GenrePicker? Picker { get; } = picker;
    public bool HasPicker => Picker is not null;
    [ObservableProperty] public partial string Name { get; set; } = "";
    public bool IsComplete => TextKey.ForTitle(Name).Length > 0 && Picker?.IsComplete != false;
}
