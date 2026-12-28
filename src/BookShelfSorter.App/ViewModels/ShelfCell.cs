using System.IO;
using System.Windows.Media;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Scanning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>장르 하위 탭. 탭마다 검색어와 고른 폴더를 따로 기억한다.</summary>
public sealed partial class ShelfTab(string? genre) : ObservableObject
{
    public string? Genre { get; } = genre;
    public string Name => Genre ?? "전체";
    public override string ToString() => Name;
    [ObservableProperty] public partial int Count { get; set; }
    /// <summary>끌고 있는 책을 놓을 수 있는 탭으로 가리키고 있는지 여부(R92).</summary>
    [ObservableProperty] public partial bool IsDropTarget { get; set; }
    public string Search { get; set; } = "";
    public string Folder { get; set; } = "";
}

/// <summary>책장의 한 칸. 제목이 있으면 선반 이름, 아니면 책이 꽂힌 선반이다.</summary>
public sealed record ShelfRow(string Header, int Count, IReadOnlyList<ShelfCell> Cells)
{
    public override string ToString() => Header;
}

/// <summary>책장에 꽂힌 책 한 권. 표지는 화면에 보일 때만 읽는다.</summary>
public sealed partial class ShelfCell(ShelfBook book) : ObservableObject
{
    private static readonly SemaphoreSlim Loading = new(3);
    private CancellationTokenSource? _load;
    private bool _isChecked;

    public ShelfBook Book { get; } = book;
    public string Title => Book.Title;
    public string Authors => Book.Main.Authors;
    /// <summary>표지에 붙이는 형식 표시. 같은 책을 여러 형식으로 갖고 있으면 모두 적는다(R84).</summary>
    public IReadOnlyList<string> Formats { get; } = [.. book.Files.Select(x => x.Format).Distinct()];
    /// <summary>시리즈에 속한 책의 표지에 붙이는 말(R91). 단권이면 비어 있다.</summary>
    public string SeriesBadge => Book.Series.Length > 0 ? "Series" : "";
    public IReadOnlyList<string> Badges => Book.Series.Length > 0 ? [.. Formats, SeriesBadge] : Formats;
    public override string ToString() => Title;
    public string Tip => string.Join(Environment.NewLine, new[] { Title, Authors, Book.Series, Book.Formats }.Where(x => x.Length > 0));
    /// <summary>표지가 없는 책을 구분하는 색. 같은 책은 늘 같은 색이다.</summary>
    public string Tone => (Title.Sum(x => x) % 3) switch { 0 => "Source", 1 => "Target", _ => "Series" };
    [ObservableProperty] public partial ImageSource? Cover { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public bool IsVisible { get; private set; }

    public async Task ShowAsync()
    {
        IsVisible = true;
        if (_isChecked || _load is not null) return;
        var load = _load = new CancellationTokenSource();
        try
        {
            await Task.Delay(120, load.Token); // 빠르게 지나가는 책은 읽지 않는다.
            await Loading.WaitAsync(load.Token);
            try
            {
                Cover = await ReadAsync(Book, CoverImage.Small, load.Token);
                _isChecked = true;
            }
            finally { Loading.Release(); }
        }
        catch (OperationCanceledException) { }
        if (_load == load) _load = null;
    }

    public void Hide()
    {
        IsVisible = false;
        _load?.Cancel();
        _load = null;
    }

    public void Forget()
    {
        Cover = null;
        _isChecked = false;
    }

    /// <summary>표지가 있는 첫 파일의 표지. 클라우드에만 있는 파일은 내려받지 않도록 열지 않는다.</summary>
    public static async Task<ImageSource?> ReadAsync(ShelfBook book, int width, CancellationToken ct)
    {
        foreach (var file in book.Files.Select(x => x.File))
        {
            try
            {
                if (await Task.Run(() => IsReadable(file), ct) && await CoverImage.LoadAsync(file, ct, width) is { } image) return image;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static bool IsReadable(ScannedBook book) => new FileInfo(book.FullPath) is { Exists: true } file && !BookScanner.IsCloudOnly(file.Attributes);
}
