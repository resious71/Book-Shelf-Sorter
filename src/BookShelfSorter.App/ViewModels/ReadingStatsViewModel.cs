using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Reading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>통계 칸 하나. Tone은 파스텔 색의 이름이다.</summary>
public sealed record StatTile(string Name, string Value, string Note, string Tone)
{
    public override string ToString() => $"{Name} {Value} {Note}";
}

/// <summary>세로 막대 하나. Height는 화면의 높이다.</summary>
public sealed record ColumnBar(string Label, string Value, string Tip, double Height);

/// <summary>독서 달력의 하루. Level은 0에서 4까지이고, 아직 오지 않은 날은 -1이다.</summary>
public sealed record CalendarCell(int Level, string Tip);

public sealed record RankRow(string Name, string Time, string Share, double Fraction, string Tip)
{
    public override string ToString() => $"{Name} {Time} {Share}";
}

public sealed record ForecastRow(string Title, string Percent, double Progress, string Left)
{
    public override string ToString() => $"{Title} {Percent} {Left}";
}

public sealed record RangeChoice(string Name, ReadingRange Range);

/// <summary>독서대의 [독서 통계] 탭(R108).</summary>
public sealed partial class ReadingStatsViewModel(MainViewModel main) : ObservableObject
{
    private const double BarHeight = 96;
    private const int MaxRanks = 8;
    private static readonly string[] WeekdayNames = ["월", "화", "수", "목", "금", "토", "일"];
    /// <summary>달력의 색이 바뀌는 시간(분).</summary>
    private static readonly int[] Levels = [15, 30, 60];
    private ReadingLog? _log;
    private ReadingStatistics? _result;

    public IReadOnlyList<RangeChoice> Ranges { get; } = [new("최근 7일", ReadingRange.Week), new("최근 30일", ReadingRange.Month), new("최근 12개월", ReadingRange.Year), new("전체", ReadingRange.All)];
    public IReadOnlyList<RangeChoice> RankKinds { get; } = [new("책", default), new("장르", default), new("저자", default), new("형식", default)];

