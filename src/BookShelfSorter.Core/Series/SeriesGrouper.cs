using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Series;

/// <summary>같은 장르에 두어야 하는 책 묶음. 시리즈이거나, 같은 책의 여러 형식이다.</summary>
/// <param name="Name">시리즈 폴더 이름의 바탕. 시리즈가 아니면 null.</param>
public sealed record BookGroup(IReadOnlyList<BookItem> Books, string? Name, int VolumeCount);

/// <summary>사용자가 정한 시리즈(R23).</summary>
/// <param name="Name">묶을 시리즈 이름. null이면 묶지 않고 단권으로 둔다.</param>
/// <param name="IsRename">시리즈 전체의 이름을 바꾼 것이면 true. 나중에 온 새 권도 바꾼 이름을 따른다.</param>
public sealed record SeriesEdit(string? Name, bool IsRename, long SavedAt);

public sealed record GroupingResult(IReadOnlyList<BookGroup> Groups, IReadOnlyDictionary<BookItem, string> Doubts);

/// <summary>제목과 권수를 비교해 시리즈를 묶는다. 확실하지 않으면 묶지 않고 이유를 남긴다(R18~R22).</summary>
public static class SeriesGrouper
{
    private static readonly Dictionary<BookItem, SeriesEdit> NoEdits = [];

    public static GroupingResult Group(IReadOnlyList<BookItem> books, IReadOnlyDictionary<BookItem, SeriesEdit>? edits = null)
    {
        edits ??= NoEdits;
        var doubts = new Dictionary<BookItem, string>();
        var groups = new List<BookGroup>();
        // 사용자가 푼 책은 다른 권과 묶지 않는다. 같은 권의 여러 형식은 함께 둔다.
        foreach (var same in books.Where(x => edits.TryGetValue(x, out var edit) && edit.Name is null).GroupBy(x => (x.SeriesKey, x.Volume?.Identity)))
            groups.Add(new BookGroup([.. same], null, 1));
        var free = books.Where(x => !edits.TryGetValue(x, out var edit) || edit.Name is not null).ToList();
        var renamed = FindRenamed(free, edits);
        var aliases = FindAliases([.. free.Where(x => !edits.ContainsKey(x))]);
        foreach (var bucket in free.GroupBy(x => edits.TryGetValue(x, out var edit) ? TextKey.ForTitle(edit.Name) : renamed.GetValueOrDefault(x.SeriesKey) ?? KeyOf(x, aliases)))
        {
            var members = bucket.ToList();
            if (bucket.Key.Length == 0) groups.AddRange(members.Select(Single));
            else if (members.Any(edits.ContainsKey)) groups.Add(Bind(members, edits));
            else Divide(members, groups, doubts);
        }
        MarkNumberDoubts(books, doubts);
        foreach (var book in edits.Keys) doubts.Remove(book); // 사용자가 이미 확인했다.
        return new GroupingResult(groups, doubts);
    }

    private static Dictionary<string, string> FindRenamed(List<BookItem> books, IReadOnlyDictionary<BookItem, SeriesEdit> edits) => books
        .Select(x => (Book: x, Edit: edits.GetValueOrDefault(x))).Where(x => x.Edit is { IsRename: true })
        .OrderByDescending(x => x.Edit!.SavedAt)
        .SelectMany(x => new[] { x.Book.SeriesKey, x.Book.FileTitleKey }.Select(key => (key, name: TextKey.ForTitle(x.Edit!.Name))))
        .Where(x => x.key.Length > 0).DistinctBy(x => x.key).ToDictionary(x => x.key, x => x.name);

    /// <summary>사용자가 묶은 책은 저자나 권수가 달라도 그대로 따른다.</summary>
    private static BookGroup Bind(List<BookItem> members, IReadOnlyDictionary<BookItem, SeriesEdit> edits)
    {
        if (members.Count == 1 && members[0].CurrentSeries is null) return Single(members[0]);
        var name = members.Select(edits.GetValueOrDefault).OfType<SeriesEdit>().MaxBy(x => x.SavedAt)!.Name;
        return new BookGroup(members, name, members.Select(x => (x.FileTitleKey, x.Volume?.Identity)).Distinct().Count());
    }

