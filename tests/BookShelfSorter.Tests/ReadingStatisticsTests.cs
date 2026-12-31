using BookShelfSorter.Core.Reading;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Tests;

/// <summary>독서 통계(R108). 2026-12-31은 목요일이다.</summary>
public sealed class ReadingStatisticsTests
{
    private static readonly DateTime Today = new(2026, 12, 31);
    private readonly List<ReadingBook> _books = [];
    private readonly List<(long Book, ReadingDay Day)> _days = [];
    private readonly List<LoggedMark> _marks = [];

    /// <param name="days">며칠 전에 몇 분 동안 어디서 어디까지 읽었는지.</param>
    private void Add(string title, string path, string authors, double progress, int started, int? finished, params (int Ago, int Minutes, double From, double To)[] days)
    {
        var id = _books.Count + 1;
        _books.Add(new ReadingBook(id, path, 1, title, authors, "", progress, Today.AddDays(-started).AddHours(9), Today, finished is { } x ? Today.AddDays(-x).AddHours(23) : null, finished is null, null, default));
        _days.AddRange(days.Select(y => ((long)id, new ReadingDay(Today.AddDays(-y.Ago), TimeSpan.FromMinutes(y.Minutes), y.From, y.To))));
    }

    private ReadingStatistics Build(ReadingRange range, DateTime? today = null) =>
        ReadingStatistics.Build(new ReadingLog(_books, _days.ToLookup(x => x.Book, x => x.Day), _marks), range, today ?? Today.AddHours(15), x => ReadingStatistics.GenreIn(x.Path, [@"C:\책"], ["소설", "역사"]) ?? "책장 밖");

    private static TimeSpan Minutes(int x) => TimeSpan.FromMinutes(x);

    [Fact]
    public void Numbers_count_only_the_range()
    {
        Add("가", @"C:\책\소설\판타지\가.epub", "김", 0.5, 8, null, (0, 30, 0.3, 0.5), (6, 10, 0.2, 0.3), (7, 100, 0, 0.2));
        Add("나", @"C:\책\역사\나.pdf", "", 1, 5, 3, (3, 20, 0, 1), (0, 20, 1, 1));
        Add("다", @"D:\다.epub", "김", 1, 40, 35, (35, 60, 0, 1));
        _marks.AddRange([new(MarkKind.Bookmark, false, Today.AddDays(-1)), new(MarkKind.Highlight, true, Today.AddHours(20)), new(MarkKind.Highlight, false, Today.AddDays(-50))]);

        var week = Build(ReadingRange.Week);
        Assert.Equal((Minutes(80), Minutes(100), 3, 2, 1), (week.Time, week.Before, week.Days, week.Books, week.Finished));
        Assert.Equal(TimeSpan.FromMinutes(80) / 3, week.Average);
        Assert.Equal(new ReadingBar(Today, Minutes(50)), week.Best);
        Assert.Equal(3, week.DaysToFinish);
        Assert.Equal((1, 1, 1), (week.Bookmarks, week.Highlights, week.Memos));
        Assert.Equal([new("가", Minutes(40), 1), new("나", Minutes(40), 1)], week.ByBook);
        Assert.Equal([new("김", Minutes(40), 1), new("저자 모름", Minutes(40), 1)], week.ByAuthor);
        Assert.Equal([20, 0, 0, 50, 10, 0, 0], week.Weekdays.Select(x => (int)x.TotalMinutes));

        var all = Build(ReadingRange.All);
        Assert.Null(all.Before);
        Assert.Equal((Minutes(240), 3, 2), (all.Time, all.Books, all.Finished));
        Assert.Equal([new("소설", Minutes(140), 1), new("책장 밖", Minutes(60), 1), new("역사", Minutes(40), 1)], all.ByGenre);
        Assert.Equal([new("EPUB", Minutes(200), 2), new("PDF", Minutes(40), 1)], all.ByFormat);
        Assert.Equal(new("김", Minutes(200), 2), all.ByAuthor[0]);
        Assert.Equal((1, 2), (all.Bookmarks, all.Highlights));
    }

