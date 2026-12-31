using BookShelfSorter.Core.Reading;

namespace BookShelfSorter.Core.Library;

/// <summary>책장의 한 칸을 읽은 정도(R114). 독서대의 기록으로 계산한다.</summary>
/// <param name="Progress">0에서 1까지. 시리즈이면 갖고 있는 권의 평균이다.</param>
/// <param name="Finished">다 읽은 권수.</param>
public sealed record ShelfReading(double Progress, bool IsStarted, int Finished, int Volumes)
{
    public static ShelfReading None { get; } = new(0, false, 0, 1);
    public bool IsFinished => Finished == Volumes;
    public string Text => !IsStarted ? "" : IsFinished ? "다 읽음" : $"{Math.Min(99, Math.Round(Progress * 100)):0}%";

    /// <param name="find">파일의 독서 기록. 읽은 적이 없으면 null.</param>
    public static ShelfReading Of(IReadOnlyList<ShelfBook> books, Func<string, ReadingBook?> find)
    {
        // 같은 권을 여러 형식으로 갖고 있으면 가장 많이 읽은 형식을 따른다.
        var volumes = books.GroupBy(x => x.Main.Key).Select(x => x.SelectMany(y => y.Files).Select(y => find(y.File.FullPath)).OfType<ReadingBook>().Select(y => (Progress: y.IsReading ? y.Progress : 1, IsFinished: !y.IsReading)).ToList()).ToList();
        return volumes.All(x => x.Count == 0) ? None with { Volumes = volumes.Count }
            : new ShelfReading(volumes.Average(x => x.Count == 0 ? 0 : x.Max(y => y.Progress)), true, volumes.Count(x => x.Any(y => y.IsFinished)), volumes.Count);
    }
}
