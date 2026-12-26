using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Classification;

/// <summary>대상 폴더에 이미 정리된 책의 위치.</summary>
/// <param name="Series">시리즈 폴더 이름. 단권이면 null.</param>
public sealed record ShelfLocation(string Genre, string? SubGenre, string? Series)
{
    /// <summary>세부 장르를 나누기 전처럼 서브 장르 폴더 바로 아래에 있는지 여부(R76).</summary>
    public bool IsFlat { get; init; }
}

/// <summary>파일 정보와 파일명을 합쳐 분류와 시리즈 판별에 쓰는 값. 한 번 만들면 바뀌지 않는다.</summary>
public sealed class BookItem
{
    public BookItem(ScannedBook book, ShelfLocation? shelf = null, string? currentFolder = null)
    {
        Book = book;
        Shelf = shelf;
        CurrentFolder = currentFolder;
        // 시리즈 폴더 안의 책은 폴더 이름을 시리즈명으로 본다.
        var metadata = shelf?.Series is { } folder ? book.Metadata with { Series = folder } : book.Metadata;
        var file = FileNameParser.Parse(BookNumber.RemoveFrom(Path.GetFileNameWithoutExtension(book.FileName)), metadata.Authors);
        var inner = metadata.Title is null ? null : FileNameParser.Parse(metadata.Title, metadata.Authors);
        FileNameInfo = file;

        // 파일명이 번호나 코드뿐이면 파일 안의 제목을 쓴다.
        var useInner = inner is not null && (IsCode(file.Title) || file.Volume is null && inner.Volume is not null);
        var main = useInner ? inner! : file;
        SeriesTitle = metadata.Series ?? main.Title;
        Title = metadata.Title ?? file.Title;
        Volume = metadata.Series is not null
            ? EmbeddedVolume(metadata.SeriesIndex) ?? file.Volume ?? inner?.Volume
            : main.Volume ?? file.Volume ?? inner?.Volume;
        HasEmbeddedSeries = metadata.Series is not null;
        IsComplete = file.IsComplete || inner?.IsComplete == true;
        Authors = metadata.Authors.Count > 0 ? metadata.Authors : file.Authors;
        DisplayAuthors = Authors.Count > 0 ? Authors : [.. file.PossibleAuthors.Where(x => PersonName.Judge(x) == NameLikelihood.Possible).Take(1)];

        // 파일 안의 제목이 숫자까지 같으면 "1984"는 제목이 맞다. 버전 번호는 제목이 같아도 권수인지 알 수 없다.
        var confirmed = HasEmbeddedSeries || Volume is not null ||
            file.Doubt is NumberDoubt.WholeTitle && inner is not null && TextKey.ForTitle(inner.Title) == TextKey.ForTitle(file.Title);
        Doubt = confirmed ? NumberDoubt.None : main.Doubt;

        // 온라인에서 찾을 때는 파일 안의 제목을 먼저 쓰고, 권수와 부제목은 뺀다.
        var searched = inner is not null && (!IsCode(inner.Title) || Authors.Count > 0) ? inner : file;
        SearchTitle = IsCode(searched.Title) && Authors.Count == 0 ? "" : OnlineMatcher.MainTitle(searched.Title);
        SeriesKey = TextKey.ForTitle(SeriesTitle);
        FileTitleKey = TextKey.ForTitle(main.Title);
        BaseKey = TextKey.ForTitle(main.BaseTitle);
        AuthorKeys = Authors.Select(TextKey.ForAuthor).Where(x => x.Length > 0).ToHashSet();
        RuleAuthorKeys = file.Authors.Concat(file.PossibleAuthors).Select(TextKey.ForAuthor).Concat(AuthorKeys).ToHashSet();
        SearchText = string.Join('\n', new[] { Path.GetFileNameWithoutExtension(book.FileName), metadata.Title, book.Metadata.Series }.Concat(metadata.Subjects));
        SearchKey = string.Join('\n', SearchText.Split('\n').Select(TextKey.ForTitle));
    }

    public ScannedBook Book { get; }
    /// <summary>대상 폴더에 이미 있는 책이면 그 위치. 새 책이면 null.</summary>
    public ShelfLocation? Shelf { get; }
    /// <summary>다시 분류하는 책이면 지금 있는 폴더(대상 폴더 기준 상대 경로). 아니면 null.</summary>
    public string? CurrentFolder { get; }
    /// <summary>다시 분류하는 책이 들어 있는 시리즈 폴더의 이름.</summary>
    public string? CurrentSeries => CurrentFolder is null ? null : Shelf?.Series;
    public ParsedName FileNameInfo { get; }
    public string Title { get; }
    public string SeriesTitle { get; }
    /// <summary>온라인에서 찾을 제목. 번호나 코드뿐이라 찾을 수 없으면 비어 있다.</summary>
    public string SearchTitle { get; }
    public VolumeInfo? Volume { get; }
    public NumberDoubt Doubt { get; }
    public bool HasEmbeddedSeries { get; }
    public bool IsComplete { get; }
    public IReadOnlyList<string> Authors { get; }
    /// <summary>화면에 보여줄 저자. 확실하지 않은 이름도 들어갈 수 있다.</summary>
    public IReadOnlyList<string> DisplayAuthors { get; }

    public string SeriesKey { get; }
    /// <summary>파일에 적힌 시리즈명 대신, 파일명에서 얻은 제목의 비교 값.</summary>
    public string FileTitleKey { get; }
    public string BaseKey { get; }
    public IReadOnlySet<string> AuthorKeys { get; }
    public IReadOnlySet<string> RuleAuthorKeys { get; }
    public string SearchText { get; }
    public string SearchKey { get; }

    private static bool IsCode(string title) => title.Count(char.IsLetter) < 2 || title.All(x => !char.IsLetter(x) || char.IsAsciiHexDigit(x)) && title.Any(char.IsDigit);

    private static VolumeInfo? EmbeddedVolume(string? index) =>
        decimal.TryParse(index, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? new VolumeInfo(VolumeKind.Number, number)
            : null;
}