    [ObservableProperty] public partial RangeChoice? Range { get; set; }
    [ObservableProperty] public partial RangeChoice? RankKind { get; set; }
    [ObservableProperty] public partial bool HasData { get; set; }
    [ObservableProperty] public partial IReadOnlyList<StatTile> Tiles { get; set; } = [];
    [ObservableProperty] public partial string TimelineTitle { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ColumnBar> Timeline { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ColumnBar> Weekdays { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ColumnBar> FinishedByMonth { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> CalendarMonths { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<CalendarCell> Calendar { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<RankRow> Ranks { get; set; } = [];
    [ObservableProperty] public partial string RankNote { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ForecastRow> Forecasts { get; set; } = [];

    public void Show(ReadingLog log)
    {
        _log = log;
        Range ??= Ranges[1];
        RankKind ??= RankKinds[0];
        Update();
    }

    partial void OnRangeChanged(RangeChoice? value) => Update();
    partial void OnRankKindChanged(RangeChoice? value) => ShowRanks();

    private void Update()
    {
        if (_log is null || Range is null) return;
        var settings = main.Settings;
        string[] genres = [.. settings.Genres.Select(x => x.Name), GenreCatalog.Unclassified];
        var x = _result = ReadingStatistics.Build(_log, Range.Range, DateTime.Today, book => ReadingStatistics.GenreIn(book.Path, [settings.ShelfFolder, main.Target], genres) ?? "책장 밖의 책");
        HasData = !x.IsEmpty;
        Tiles =
        [
            new("읽은 시간", Format(x.Time), Compare(x), "Source"),
            new("읽은 날", $"{x.Days:N0}일", x.Best is { } best ? $"가장 많은 날 {best.Start:M'/'d} · {Format(best.Time)}" : "", "Source"),
            new("하루 평균", Format(x.Average), "읽은 날만 셈", "Source"),
            new("이어서 읽은 날", $"{x.Streak:N0}일", $"가장 길었던 때 {x.LongestStreak:N0}일", "Source"),
            new("읽은 책", $"{x.Books:N0}권", "", "Target"),
            new("다 읽은 책", $"{x.Finished:N0}권", "", "Target"),
            new("다 읽는 데 걸린 날", x.DaysToFinish is { } days ? $"{days:0.#}일" : "-", x.DaysToFinish is null ? "다 읽은 책이 없음" : "시작한 날부터의 평균", "Target"),
            new("남긴 표시", $"{x.Bookmarks + x.Highlights:N0}개", $"책갈피 {x.Bookmarks:N0} · 형광펜 {x.Highlights:N0} · 메모 {x.Memos:N0}", "Series"),
        ];
        TimelineTitle = x.Unit switch { BarUnit.Day => "날짜별 읽은 시간", BarUnit.Month => "달별 읽은 시간", _ => "해마다 읽은 시간" };
        Timeline = MakeTimeline(x);
        var longest = x.Weekdays.Max();
        Weekdays = [.. x.Weekdays.Select((time, i) => new ColumnBar(WeekdayNames[i], Short(time), $"{WeekdayNames[i]}요일 {Format(time)}", Scale(time, longest)))];
        var most = Math.Max(1, x.FinishedByMonth.Max(y => y.Books));
        FinishedByMonth = [.. x.FinishedByMonth.Select((y, i) => new ColumnBar(MonthLabel(y.Month, i == 0), y.Books > 0 ? $"{y.Books:N0}권" : "", $"{y.Month:yyyy년 M월} {y.Books:N0}권", y.Books == 0 ? 0 : Math.Max(3, BarHeight * y.Books / most)))];
        ShowCalendar(x);
        Forecasts = [.. x.Forecasts.Take(MaxRanks).Select(y => new ForecastRow(y.Book.Title, $"{y.Book.Progress * 100:0}%", y.Book.Progress, $"약 {Format(y.Left)}"))];
        ShowRanks();
    }

    private static IReadOnlyList<ColumnBar> MakeTimeline(ReadingStatistics x)
    {
        var longest = x.Timeline.Max(y => y.Time);
        var isCrowded = x.Timeline.Count > 14;
        var isMarked = false;
        return [.. x.Timeline.Select((y, i) =>
        {
            // 막대가 많으면 글자가 겹치므로 이름은 띄엄띄엄, 시간은 가장 긴 막대에만 적는다.
            var isLongest = !isMarked && y.Time == longest;
            isMarked |= isLongest;
            var label = x.Unit switch { BarUnit.Day => i == 0 || y.Start.Day == 1 ? $"{y.Start:M'/'d}" : $"{y.Start.Day}", BarUnit.Month => MonthLabel(y.Start, i == 0), _ => $"{y.Start:yyyy}" };
            var tip = x.Unit switch { BarUnit.Day => $"{y.Start:M월 d일 (ddd)}", BarUnit.Month => $"{y.Start:yyyy년 M월}", _ => $"{y.Start:yyyy년}" };
            var hasLabel = !isCrowded || (x.Timeline.Count - 1 - i) % (x.Unit == BarUnit.Day ? 5 : 3) == 0;
            return new ColumnBar(hasLabel ? label : "", !isCrowded || isLongest ? Short(y.Time) : "", $"{tip} {Format(y.Time)}", Scale(y.Time, longest));
        })];
    }

    private void ShowCalendar(ReadingStatistics x)
    {
        // 칸은 왼쪽 위부터 가로로 채우므로, 요일마다 26주를 늘어놓는다.
        var days = x.Calendar;
        Calendar = [.. from weekday in Enumerable.Range(0, 7)
                       from week in Enumerable.Range(0, ReadingStatistics.CalendarWeeks)
                       let i = week * 7 + weekday
                       select i < days.Count ? new CalendarCell(days[i].Time <= TimeSpan.Zero ? 0 : 1 + Levels.Count(y => days[i].Time.TotalMinutes >= y), $"{days[i].Start:yyyy년 M월 d일 (ddd)} {Format(days[i].Time)}") : new CalendarCell(-1, "")];
        var months = Enumerable.Range(0, ReadingStatistics.CalendarWeeks).Select(week => days[week * 7].Start.Month).ToList();
        CalendarMonths = [.. months.Select((month, week) => week > 0 && months[week - 1] != month || week == 0 && months[2] == month ? $"{month}월" : "")];
    }

    private void ShowRanks()
    {
        if (_result is not { } x || RankKind is null) return;
        var ranks = RankKind.Name switch { "장르" => x.ByGenre, "저자" => x.ByAuthor, "형식" => x.ByFormat, _ => x.ByBook };
        var isBook = ranks == x.ByBook;
        Ranks = [.. ranks.Take(MaxRanks).Select(y => new RankRow(y.Name, Format(y.Time), $"{y.Time / x.Time * 100:0}%", y.Time / ranks[0].Time, isBook ? y.Name : $"{y.Name} · {y.Books:N0}권"))];
        RankNote = ranks.Count == 0 ? "이 기간에 읽은 시간이 없습니다." : ranks.Count > MaxRanks ? $"외 {ranks.Count - MaxRanks:N0}개" : "";
    }

    private string Compare(ReadingStatistics x)
    {
        if (x.Before is not { } before) return "";
        var name = Range!.Range switch { ReadingRange.Week => "앞선 7일", ReadingRange.Month => "앞선 30일", _ => "그 전 12개월" };
        var difference = x.Time - before;
        return before == TimeSpan.Zero ? $"{name}에는 기록 없음" : difference.Duration() < TimeSpan.FromMinutes(1) ? $"{name}과 비슷함" : $"{name}보다 {Format(difference.Duration())} {(difference > TimeSpan.Zero ? "많음" : "적음")}";
    }

    private static string MonthLabel(DateTime month, bool isFirst) => isFirst || month.Month == 1 ? $"{month:yy.M}" : $"{month.Month}";
    private static double Scale(TimeSpan time, TimeSpan longest) => time <= TimeSpan.Zero ? 0 : Math.Max(3, BarHeight * (time / longest));
    /// <summary>막대 위에 적는 짧은 시간.</summary>
    private static string Short(TimeSpan time) => time <= TimeSpan.Zero ? "" : time.TotalMinutes < 1 ? "<1분" : time.TotalHours < 1 ? $"{time.Minutes}분" : time.TotalHours < 10 ? $"{time.TotalHours:0.#}시간" : $"{time.TotalHours:N0}시간";
    private static string Format(TimeSpan time) => time <= TimeSpan.Zero ? "0분" : time.TotalHours >= 1 && time.Minutes == 0 ? $"{(int)time.TotalHours:N0}시간" : ReadingCard.FormatTime(time);
}
