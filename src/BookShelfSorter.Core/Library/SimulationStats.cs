using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;

namespace BookShelfSorter.Core.Library;

/// <summary>시뮬레이션 결과의 예상 통계(R50).</summary>
public static class SimulationStats
{
    public const string Summary = "요약", All = "전체", Shelved = "장르 폴더로 정리", Duplicates = "중복", Excluded = "제외", Review = "확인 필요";

    public static StatReport Build(MovePlan plan)
    {
        var rows = plan.Moves.Where(x => x.Kind != MoveKind.ShelfMove).AsParallel().AsOrdered().Select(x => (Move: x, Book: Make(x))).ToList();
        List<StatBook> Where(Func<PlannedMove, bool> filter) => [.. rows.Where(x => filter(x.Move)).Select(x => x.Book)];
        var all = Where(_ => true);
        var shelved = Where(IsShelved);
        var total = StatRow.CountBooks(all);
        StatRow Row(string name, IReadOnlyList<StatBook> books) => new(name, books, total);
        const string basis = "정리할 책 기준입니다. 중복과 제외한 책은 뺍니다.";

        var series = SeriesGroups(plan).Select(x => x.Key).ToDictionary(x => x, _ => new List<StatBook>(), ReferenceEqualityComparer.Instance);
        foreach (var (move, book) in rows)
            if (IsShelved(move) && move.Book!.Series is not null) series[move.Book.Group].Add(book);
        var inSeries = StatRow.CountBooks(series.Values.SelectMany(x => x));

        return new StatReport("시뮬레이션",
        [
            new StatTable(Summary, "찾은 파일 전체 기준입니다. 확인 필요는 다른 항목과 겹칩니다.",
            [
                Row(All, all),
                Row(Shelved, Where(x => IsShelved(x) && x.Book!.Classification.Genre is not null)),
                Row(GenreCatalog.Unclassified, Where(x => IsShelved(x) && x.Book!.Classification.Genre is null)),
                Row(Duplicates, Where(x => x.Kind == MoveKind.Duplicate)),
                Row(Excluded, Where(x => x.Kind is MoveKind.Skipped or MoveKind.Blocked or MoveKind.Left)),
                Row(Review, Where(x => IsShelved(x) && x.Book!.NeedsReview)),
            ]),
            StatTable.Genres(basis, shelved),
            StatTable.SubGenres(basis, shelved),
            StatTable.Details(basis, shelved),
            StatTable.Formats("찾은 파일 전체 기준입니다.", all),
            new StatTable("시리즈", "정리할 책 중 시리즈로 묶인 책 기준입니다.", [.. series.Values.Where(x => x.Count > 0)
                .Select(x => new StatRow(x[0].Series, x, inSeries)).OrderByDescending(x => x.Books).ThenBy(x => x.Name, StringComparer.CurrentCulture)]),
            Group("분류 방법", x => Method(x.Book!.Classification)),
            Group("신뢰도", x => Labels.ConfidenceOf(x.Book!.Classification)),
        ]) { Books = all };

        StatTable Group(string name, Func<PlannedMove, string> key)
        {
            var keys = rows.Where(x => IsShelved(x.Move)).ToDictionary(x => (object)x.Book, x => key(x.Move), ReferenceEqualityComparer.Instance);
            return StatTable.GroupBy(name, basis, shelved, x => keys[x], GenreCatalog.Unclassified);
        }
    }

    /// <summary>정리한 뒤에 생기거나 늘어나는 시리즈. 중복뿐인 시리즈는 세지 않는다.</summary>
    public static IReadOnlyList<IGrouping<object, PlannedMove>> SeriesGroups(MovePlan plan) =>
        [.. plan.Moves.Where(x => IsShelved(x) && x.Book!.Series is not null).GroupBy(x => (object)x.Book!.Group, ReferenceEqualityComparer.Instance)!];

    private static bool IsShelved(PlannedMove x) => x is { Kind: MoveKind.Shelve or MoveKind.Reshelve or MoveKind.Keep, Book: not null };

    private static string Method(Classification.Classification value) => value switch
    {
        { Genre: null } => GenreCatalog.Unclassified,
        { Source: ClassificationSource.Manual } => "직접 수정",
        { Source: ClassificationSource.Rule } => "사용자 규칙",
        { Source: ClassificationSource.Shelf } => "이미 정리된 시리즈",
        { Method: ClassificationMethod.Online } => "온라인 조회",
        { Method: ClassificationMethod.Ocr } => "표지 글자(OCR)",
        { Method: ClassificationMethod.Ai } => "AI",
        _ => "파일 정보",
    };

    private static StatBook Make(PlannedMove move)
    {
        var item = move.Book?.Item;
        var genre = move.Book is null ? "" : move.Book.Classification.Genre ?? GenreCatalog.Unclassified;
        return new StatBook(move.File, MovePlan.BookKey(move), item?.Title ?? move.File.Metadata.Title ?? Path.GetFileNameWithoutExtension(move.File.FileName),
            string.Join(", ", item?.DisplayAuthors ?? move.File.Metadata.Authors), genre,
            move.Book?.Classification.Genre is null ? "" : GenreCatalog.Show(move.Book.Classification.SubGenre), move.Book?.Series ?? "", item?.Volume?.Text ?? "",
            Labels.Kind(move), move.ToFolder ?? "(옮기지 않음)", move.Note ?? move.File.Reason ?? "") { VolumeOrder = item?.Volume?.Order ?? -1 };
    }
}
