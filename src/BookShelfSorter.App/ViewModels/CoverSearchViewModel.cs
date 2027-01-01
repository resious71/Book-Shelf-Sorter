using System.Windows.Media;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Online;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>찾은 표지 하나.</summary>
public sealed record CoverChoice(FoundCover Cover, ImageSource Picture)
{
    public string Title => Cover.Title;
    public string Detail => Cover.Detail;
    public string Tip => Detail.Length > 0 ? $"{Title}{Environment.NewLine}{Detail}" : Title;
    public override string ToString() => $"{Title} {Detail}";
}

/// <summary>표지를 찾는 책 한 권.</summary>
public sealed partial class CoverRow(ShelfBook book) : ObservableObject
{
    public ShelfBook Book { get; } = book;
    public string Title { get; } = book.TitleWithFormat;
    public override string ToString() => Title;
    [ObservableProperty] public partial string State { get; set; } = "찾는 중입니다.";
    [ObservableProperty] public partial IReadOnlyList<CoverChoice> Choices { get; set; } = [];
    [ObservableProperty] public partial CoverChoice? Selected { get; set; }
    /// <summary>고른 표지를 넣을지 여부.</summary>
    [ObservableProperty] public partial bool IsChosen { get; set; }
    public bool HasChoices => Choices.Count > 0;

    partial void OnChoicesChanged(IReadOnlyList<CoverChoice> value) => OnPropertyChanged(nameof(HasChoices));
    partial void OnSelectedChanged(CoverChoice? value) => IsChosen = value is not null;
    partial void OnIsChosenChanged(bool value)
    {
        if (value && Selected is null) Selected = Choices.FirstOrDefault();
    }
}

/// <summary>온라인에서 찾은 표지를 보고 고른다(R116). 고르기 전에는 아무것도 저장하지 않는다.</summary>
public sealed partial class CoverSearchViewModel : ObservableObject
{
    private readonly CoverFinder _finder;
    private readonly CancellationTokenSource _closing = new();

    public CoverSearchViewModel(CoverFinder finder, IReadOnlyList<ShelfBook> books)
    {
        _finder = finder;
        Rows = [.. books.Select(x => new CoverRow(x))];
        foreach (var row in Rows)
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(CoverRow.IsChosen)) return;
                OnPropertyChanged(nameof(OkText));
                OnPropertyChanged(nameof(CanAccept));
            };
        Summary = $"{Rows.Count:N0}권의 표지를 국립중앙도서관에서 찾습니다.";
    }

    public IReadOnlyList<CoverRow> Rows { get; }
    [ObservableProperty] public partial string Summary { get; set; }
    [ObservableProperty] public partial bool IsSearching { get; set; } = true;
    public IReadOnlyList<CoverRow> Chosen => [.. Rows.Where(x => x is { IsChosen: true, Selected: not null })];
    public bool CanAccept => Chosen.Count > 0;
    public string OkText => Chosen.Count is > 0 and var count ? $"표지 {count:N0}개 넣기" : "표지 넣기";

    public void Stop() => _closing.Cancel();

    public async Task SearchAsync()
    {
        var items = Rows.ToDictionary(x => new BookItem(x.Book.Main.File), ReferenceEqualityComparer.Instance as IEqualityComparer<BookItem>);
        var done = 0;
        var report = new Progress<(CoverRow Row, IReadOnlyList<CoverChoice> Choices)>(x =>
        {
            x.Row.Choices = x.Choices;
            x.Row.State = x.Choices.Count == 0 ? "찾지 못했습니다." : "";
            if (x.Choices.FirstOrDefault(y => y.Cover.IsSure) is { } sure) x.Row.Selected = sure;
            if (IsSearching) Summary = $"{Rows.Count:N0}권 중 {++done:N0}권을 찾아봤습니다.";
        });
        var problem = "";
        try
        {
            problem = await Task.Run(() => _finder.FindAsync([.. items.Keys], CoverImage.CanDraw,
                (item, covers) => ((IProgress<(CoverRow, IReadOnlyList<CoverChoice>)>)report).Report((items[item], [.. covers.Select(x => (Cover: x, Picture: CoverImage.Draw(x.Image))).Where(x => x.Picture is not null).Select(x => new CoverChoice(x.Cover, x.Picture!))])), _closing.Token));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (BookshelfViewModel.IsStorageError(e)) { problem = $"표지를 찾지 못했습니다. {e.Message}"; }
        IsSearching = false;
        foreach (var row in Rows.Where(x => !x.HasChoices && problem.Length > 0 && x.State != "찾지 못했습니다.")) row.State = "찾아보지 못했습니다.";
        var found = Rows.Count(x => x.HasChoices);
        Summary = (problem.Length > 0 ? problem + " " : "") + (found == 0 ? "찾은 표지가 없습니다. [PC의 그림으로 지정]으로 다른 그림을 넣을 수 있습니다." : $"{Rows.Count:N0}권 중 {found:N0}권의 표지를 찾았습니다. 넣을 표지를 확인해 주세요.");
    }
}
