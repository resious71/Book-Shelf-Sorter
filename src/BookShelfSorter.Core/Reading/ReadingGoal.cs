namespace BookShelfSorter.Core.Reading;

/// <summary>독서 목표를 얼마나 이루었는지(R113). 목표가 0이면 정하지 않은 것이다.</summary>
/// <param name="Today">오늘 읽은 시간.</param>
/// <param name="DaysMet">이번 달에 하루 목표를 채운 날.</param>
/// <param name="Finished">올해 다 읽은 책.</param>
/// <param name="Expected">한 해 동안 고르게 읽는다면 오늘까지 다 읽었을 권수.</param>
public sealed record ReadingGoal(int Minutes, int Books, TimeSpan Today, int DaysMet, int Finished, int Expected)
{
    public bool IsDayMet => Minutes > 0 && Today >= TimeSpan.FromMinutes(Minutes);
    public bool IsYearMet => Books > 0 && Finished >= Books;
    public double DayProgress => Minutes == 0 ? 0 : Math.Min(1, Today / TimeSpan.FromMinutes(Minutes));
    public double YearProgress => Books == 0 ? 0 : Math.Min(1, (double)Finished / Books);

    public static ReadingGoal Build(ReadingLog log, int minutes, int books, DateTime today)
    {
        today = today.Date;
        var byDay = log.Books.SelectMany(x => log.Days[x.Id]).GroupBy(x => x.Day).ToDictionary(x => x.Key, x => new TimeSpan(x.Sum(y => y.Time.Ticks)));
        return new ReadingGoal(minutes, books, byDay.GetValueOrDefault(today),
            minutes == 0 ? 0 : byDay.Count(x => x.Key.Year == today.Year && x.Key.Month == today.Month && x.Key <= today && x.Value >= TimeSpan.FromMinutes(minutes)),
            log.Books.Count(x => x.Finished is { } day && day.Year == today.Year && day.Date <= today),
            books * today.DayOfYear / (DateTime.IsLeapYear(today.Year) ? 366 : 365));
    }
}
