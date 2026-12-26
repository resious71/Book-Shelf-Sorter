using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Series;

/// <summary>
/// 시리즈의 중간에 빠진 권을 찾는다(R66). 가진 권의 처음과 끝 사이만 본다.
/// 상/중/하는 상·하만으로 완결일 수 있고 외전은 번호가 이어진다는 보장이 없어 보지 않는다.
/// </summary>
public static class MissingVolumes
{
    /// <summary>합본의 끝이 이보다 크면 권수가 아니라고 본다. 웹소설의 화수는 넉넉히 들어간다.</summary>
    private const int Largest = 10_000;

    /// <returns>"3권, 5-7권" 같은 글. 빠진 권이 없으면 비어 있다.</returns>
    public static string Describe(IEnumerable<BookItem> books)
    {
        var volumes = books.SelectMany(VolumesOf).Where(x => x.Kind == VolumeKind.Number).Distinct().ToList();
        var parts = volumes.Where(x => x.Start is not null).GroupBy(x => x.Part).OrderBy(x => x.Key ?? 0).ToList();
        var everything = Covered(volumes);
        var result = new List<string>();
        foreach (var part in parts)
        {
            // "2부 3권"과 "3권"이 섞여 있으면, 부를 적지 않은 권의 빈자리는 다른 부에 있을 수 있다.
            var missing = Gaps(Covered(part), part.Key is null ? everything : []);
            if (missing.Length > 0) result.Add(part.Key is null ? missing : $"{part.Key}부 {missing}");
        }
        var numbers = volumes.Select(x => x.Part).OfType<int>().ToHashSet();
        if (numbers.Count > 1 && volumes.All(x => x.Part is not null) && Gaps(numbers, [], "부") is { Length: > 0 } gaps) result.Add(gaps);
        return string.Join(", ", result);
    }

    /// <summary>파일 정보에는 첫 권만 적힌 합본도 있어, 파일명과 제목에 적힌 범위도 함께 본다.</summary>
    private static IEnumerable<VolumeInfo> VolumesOf(BookItem book)
    {
        if (book.Volume is { } volume) yield return volume;
        if (book.FileNameInfo.Volume is { End: not null } named) yield return named;
        if (book.Book.Metadata.Title is { } title && FileNameParser.Parse(title, book.Authors).Volume is { End: not null } inner) yield return inner;
    }

    private static HashSet<int> Covered(IEnumerable<VolumeInfo> volumes)
    {
        var result = new HashSet<int>();
        foreach (var x in volumes)
        {
            if (x.Start is not { } start || start != decimal.Truncate(start) && x.End is null) continue; // 3.5권은 번외편이다.
            var end = x.End ?? start;
            if (end > Largest) continue;
            for (var i = (int)decimal.Ceiling(start); i <= end; i++) result.Add(i);
        }
        // "2024"처럼 연도로 보이는 숫자 하나 때문에 그 앞이 모두 빠진 것으로 보이지 않게 한다.
        if (!result.Any(x => x is >= 1800 and < 1900)) result.RemoveWhere(x => x is >= 1900 and < 2100);
        return result;
    }

    private static string Gaps(HashSet<int> owned, HashSet<int> elsewhere, string unit = "권")
    {
        if (owned.Count < 2) return "";
        var gaps = new List<string>();
        var (first, last) = (owned.Min(), owned.Max());
        for (var i = first + 1; i < last; i++)
        {
            if (IsOwned(i)) continue;
            var start = i;
            while (i + 1 < last && !IsOwned(i + 1)) i++;
            gaps.Add(start == i ? $"{i}{unit}" : $"{start}-{i}{unit}");
        }
        return string.Join(", ", gaps);

        bool IsOwned(int number) => owned.Contains(number) || elsewhere.Contains(number);
    }
}