    /// <summary>
    /// 같은 책의 EPUB에만 시리즈명이 적혀 있어도 PDF와 함께 묶이도록, 파일명의 제목을 시리즈명에 연결한다.
    /// 한 제목이 여러 시리즈에 연결되면 쓰지 않는다.
    /// </summary>
    private static Dictionary<string, string> FindAliases(IReadOnlyList<BookItem> books) => books
        .Where(x => x.HasEmbeddedSeries && x.FileTitleKey.Length > 0 && x.FileTitleKey != x.SeriesKey)
        .GroupBy(x => x.FileTitleKey)
        .Where(x => x.Select(b => b.SeriesKey).Distinct().Count() == 1)
        .ToDictionary(x => x.Key, x => x.First().SeriesKey);

    private static string KeyOf(BookItem book, Dictionary<string, string> aliases) =>
        !book.HasEmbeddedSeries && aliases.TryGetValue(book.SeriesKey, out var alias) ? alias : book.SeriesKey;

    private static BookGroup Single(BookItem book) => new([book], null, 1);

    private static void Divide(List<BookItem> members, List<BookGroup> groups, Dictionary<BookItem, string> doubts)
    {
        if (members.Any(x => x.CurrentSeries is not null))
        {
            Keep(members, groups, doubts);
            return;
        }
        if (members.Count == 1)
        {
            groups.Add(Single(members[0]));
            return;
        }
        if (HasDifferentAuthors(members))
        {
            // 권수가 없으면 제목만 같은 서로 다른 책이다.
            if (members.Any(x => x.Volume is not null))
                foreach (var book in members) doubts[book] = "제목은 같지만 저자가 다른 책이 있어 시리즈로 묶지 않음";
            groups.AddRange(members.Select(Single));
            return;
        }

        var volumes = members.Where(x => x.Volume is not null).ToList();
        var plain = members.Where(x => x.Volume is null).ToList();
        var distinct = volumes.Select(x => x.Volume!.Identity).Distinct().Count();
        var isExplicit = volumes.Any(x => x.HasEmbeddedSeries || x.Volume is { IsWeak: false });
        if (distinct >= 2 && !isExplicit && !LooksLikeVolumes(volumes))
        {
            foreach (var book in members) doubts[book] = "제목 뒤의 숫자가 권수인지 확실하지 않아 묶지 않음";
            groups.AddRange(members.Select(Single));
            return;
        }
        if (distinct == 1 && plain.Count > 0 && !isExplicit)
        {
            // "미움받을 용기"와 "미움받을 용기 2"
            foreach (var book in members) doubts[book] = "권수가 없는 같은 제목의 책이 있어 시리즈인지 확인 필요";
            groups.Add(new BookGroup(plain, null, 1));
            groups.Add(new BookGroup(volumes, null, 1));
            return;
        }

        var count = distinct + (plain.Count > 0 ? 1 : 0);
        // 시리즈 폴더가 이미 있으면 한 권뿐이어도 그 폴더에 넣는다(R21).
        var isSeries = distinct >= 1 && count >= 2 || members.Any(x => x.Shelf?.Series is not null);
        if (isSeries && volumes.Any(x => x.Volume!.Kind != VolumeKind.Side))
            foreach (var book in plain) doubts[book] = "권수 표기가 없지만 제목이 같아 시리즈에 넣음";
        groups.Add(new BookGroup(members, isSeries ? PickName(members) : null, isSeries ? Math.Max(count, 1) : 1));
    }

