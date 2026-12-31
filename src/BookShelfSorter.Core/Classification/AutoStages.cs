using BookShelfSorter.Core.Online;

namespace BookShelfSorter.Core.Classification;

/// <summary>
/// 자동 분류의 한 단계(R6). 앞 단계에서 확정하지 못한 책만 받는다.
/// 온라인 조회, OCR, AI는 이 형식으로 만들어 목록 뒤에 추가한다.
/// </summary>
public interface IAutoStage
{
    /// <summary>진행 상태에 보여줄 이름.</summary>
    string Name { get; }

    /// <summary>장르가 정해졌어도 시리즈가 불확실한 책을 함께 받는지 여부(R18).</summary>
    bool ChecksSeries => false;
    /// <summary>장르를 전혀 모르는 책만 받는지 여부.</summary>
    bool OnlyUnknown => false;
    /// <summary>이 단계에서 다룰 수 있는 책인지 여부.</summary>
    bool Accepts(BookItem book) => true;
    /// <summary>끝난 뒤 사용자에게 알릴 문제. 없으면 빈 문자열.</summary>
    string Report => "";
    /// <summary>단계 안에서 하는 일이 바뀔 때 부를 곳. 알릴 것이 없는 단계는 쓰지 않는다.</summary>
    Action<string>? DetailChanged { get => null; set { } }

    /// <param name="done">확인을 마친 책을 알린다. 판별하지 못했으면 null을 넘긴다.</param>
    Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct);
}

/// <param name="Conflict">장르 후보가 엇갈리면 그 내용. 확인 필요로 표시한다.</param>
public sealed record StageResult(Classification Classification, string? Conflict = null)
{
    /// <summary>소설의 종류를 몰라 나라로만 나눈 결과. 앞 단계에서 찾은 서브 장르가 있으면 그쪽을 쓴다.</summary>
    public bool IsRough { get; init; }
    public SeriesHint? Series { get; init; }
    /// <summary>제목의 낱말만으로 정한 장르. 온라인이나 AI가 다시 확인한다(R6).</summary>
    public bool IsTitleGuess { get; init; }
    /// <summary>서브 장르는 몰라도 장르는 믿을 수 있는 온라인 결과.</summary>
    public bool IsGenreSure { get; init; }
}

/// <summary>파일 정보와 파일명만 쓰는 첫 단계. 인터넷과 본문을 쓰지 않는다(R10, R14).</summary>
public sealed class FileInfoStage : IAutoStage
{
    private static readonly HashSet<string> ComicFormats = [".cbz", ".cbr", ".cb7"];

    public string Name => "파일 정보로 분류하는 중";

