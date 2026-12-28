using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Series;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>고른 책을 넣을 시리즈를 고른다(R93).</summary>
public sealed partial class AddToSeriesRequest : ObservableObject
{
    private readonly IReadOnlyList<ShelfSeries> _all;

    /// <param name="titles">넣을 책의 제목. 제목에 이름이 들어 있는 시리즈를 미리 골라 둔다.</param>
    public AddToSeriesRequest(IReadOnlyList<string> titles, string hint, IReadOnlyList<ShelfSeries> all)
    {
        _all = all;
        Books = titles.Count == 1 ? titles[0] : $"{titles[0]} 외 {titles.Count - 1:N0}권";
        Hint = hint;
        Items = all;
        var keys = titles.Select(TextKey.ForTitle).ToList();
        Selected = all.Select(x => (Series: x, Key: TextKey.ForTitle(x.Name))).Where(x => x.Key.Length > 1 && keys.All(y => y.Contains(x.Key, StringComparison.Ordinal)))
            .OrderByDescending(x => x.Key.Length).FirstOrDefault().Series;
    }

    public string Books { get; }
    public string Hint { get; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ShelfSeries> Items { get; set; } = [];
    [ObservableProperty] public partial ShelfSeries? Selected { get; set; }

    partial void OnSearchChanged(string value)
    {
        var selected = Selected;
        var query = new TextSearch.Query(value);
        Items = [.. _all.Where(x => new TextSearch([x.Name, x.Place]).Matches(query))];
        Selected = Items.Contains(selected) ? selected : Items.Count == 1 ? Items[0] : null;
    }
}
