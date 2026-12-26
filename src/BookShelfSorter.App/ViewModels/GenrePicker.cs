using BookShelfSorter.Core.Classification;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>장르, 서브 장르, 세부 장르를 차례로 고르는 상자 세 개.</summary>
public sealed partial class GenrePicker : ObservableObject
{
    [ObservableProperty] public partial IReadOnlyList<GenreDefinition> Genres { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> SubGenres { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Details { get; set; } = [];
    [ObservableProperty] public partial GenreDefinition? Genre { get; set; }
    [ObservableProperty] public partial string? SubGenre { get; set; }
    [ObservableProperty] public partial string? Detail { get; set; }

    public bool IsComplete => Genre is not null && SubGenre is not null && Detail is not null;
    /// <summary>'서브 장르\세부 장르'. 서브 장르가 '기타'이면 null.</summary>
    public string? Path => SubGenre is null or GenreCatalog.Other ? null : Detail is null or GenreCatalog.Other ? SubGenre : GenreNode.PathOf(SubGenre, Detail);

    /// <param name="shown">화면에 보이는 이름. 예: '판타지 › 정통 판타지'</param>
    public void Set(IReadOnlyList<GenreDefinition> genres, string? genre, string shown)
    {
        Genres = genres;
        Genre = genres.FirstOrDefault(x => x.Name == genre);
        if (Genre is null) return;
        var parts = shown.Split(" › ");
        SubGenre = SubGenres.Contains(parts[0]) ? parts[0] : GenreCatalog.Other;
        Detail = parts.Length > 1 && Details.Contains(parts[1]) ? parts[1] : GenreCatalog.Other;
    }

    partial void OnGenreChanged(GenreDefinition? value)
    {
        SubGenres = value is null ? [] : [.. value.Parents, GenreCatalog.Other];
        SubGenre = value is null ? null : GenreCatalog.Other;
    }

    partial void OnSubGenreChanged(string? value)
    {
        Details = value is null || Genre is null ? [] : [.. Genre.DetailsOf(value), GenreCatalog.Other];
        Detail = value is null ? null : GenreCatalog.Other;
    }
}
