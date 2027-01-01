using System.IO;
using System.Windows.Media;
using BookShelfSorter.Core.Classification;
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
    /// <summary>탭 색의 이름(R105). 장르 이름으로 정하므로 순서를 바꾸거나 다른 폴더를 열어도 같은 색이다.</summary>
    public string Tone { get; } = "Genre" + ToneOf(genre);

    private static string ToneOf(string? genre)
    {
        if (genre is null or GenreCatalog.Unclassified) return "None";
        var index = GenreCatalog.Default.ToList().FindIndex(x => x.Name == genre);
        return $"{(index >= 0 ? index : genre.Sum(x => x)) % ToneCount}";
    }

    private const int ToneCount = 14;
    [ObservableProperty] public partial int Count { get; set; }
    /// <summary>끌고 있는 책을 놓을 수 있는 탭으로 가리키고 있는지 여부(R92).</summary>
    [ObservableProperty] public partial bool IsDropTarget { get; set; }
    public string Search { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>펼쳐 보고 있는 시리즈(R94). 없으면 null.</summary>
    public SeriesKey? Series { get; set; }
}

/// <summary>분류 하나의 선반. 이름표와 그 아래의 모든 줄이 함께 쓴다.</summary>
public sealed partial class ShelfSection(string genre, string subGenre) : ObservableObject
{
    public string Genre { get; } = genre;
    public string SubGenre { get; } = subGenre;
    public string Name => SubGenre.Length == 0 ? Genre : $"{Genre} › {SubGenre}";
    /// <summary>끌고 있는 책을 놓을 수 있는 선반으로 가리키고 있는지 여부(R92).</summary>
    [ObservableProperty] public partial bool IsDropTarget { get; set; }
}

/// <summary>책장의 한 줄. 제목이 있으면 선반 이름, 아니면 책이 꽂힌 선반이다.</summary>
public sealed record ShelfRow(string Header, int Count, IReadOnlyList<ShelfCell> Cells, ShelfSection Section)
{
    public override string ToString() => Header;
}

/// <summary>책장에 꽂힌 책 한 권, 또는 한 칸에 모은 시리즈(R94). 표지는 화면에 보일 때만 읽는다.</summary>
/// <param name="volumes">이 칸에 든 책. 시리즈이면 모든 권이다.</param>
public sealed partial class ShelfCell(IReadOnlyList<ShelfBook> volumes) : ObservableObject
{
    private const int MaxCoverVolumes = 3;
    private static readonly SemaphoreSlim Loading = new(3);
    /// <summary>책장에 꽂은 표지를 읽는 너비. 표지를 크게 보면 흐려지지 않게 함께 키운다(R111).</summary>
    public static int CoverWidth { get; set; } = CoverImage.Small;
    private CancellationTokenSource? _load;
    private bool _isChecked;

    public IReadOnlyList<ShelfBook> Volumes { get; } = volumes;
    public bool IsSeries => Volumes.Count > 1;
    /// <summary>책. 시리즈이면 첫 권이다.</summary>
    public ShelfBook Book => Volumes[0];
    public string Title => IsSeries ? Book.Series : Book.Title;
    public string CountText => IsSeries ? $"{Volumes.Count:N0}권" : "";
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public string Label => IsSeries ? $"{Title} 시리즈 {CountText}" : Title;
    public string Hint => IsSeries ? "누르면 모든 권을 봅니다" : Book.Format;
    public long Size => Volumes.Sum(x => x.Size);
    public string Authors => Book.Main.Authors;
    /// <summary>표지에 붙이는 형식 표시(R84). 책은 하나이고, 모아 둔 시리즈는 든 책의 형식을 모두 적는다(R95).</summary>
    public IReadOnlyList<string> Formats { get; } = [.. volumes.Select(x => x.Format).Distinct()];
    /// <summary>시리즈에 속한 책의 표지에 붙이는 말(R91). 단권이면 비어 있다.</summary>
    public string SeriesBadge => Book.Series.Length > 0 ? "Series" : "";
    public IReadOnlyList<string> Badges => Book.Series.Length > 0 ? [.. Formats, SeriesBadge] : Formats;
    public override string ToString() => Label;
    public string Tip => string.Join(Environment.NewLine, (IsSeries ? [Label, Authors, "누르면 모든 권을 봅니다. Ctrl을 누르고 누르면 시리즈 전체를 고릅니다."] : new[] { Title, Authors, Book.Series, Book.Format }).Where(x => x.Length > 0));
    /// <summary>표지가 없는 책을 구분하는 색. 같은 책은 늘 같은 색이다.</summary>
    public string Tone => (Title.Sum(x => x) % 3) switch { 0 => "Source", 1 => "Target", _ => "Series" };
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CoverStretch))] public partial ImageSource? Cover { get; set; }
    /// <summary>표지 틀의 너비와 높이. 모든 책이 같다(R114).</summary>
    public const double FrameWidth = 108, FrameHeight = 150;
    private const double MaxCrop = 0.2;
    /// <summary>비율이 틀과 비슷하면 가장자리를 조금 잘라 채우고, 많이 다르면 그림을 모두 보여준다.</summary>
    public Stretch CoverStretch => Cover is { Width: > 0, Height: > 0 } x && x.Width / x.Height / (FrameWidth / FrameHeight) is var ratio && 1 - Math.Min(ratio, 1 / ratio) > MaxCrop ? Stretch.Uniform : Stretch.UniformToFill;
    /// <summary>읽은 정도(R114).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReadingTip))] public partial ShelfReading Reading { get; set; } = ShelfReading.None;
    public string ReadingTip => !Reading.IsStarted ? "읽은 적 없음" : IsSeries && Reading.Volumes > 1 ? $"{Reading.Volumes:N0}권 중 {Reading.Finished:N0}권 다 읽음 · 전체의 {Reading.Progress * 100:0}%" : Reading.IsFinished ? "다 읽음" : $"{Reading.Text} 읽음";
    /// <summary>표지를 읽은 파일. 표지를 돌릴 때 이 파일로 기억한다(R109).</summary>
    public ScannedBook? CoverFile { get; private set; }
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
                Cover = await ReadAsync(CoverWidth, load.Token);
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

    /// <summary>돌리거나 지정한 표지로 바꾼다. 보이지 않는 책은 다음에 보일 때 읽는다.</summary>
    public async Task RefreshAsync()
    {
        if (!IsVisible) Forget();
        else
        {
            await Loading.WaitAsync();
            try { Cover = await ReadAsync(CoverWidth, CancellationToken.None); }
            finally { Loading.Release(); }
        }
    }

    public void Forget()
    {
        Cover = null;
        _isChecked = false;
    }

    /// <summary>표지가 있는 첫 파일의 표지. 시리즈이면 앞 권부터 몇 권만 본다. 클라우드에만 있는 파일은 내려받지 않도록 열지 않는다.</summary>
    public async Task<ImageSource?> ReadAsync(int width, CancellationToken ct)
    {
        foreach (var file in Volumes.Take(MaxCoverVolumes).SelectMany(x => x.Files).Select(x => x.File))
        {
            try
            {
                if (await Task.Run(() => IsReadable(file), ct) && await CoverImage.LoadAsync(file, ct, width) is { } image)
                {
                    CoverFile = file;
                    return image;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        CoverFile = null;
        return null;
    }

    private static bool IsReadable(ScannedBook book) => new FileInfo(book.FullPath) is { Exists: true } file && !BookScanner.IsCloudOnly(file.Attributes);
}