    [Fact]
    public void Timeline_has_every_day_or_month_even_without_reading()
    {
        Add("가", "가.epub", "", 0.5, 400, null, (0, 5, 0, 0.1), (31, 7, 0.1, 0.2), (400, 9, 0, 0.1));
        Assert.Equal((7, 30, 12), (Build(ReadingRange.Week).Timeline.Count, Build(ReadingRange.Month).Timeline.Count, Build(ReadingRange.Year).Timeline.Count));
        var year = Build(ReadingRange.Year);
        Assert.Equal((new DateTime(2026, 1, 1), BarUnit.Month), (year.Timeline[0].Start, year.Unit));
        Assert.Equal([new(new DateTime(2026, 11, 1), Minutes(7)), new(new DateTime(2026, 12, 1), Minutes(5))], year.Timeline.TakeLast(2));
        Assert.Equal(Minutes(9), year.Before);
        Assert.Equal((new DateTime(2025, 11, 1), 14), (Build(ReadingRange.All).Timeline[0].Start, Build(ReadingRange.All).Timeline.Count));

        Add("나", "나.epub", "", 0.5, 1500, null, (1500, 9, 0, 0.1));
        var all = Build(ReadingRange.All);
        Assert.Equal((BarUnit.Year, new DateTime(2022, 1, 1), 5), (all.Unit, all.Timeline[0].Start, all.Timeline.Count));
        Assert.Equal(all.Time, new TimeSpan(all.Timeline.Sum(x => x.Time.Ticks)));
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2, 5, 6, 7, 8 }, 3, 4)]
    [InlineData(new[] { 1, 2 }, 2, 2)] // 오늘 아직 읽지 않았다.
    [InlineData(new[] { 2, 3, 4 }, 0, 3)]
    [InlineData(new int[0], 0, 0)]
    public void Streaks_survive_until_a_day_is_missed(int[] ago, int now, int longest)
    {
        Add("가", "가.epub", "", 0.5, 9, null, [.. ago.Select(x => (x, 5, 0d, 0d))]);
        var result = Build(ReadingRange.Week);
        Assert.Equal((now, longest), (result.Streak, result.LongestStreak));
    }

    [Fact]
    public void Calendar_starts_on_monday_and_ends_today()
    {
        Add("가", "가.epub", "", 1, 9, 0, (3, 5, 0, 0));
        foreach (var today in Enumerable.Range(0, 7).Select(x => Today.AddDays(x)))
        {
            var calendar = Build(ReadingRange.Week, today).Calendar;
            Assert.Equal((DayOfWeek.Monday, today), (calendar[0].Start.DayOfWeek, calendar[^1].Start));
            Assert.InRange(calendar.Count, 7 * 25 + 1, 7 * 26);
            Assert.Equal(Minutes(5), Assert.Single(calendar, x => x.Time > TimeSpan.Zero).Time);
        }
        var months = Build(ReadingRange.Week).FinishedByMonth;
        Assert.Equal((12, new DateTime(2026, 1, 1), 1), (months.Count, months[0].Month, months[^1].Books));
        Assert.Equal(1, months.Sum(x => x.Books));
    }

    [Fact]
    public void Time_left_needs_enough_reading_and_ignores_going_back()
    {
        Add("반", "a.epub", "", 0.5, 9, null, (2, 60, 0, 0.5), (1, 30, 0.5, 0.2));
        Add("다시", "b.epub", "", 0.25, 9, null, (3, 100, 0, 1), (1, 25, 0, 0.25)); // 다 읽고 처음부터
        Add("조금", "c.epub", "", 0.02, 9, null, (1, 60, 0, 0.02));
        Add("잠깐", "d.epub", "", 0.5, 9, null, (1, 3, 0, 0.5));
        Add("끝", "e.epub", "", 1, 9, 1, (1, 60, 0, 1));
        Assert.Equal([("반", 60), ("다시", 75)], Build(ReadingRange.Week).Forecasts.Select(x => (x.Book.Title, (int)Math.Round(x.Left.TotalMinutes))));
    }

    [Theory]
    [InlineData(@"c:\책\소설\가.epub", "소설")]
    [InlineData(@"C:\책\가.epub", null)]
    [InlineData(@"C:\책장\소설\가.epub", null)]
    [InlineData(@"C:\책\내 폴더\가.epub", null)]
    [InlineData(@"E:\둘\역사\한국사\가.epub", "역사")]
    public void Genre_comes_from_the_shelf_folder(string path, string? genre) => Assert.Equal(genre, ReadingStatistics.GenreIn(path, ["", @"C:\책\", @"E:\둘"], ["소설", "역사"]));

    [Fact]
    public void Store_gives_every_record_and_forgets_removed_books()
    {
        using var temp = new TempFolder();
        var store = new ReadingStore(temp.At("data"));
        Assert.True(ReadingStatistics.Build(store.Log(), ReadingRange.All, Today, _ => "").IsEmpty);
        Assert.False(Directory.Exists(temp.At("data")));

        var (a, b) = (store.Open(temp.Write("a.txt", [1]), "가", ""), store.Open(temp.Write("b.txt", [1, 2]), "나", ""));
        store.AddTime(a.Id, Minutes(10), 0, 0.2, Today);
        store.AddTime(b.Id, Minutes(5), 0, 0.1, Today.AddDays(-1));
        store.AddMark(a.Id, new ReadingMark(0, MarkKind.Highlight, 0, 1, 2, 0.1, "글", "메모", "blue", default));
        var log = store.Log();
        Assert.Equal((2, 1), (log.Books.Count, log.Marks.Count));
        Assert.True(log.Marks[0].HasMemo);
        Assert.Equal(Minutes(15), ReadingStatistics.Build(log, ReadingRange.All, Today, _ => "").Time);
        store.Remove([a.Id]);
        Assert.Equal(Minutes(5), ReadingStatistics.Build(store.Log(), ReadingRange.All, Today, _ => "").Time);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void Goal_counts_all_books_of_the_day_and_the_calendar_year()
    {
        Add("가", @"C:\책\가.epub", "", 0.5, 40, null, (0, 12, 0, 0.1), (1, 30, 0.1, 0.3), (2, 29, 0.3, 0.4), (31, 60, 0.4, 0.5)); // 31일 전은 지난달이다.
        Add("나", @"C:\책\나.epub", "", 1, 9, 0, (0, 8, 0, 1), (2, 1, 0, 0));
        Add("다", @"C:\책\다.epub", "", 1, 400, 364); // 1월 1일
        Add("라", @"C:\책\라.epub", "", 1, 400, 365); // 지난해 12월 31일
        var log = new ReadingLog(_books, _days.ToLookup(x => x.Book, x => x.Day), _marks);

        var goal = ReadingGoal.Build(log, 30, 4, Today.AddHours(23.5));
        Assert.Equal((Minutes(20), 2, 2, 4), (goal.Today, goal.DaysMet, goal.Finished, goal.Expected));
        Assert.Equal(2 / 3.0, goal.DayProgress, 6);
        Assert.Equal((0.5, false, false), (goal.YearProgress, goal.IsDayMet, goal.IsYearMet));

        var small = ReadingGoal.Build(log, 20, 1, Today);
        Assert.Equal((true, true, 1.0, 1.0), (small.IsDayMet, small.IsYearMet, small.DayProgress, small.YearProgress));
        var none = ReadingGoal.Build(log, 0, 0, Today);
        Assert.Equal((false, false, 0.0, 0.0, 0), (none.IsDayMet, none.IsYearMet, none.DayProgress, none.YearProgress, none.DaysMet));
        Assert.Equal(12, ReadingGoal.Build(log, 0, 24, new DateTime(2026, 7, 2)).Expected);
        Assert.Equal(0, ReadingGoal.Build(new ReadingLog([], _days.ToLookup(x => x.Book, x => x.Day), []), 30, 12, Today).Finished);
    }
}
