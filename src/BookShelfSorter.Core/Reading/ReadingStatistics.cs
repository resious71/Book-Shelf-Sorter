namespace BookShelfSorter.Core.Reading;

/// <summary>통계를 볼 기간. 오늘을 넣어 센다.</summary>
public enum ReadingRange { Week, Month, Year, All }

/// <summary>차트 막대 하나.</summary>
/// <param name="Start">막대가 뜻하는 날, 달의 첫날, 해의 첫날.</param>
public readonly record struct ReadingBar(DateTime Start, TimeSpan Time);

/// <summary>많이 읽은 순서의 한 줄.</summary>
public sealed record ReadingRank(string Name, TimeSpan Time, int Books);

/// <summary>읽는 중인 책을 끝낼 때까지 남은 시간의 어림.</summary>
public sealed record ReadingForecast(ReadingBook Book, TimeSpan Left);

public enum BarUnit { Day, Month, Year }

/// <summary>독서대에 저장한 기록으로 낸 통계(R108). 파일은 읽지 않는다.</summary>
public sealed class ReadingStatistics
{
    public const int CalendarWeeks = 26, FinishedMonths = 12;
    /// <summary>어림에 필요한 만큼 읽었는지 가르는 값. 조금 읽은 책은 빠르기를 알 수 없다.</summary>
    private const double MinGain = 0.05;
    private static readonly TimeSpan MinTime = TimeSpan.FromMinutes(10);

    public bool IsEmpty { get; private init; }
    public TimeSpan Time { get; private init; }
    /// <summary>바로 앞의 같은 길이 기간에 읽은 시간. 전체를 볼 때는 null.</summary>
    public TimeSpan? Before { get; private init; }
    public int Days { get; private init; }
    public TimeSpan Average => Days == 0 ? TimeSpan.Zero : Time / Days;
    public ReadingBar? Best { get; private init; }
    public int Books { get; private init; }
    public int Finished { get; private init; }
    /// <summary>다 읽은 책이 시작한 날부터 며칠 걸렸는지의 평균. 하루에 다 읽으면 1이다.</summary>
    public double? DaysToFinish { get; private init; }
    public int Bookmarks { get; private init; }
    public int Highlights { get; private init; }
    public int Memos { get; private init; }
    /// <summary>오늘이나 어제까지 이어서 읽은 날. 오늘 아직 읽지 않았어도 끊긴 것은 아니다.</summary>
    public int Streak { get; private init; }
    public int LongestStreak { get; private init; }
    public BarUnit Unit { get; private init; }
    public IReadOnlyList<ReadingBar> Timeline { get; private init; } = [];
    /// <summary>월요일부터 일요일까지.</summary>
    public IReadOnlyList<TimeSpan> Weekdays { get; private init; } = [];
    /// <summary>최근 26주. 첫날은 월요일이고 오늘에서 끝난다.</summary>
    public IReadOnlyList<ReadingBar> Calendar { get; private init; } = [];
    public IReadOnlyList<(DateTime Month, int Books)> FinishedByMonth { get; private init; } = [];
    public IReadOnlyList<ReadingRank> ByBook { get; private init; } = [];
    public IReadOnlyList<ReadingRank> ByGenre { get; private init; } = [];
    public IReadOnlyList<ReadingRank> ByAuthor { get; private init; } = [];
    public IReadOnlyList<ReadingRank> ByFormat { get; private init; } = [];
    public IReadOnlyList<ReadingForecast> Forecasts { get; private init; } = [];