    /// <summary>다시 분류할 때, 이미 만들어진 시리즈 폴더는 저자가 다르거나 한 권뿐이어도 나누지 않는다.</summary>
    private static void Keep(List<BookItem> members, List<BookGroup> groups, Dictionary<BookItem, string> doubts)
    {
        var shelved = members.Where(x => x.Shelf?.Series is not null).ToList();
        var rest = members.Except(shelved).ToList();
        if (HasDifferentAuthors(shelved) && shelved.Select(x => x.Shelf).Distinct().Skip(1).Any())
        {
            // 이름만 같은 서로 다른 시리즈 폴더
            groups.AddRange(shelved.GroupBy(x => x.Shelf).Select(x => Make([.. x])));
            Leave();
        }
        else if (rest.Count > 0 && HasDifferentAuthors(members))
        {
            groups.Add(Make(shelved));
            Leave();
        }
        else
        {
            foreach (var book in rest.Where(x => x.Volume is null)) doubts[book] = "권수 표기가 없지만 제목이 같아 시리즈에 넣음";
            groups.Add(Make(members));
        }

        BookGroup Make(List<BookItem> books) => new(books, PickName([.. books.Where(x => x.Shelf?.Series is not null)]), books.Select(x => (x.FileTitleKey, x.Volume?.Identity)).Distinct().Count());

        void Leave()
        {
            foreach (var book in rest) doubts[book] = "제목은 같지만 저자가 다른 책이 있어 시리즈로 묶지 않음";
            groups.AddRange(rest.Select(Single));
        }
    }

    /// <summary>저자를 모르는 책은 다른 저자로 보지 않는다. 공저자가 한 명이라도 겹치면 같은 저자로 본다.</summary>
    private static bool HasDifferentAuthors(List<BookItem> members)
    {
        var sets = members.Where(x => x.AuthorKeys.Count > 0).Select(x => x.AuthorKeys).ToList();
        if (sets.Count < 2) return false;
        var connected = new HashSet<string>(sets[0]);
        var rest = sets.Skip(1).ToList();
        while (rest.RemoveAll(x =>
        {
            if (!connected.Overlaps(x)) return false;
            connected.UnionWith(x);
            return true;
        }) > 0) { }
        return rest.Count > 0;
    }

    /// <summary>"상식 100"과 "상식 300"처럼 동떨어진 숫자는 권수로 보지 않는다.</summary>
    private static bool LooksLikeVolumes(List<BookItem> volumes)
    {
        if (volumes.Any(x => x.Volume!.Kind != VolumeKind.Number)) return true;
        var numbers = volumes.Select(x => x.Volume!.Start ?? 0).Distinct().Order().ToList();
        return numbers[0] <= 20 || numbers.Zip(numbers.Skip(1)).Any(x => x.Second - x.First <= 1);
    }

    /// <summary>파일에 적힌 시리즈명을 먼저 쓰고, 없으면 가장 많이 쓰인 표기를 고른다. 같으면 띄어 쓴 쪽을 고른다.</summary>
    private static string PickName(List<BookItem> members)
    {
        var embedded = members.Where(x => x.HasEmbeddedSeries).ToList();
        return (embedded.Count > 0 ? embedded : members).GroupBy(x => x.SeriesTitle)
            .OrderByDescending(x => x.Count()).ThenByDescending(x => x.Key.Count(c => c == ' ')).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key;
    }

    private static void MarkNumberDoubts(IReadOnlyList<BookItem> books, Dictionary<BookItem, string> doubts)
    {
        var titles = books.CountBy(x => x.BaseKey).ToDictionary();
        foreach (var book in books)
        {
            var reason = book.Doubt switch
            {
                NumberDoubt.WholeTitle => "숫자만 있는 이름이라 제목인지 권수인지 확인 필요",
                NumberDoubt.Version => "숫자가 권수인지 버전인지 확인 필요",
                NumberDoubt.CopyNumber => "괄호 안의 숫자가 권수인지 복사본 번호인지 확인 필요",
                NumberDoubt.Year when titles[book.BaseKey] > 1 => "연도나 큰 숫자만 다른 책이 있어 시리즈인지 확인 필요",
                _ => null,
            };
            if (reason is not null) doubts.TryAdd(book, reason);
        }
    }
}