    public Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct)
    {
        Parallel.ForEach(books, new ParallelOptions { CancellationToken = ct }, book =>
        {
            done(book, Classify(book, catalog));
        });
        return Task.CompletedTask;
    }

    public static StageResult? Classify(BookItem book, GenreCatalog catalog)
    {
        // 만화책 형식에 적힌 '판타지' 등은 만화의 소재이므로 형식을 먼저 본다.
        if (ComicFormats.Contains(book.Book.Extension) && catalog.TryResolve("만화", null, out var comic, out _))
            return new StageResult(new Classification(comic, null, ClassificationSource.Automatic, Confidence.Medium,
                $"만화책 형식({book.Book.Extension.TrimStart('.').ToUpperInvariant()})", IsProvisional: false));

        var subject = FromNames(book.Book.Metadata.Subjects, "파일에 적힌 장르", Confidence.High, catalog);
        if (subject is { Classification.IsProvisional: false }) return subject;
        var tag = FromNames(book.FileNameInfo.GenreTags, "파일명의 장르 표시", Confidence.Medium, catalog);
        if (subject is null && tag is { Classification.IsProvisional: false }) return tag;

        var known = subject ?? tag;
        var keyword = FromTitle(book, catalog);
        var code = FromAddCode(book, catalog);
        if (known is null) return Combine(code, keyword);
        // 파일에 장르만 적혀 있으면, 제목이나 꼬리표에서 같은 장르의 서브 장르를 찾아 채운다.
        var detail = new[] { tag, code?.Result.Conflict is null ? code?.Result : null, keyword }.FirstOrDefault(x => x is { Classification.SubGenre: not null } && x.Classification.Genre == known.Classification.Genre);
        return detail is null ? known : detail with
        {
            // 파일에 적힌 장르와 제목이 같은 곳을 가리키면 추정이 아니다.
            IsTitleGuess = false,
            Classification = detail.Classification with { IsProvisional = detail.Classification.IsProvisional && !detail.IsTitleGuess, Basis = $"{known.Classification.Basis}, {detail.Classification.Basis}" },
        };
    }

    private static StageResult? FromNames(IReadOnlyList<string> names, string label, Confidence confidence, GenreCatalog catalog)
    {
        if (GenreMapper.Map(names, catalog, out var conflict) is not { } match) return null;
        var isExact = match.SubGenre is not null || !catalog.HasSubGenres(match.Genre);
        var level = match.IsBroad || conflict is not null ? Confidence.Low : isExact ? confidence : Confidence.Medium;
        return new StageResult(
            new Classification(match.Genre, match.SubGenre, ClassificationSource.Automatic, level, $"{label} '{match.Matched}'",
                IsProvisional: match.IsBroad || !isExact || conflict is not null), conflict);
    }

    /// <summary>책에 적힌 부가기호로 정한 장르(R79). 문학처럼 여러 장르가 함께 쓰는 번호는 다음 단계에서 다시 판별한다.</summary>
    private static (StageResult Result, IReadOnlyList<string> Others)? FromAddCode(BookItem book, GenreCatalog catalog)
    {
        if (book.Book.Metadata.AddCode is not { } number || KdcMapper.Map(null, number) is not { } match || !catalog.TryResolve(match.Genre, match.SubGenre, out var genre, out var sub)) return null;
        var isExact = sub is not null || !catalog.HasSubGenres(genre);
        var isWeak = match.IsRough || match.Conflict is not null;
        var others = match.Others.Select(x => catalog.TryResolve(x, null, out var other, out _) ? other : null).OfType<string>().ToList();
        return (new StageResult(new Classification(genre, sub, ClassificationSource.Automatic, isWeak ? Confidence.Low : Confidence.Medium, $"책에 적힌 부가기호 {number}",
            IsProvisional: isWeak || !isExact), match.Conflict) { IsRough = match.IsRough, IsGenreSure = !isWeak }, others);
    }

    /// <summary>출판사가 정한 부가기호를 제목의 낱말보다 믿는다. 둘이 같은 곳을 가리키면 확정한다.</summary>
    private static StageResult? Combine((StageResult Result, IReadOnlyList<string> Others)? code, StageResult? keyword)
    {
        if (code is not var (number, others)) return keyword;
        if (keyword is null) return number;
        var (a, b) = (number.Classification, keyword.Classification);
        if (a.Genre != b.Genre && !others.Contains(b.Genre!)) return number;
        // 제목의 낱말이 약하고 장르도 다르면 근거로 쓰지 않는다.
        if (a.Genre != b.Genre && !keyword.IsTitleGuess) return number;
        var picked = a.Genre == b.Genre && a.SubGenre is not null && !number.IsRough ? a : b;
        return new StageResult(picked with { Confidence = Confidence.Medium, Basis = $"{a.Basis}, {b.Basis}", IsProvisional = picked.SubGenre is null }) { IsGenreSure = true };
    }

    private static StageResult? FromTitle(BookItem book, GenreCatalog catalog)
    {
        var title = $"{book.Title}\n{Path.GetFileNameWithoutExtension(book.Book.FileName)}";
        if (TitleKeywords.Find(title, catalog, out var conflict) is not { } hit) return null;
        var level = hit.IsStrong && conflict is null ? Confidence.Medium : Confidence.Low;
        return new StageResult(
            new Classification(hit.Match.Genre, hit.Match.SubGenre, ClassificationSource.Automatic, level, $"제목의 '{hit.Match.Matched}'",
                IsProvisional: true), conflict) { IsTitleGuess = level == Confidence.Medium };
    }
}