    /// <param name="genreOf">책의 장르. 책장에 있는 폴더로 정한다.</param>
    public static ReadingStatistics Build(ReadingLog log, ReadingRange range, DateTime today, Func<ReadingBook, string> genreOf)
    {
        today = today.Date;
        var month = new DateTime(today.Year, today.Month, 1);
        var all = log.Books.SelectMany(x => log.Days[x.Id].Where(y => y.Time > TimeSpan.Zero && y.Day <= today).Select(y => (Book: x, y.Day, y.Time))).ToList();
        var byDay = all.GroupBy(x => x.Day).ToDictionary(x => x.Key, x => Sum(x.Select(y => y.Time)));
        var first = byDay.Count > 0 ? byDay.Keys.Min() : today;
        var (from, before) = range switch
        {
            ReadingRange.Week => (today.AddDays(-6), today.AddDays(-13)),
            ReadingRange.Month => (today.AddDays(-29), today.AddDays(-59)),
            ReadingRange.Year => (month.AddMonths(-11), month.AddMonths(-23)),
            _ => (DateTime.MinValue, (DateTime?)null),
        };
        var read = all.Where(x => x.Day >= from).ToList();
        var days = byDay.Where(x => x.Key >= from).ToList();
        var finished = log.Books.Where(x => x.Finished is { } day && day.Date >= from && day.Date <= today).ToList();
        var marks = log.Marks.Where(x => x.Saved.Date >= from).ToList();
        var unit = range switch { ReadingRange.Week or ReadingRange.Month => BarUnit.Day, ReadingRange.Year => BarUnit.Month, _ => first >= month.AddMonths(-23) ? BarUnit.Month : BarUnit.Year };
        var (streak, longest) = CountStreaks(byDay.Keys, today);
        var calendar = today.AddDays(-Weekday(today) - 7 * (CalendarWeeks - 1));

        return new ReadingStatistics
        {
            IsEmpty = byDay.Count == 0 && !log.Books.Any(x => x.Finished is not null),
            Time = Sum(read.Select(x => x.Time)),
            Before = before is { } start ? Sum(byDay.Where(x => x.Key >= start && x.Key < from).Select(x => x.Value)) : null,
            Days = days.Count,
            Best = days.Count == 0 ? null : days.OrderByDescending(x => x.Value).ThenByDescending(x => x.Key).Select(x => new ReadingBar(x.Key, x.Value)).First(),
            Books = read.Select(x => x.Book.Id).Distinct().Count(),
            Finished = finished.Count,
            DaysToFinish = finished.Count == 0 ? null : finished.Average(x => Math.Max(0, (x.Finished!.Value.Date - x.Started.Date).Days) + 1),
            Bookmarks = marks.Count(x => x.Kind == MarkKind.Bookmark), Highlights = marks.Count(x => x.Kind == MarkKind.Highlight), Memos = marks.Count(x => x.HasMemo),
            Streak = streak, LongestStreak = longest,
            Unit = unit,
            Timeline = MakeTimeline(byDay, unit, range == ReadingRange.All ? first : from, today),
            Weekdays = [.. Enumerable.Range(0, 7).Select(x => Sum(days.Where(y => Weekday(y.Key) == x).Select(y => y.Value)))],
            Calendar = [.. Enumerable.Range(0, (today - calendar).Days + 1).Select(x => new ReadingBar(calendar.AddDays(x), byDay.GetValueOrDefault(calendar.AddDays(x))))],
            FinishedByMonth = [.. Enumerable.Range(1 - FinishedMonths, FinishedMonths).Select(month.AddMonths).Select(x => (x, log.Books.Count(y => y.Finished is { } day && day >= x && day < x.AddMonths(1))))],
            ByBook = [.. read.GroupBy(x => x.Book.Id).Select(x => new ReadingRank(x.First().Book.Title, Sum(x.Select(y => y.Time)), 1)).OrderByDescending(x => x.Time).ThenBy(x => x.Name, StringComparer.CurrentCulture)],
            ByGenre = Rank(read, genreOf),
            ByAuthor = Rank(read, x => x.Authors.Trim() is { Length: > 0 } name ? name : "저자 모름"),
            ByFormat = Rank(read, x => Path.GetExtension(x.Path).TrimStart('.').ToUpperInvariant()),
            Forecasts = [.. log.Books.Where(x => x.IsReading && x.Progress < 1).Select(x => (Book: x, Left: Estimate(x, log.Days[x.Id]))).Where(x => x.Left is not null).Select(x => new ReadingForecast(x.Book, x.Left!.Value)).OrderBy(x => x.Left)],
        };
    }

    /// <summary>책장 폴더 아래의 첫 폴더가 장르다. 책장에 없는 책은 null.</summary>
    public static string? GenreIn(string path, IEnumerable<string> shelves, IEnumerable<string> genres)
    {
        foreach (var shelf in shelves.Where(x => x.Length > 0))
        {
            var root = shelf.TrimEnd('\\', '/') + '\\';
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || path.IndexOf('\\', root.Length) is not (> 0 and var end)) continue;
            var name = path[root.Length..end];
            if (genres.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } genre) return genre;
        }
        return null;
    }

    /// <summary>날마다 앞으로 나아간 양으로 빠르기를 잰다. 처음부터 다시 읽은 책도 맞게 나온다.</summary>
    private static TimeSpan? Estimate(ReadingBook book, IEnumerable<ReadingDay> days)
    {
        var forward = days.Where(x => x.To > x.From && x.Time > TimeSpan.Zero).ToList();
        var (gain, time) = (forward.Sum(x => x.To - x.From), Sum(forward.Select(x => x.Time)));
        return gain < MinGain || time < MinTime ? null : time / gain * (1 - book.Progress);
    }

    private static IReadOnlyList<ReadingRank> Rank(IEnumerable<(ReadingBook Book, DateTime Day, TimeSpan Time)> read, Func<ReadingBook, string> nameOf) =>
        [.. read.GroupBy(x => nameOf(x.Book)).Select(x => new ReadingRank(x.Key, Sum(x.Select(y => y.Time)), x.Select(y => y.Book.Id).Distinct().Count()))
            .OrderByDescending(x => x.Time).ThenBy(x => x.Name, StringComparer.CurrentCulture)];

    private static IReadOnlyList<ReadingBar> MakeTimeline(Dictionary<DateTime, TimeSpan> byDay, BarUnit unit, DateTime from, DateTime today)
    {
        DateTime StartOf(DateTime day) => unit switch { BarUnit.Day => day, BarUnit.Month => new DateTime(day.Year, day.Month, 1), _ => new DateTime(day.Year, 1, 1) };
        var sums = byDay.GroupBy(x => StartOf(x.Key)).ToDictionary(x => x.Key, x => Sum(x.Select(y => y.Value)));
        var bars = new List<ReadingBar>();
        for (var x = StartOf(from); x <= today; x = unit switch { BarUnit.Day => x.AddDays(1), BarUnit.Month => x.AddMonths(1), _ => x.AddYears(1) }) bars.Add(new ReadingBar(x, sums.GetValueOrDefault(x)));
        return bars;
    }

    private static (int Now, int Longest) CountStreaks(IEnumerable<DateTime> days, DateTime today)
    {
        var (run, longest, last) = (0, 0, DateTime.MinValue);
        foreach (var day in days.Order())
        {
            run = day == last.AddDays(1) ? run + 1 : 1;
            longest = Math.Max(longest, run);
            last = day;
        }
        return (last >= today.AddDays(-1) ? run : 0, longest);
    }

    /// <summary>월요일이 0이다.</summary>
    private static int Weekday(DateTime day) => ((int)day.DayOfWeek + 6) % 7;

    private static TimeSpan Sum(IEnumerable<TimeSpan> times) => new(times.Sum(x => x.Ticks));
}
