using System.IO;
using System.Windows.Media;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Reading;
using BookShelfSorter.Core.Scanning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>독서대의 읽는 중 목록과 이력에 보이는 책(R101, R102).</summary>
public sealed partial class ReadingCard(ReadingBook book) : ObservableObject
{
    private static readonly SemaphoreSlim Loading = new(2);
    private bool _isAsked;

    public ReadingBook Book { get; } = book;
    public string Title => Book.Title;
    public string Authors => Book.Authors;
    public string Format { get; } = Path.GetExtension(book.Path).TrimStart('.').ToUpperInvariant();
    /// <summary>파일이 있는지 여부. 지웠거나 드라이브를 뺀 책은 열 수 없다.</summary>
    public bool Exists { get; } = File.Exists(book.Path);
    public double Percent => Math.Round(Book.Progress * 100);
    public string PercentText => $"{Percent:0}%";
    public string StateText => !Exists ? "파일 없음" : Book.IsReading ? "읽는 중" : "다 읽음";
    /// <summary>상태의 색(R107). `Pill`의 Tag로 쓴다.</summary>
    public string StateTone => !Exists ? "Caution" : Book.IsReading ? "Source" : "Target";
    public string LastText => $"{Describe(Book.Last)} 읽음";
    public string TimeText => FormatTime(Book.Time);
    public DateTime? Finished => Book.Finished;
    public string Tone => (Title.Sum(x => x) % 3) switch { 0 => "Source", 1 => "Target", _ => "Series" };
    public string Tip => string.Join(Environment.NewLine, new[] { Title, Authors, Exists ? Book.Path : $"파일을 찾을 수 없습니다. {Book.Path}" }.Where(x => x.Length > 0));
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => $"{Title} {PercentText} {StateText}";

    [ObservableProperty] public partial ImageSource? Cover { get; set; }

    /// <summary>표지는 화면에 보일 때 한 번만 읽는다. 클라우드에만 있는 파일은 내려받지 않도록 열지 않는다.</summary>
    public async Task ShowAsync(CancellationToken ct)
    {
        if (_isAsked || !Exists) return;
        _isAsked = true;
        try
        {
            await Loading.WaitAsync(ct);
            try
            {
                var file = new FileInfo(Book.Path);
                if (BookScanner.IsCloudOnly(file.Attributes)) return;
                Cover = await CoverImage.LoadAsync(new ScannedBook
                {
                    FullPath = file.FullName, Extension = file.Extension.ToLowerInvariant(), Size = file.Length, LastWriteTimeUtc = file.LastWriteTimeUtc, Status = BookStatus.Ready,
                }, ct, CoverImage.Small);
            }
            finally { Loading.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) { }
    }

    public static string Describe(DateTime time)
    {
        var days = (DateTime.Today - time.Date).Days;
        return days switch { 0 => $"오늘 {time:HH:mm}", 1 => $"어제 {time:HH:mm}", < 7 and > 1 => $"{days}일 전", _ => $"{time:yyyy-MM-dd}" };
    }

    public static string FormatTime(TimeSpan time) => time.TotalMinutes < 1 ? "1분 미만" : time.TotalHours < 1 ? $"{time.Minutes}분" : $"{(int)time.TotalHours}시간 {time.Minutes}분";
}

/// <summary>고른 책의 날짜별 기록 한 줄.</summary>
public sealed record ReadingDayRow(string Day, string Time, string Range);

/// <summary>독서대의 목차 한 줄.</summary>
public sealed partial class HeadingRow(int index, ReadHeading heading, bool canOpen) : ObservableObject
{
    public int Index { get; } = index;
    public string Title { get; } = heading.Title;
    public System.Windows.Thickness Indent { get; } = new(Math.Min(heading.Level, 5) * 14, 0, 0, 0);
    public bool CanOpen { get; } = canOpen;
    public override string ToString() => Title;
    [ObservableProperty] public partial bool IsCurrent { get; set; }
}

/// <summary>책갈피나 형광펜, 펜으로 쓴 메모 한 줄.</summary>
/// <param name="Inks">가까이 쓴 획. 펜으로 쓴 메모가 아니면 비어 있다.</param>
public sealed record MarkRow(ReadingMark Mark, string Heading, IReadOnlyList<ReadingInk> Inks)
{
    public static MarkRow Of(IReadOnlyList<ReadingInk> inks, string heading) =>
        new(new ReadingMark(0, MarkKind.Highlight, inks[0].Chapter, inks[0].First, inks[0].First, inks[0].Progress, inks[0].Text, "", inks[0].Color, inks[0].Saved), heading, inks);

    public bool IsInk => Inks.Count > 0;
    public string KindName => IsInk ? "펜 " : IsBookmark ? "책갈피 " : "형광펜 ";
    /// <summary>목록에 보이는 색.</summary>
    public string Tone => (IsInk ? PenColor.Inks : PenColor.Highlights).FirstOrDefault(x => x.Key == Mark.Color)?.Tone ?? "#D9534F";
    public bool IsBookmark => Mark.Kind == MarkKind.Bookmark;
    public string Text => Mark.Text.Length > 0 ? Mark.Text : IsInk ? "쪽에 쓴 메모" : "그림이 있는 쪽";
    public string Memo => Mark.Memo;
    public string Place => $"{Mark.Progress * 100:0}%{(Heading.Length > 0 ? $" · {Heading}" : "")}";
    public override string ToString() => $"{KindName}{Text}";
}

/// <summary>찾은 곳 한 줄.</summary>
public sealed record HitRow(int Chapter, int First, int Last, string Before, string Text, string After, string Place)
{
    public override string ToString() => $"{Before}{Text}{After}";
}
