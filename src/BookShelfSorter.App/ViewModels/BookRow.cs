using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

public sealed partial class BookRow(ScannedBook book, string source, Action? onIncludedChanged, Func<ScannedBook, BookItem>? makeItem = null) : ObservableObject
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Book.FileName;
    private BookItem? _item;
    private bool _isRestoring;
    private TextSearch? _search;

    public ScannedBook Book { get; } = book;

    /// <summary>파일명을 분석한 값. 시간이 걸리므로 처음 분류할 때 백그라운드에서 만든다.</summary>
    public BookItem Item => _item ??= makeItem?.Invoke(Book) ?? new BookItem(Book);

    /// <summary>장르 목록이 바뀌면 지금 위치의 뜻도 달라지므로 다시 분석한다.</summary>
    public void ForgetItem() => _item = null;

    /// <summary>정리 대상에 넣을지 여부. 의심 파일은 기본으로 빠지고 사용자가 넣을 수 있다(R3).</summary>
    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = book.IncludedByDefault;

    partial void OnIsIncludedChanged(bool value) 
    {
        if (!_isRestoring) onIncludedChanged?.Invoke();
    }

    /// <summary>목록을 바로 다시 분류하지 않고 정리 대상 여부만 바꾼다.</summary>
    public void SetIncluded(bool value)
    {
        _isRestoring = true;
        IsIncluded = value;
        _isRestoring = false;
    }

    /// <summary>내용이 다른 비슷한 책이 있는지 여부(R64).</summary>
    public bool HasSimilar { get; set; }

    /// <summary>저장한 결과를 되살린다. 분류한 책만 정리 대상에 넣는다.</summary>
    public void Restore(BookItem? item)
    {
        _isRestoring = true;
        _item = item;
        IsIncluded = item is not null;
        _isRestoring = false;
    }

    /// <summary>대상 폴더에 이미 있어 함께 옮기는 책이면 그 대상 폴더.</summary>
    public string? ShelfRoot { get; init; }
    public bool IsShelved => ShelfRoot is not null;

    /// <summary>분류 결과. 정리 대상이 아니거나 아직 분류하지 않았으면 null.</summary>
    public ClassifiedBook? Result { get; private set; }

    /// <summary>이동 계획. 대상 폴더를 정하지 않았으면 null.</summary>
    public PlannedMove? Move { get; private set; }

    public void SetResult(ClassifiedBook? result, PlannedMove? move)
    {
        if (Result is null && result is null && Move is null && move is null) return;
        Result = result;
        Move = move;
        _search = null;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>지금 처리하는 책이면 true. 줄을 강조한다(R73).</summary>
    [ObservableProperty] public partial bool IsCurrent { get; set; }

    private (string Text, string Tone)? _run;

    /// <summary>실행 중인 파일의 상태를 '처리' 칸에 보여준다.</summary>
    public void SetRun(string text, string tone)
    {
        _run = (text, tone);
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(ActionTone));
    }

    public bool CanInclude => Book.CanBeOrganized && !IsShelved;
    public bool IsProblem => !Book.CanBeOrganized || Move?.Kind == MoveKind.Blocked;
    public bool IsEdited => Result is { } result && (result.SeriesEdited || result.Classification.Source == ClassificationSource.Manual);

    /// <summary>모든 낱말이 들어 있는 책을 찾는다. 띄어쓰기가 달라도 찾는다(R28).</summary>
    public bool MatchesSearch(string search) =>
        string.IsNullOrWhiteSpace(search) || (_search ??= new TextSearch(FileName, Title, Authors, Series, Genre, SubGenre)).Matches(search);

    public string ActionText => _run is { } run ? run.Text : Move is null ? "" : Labels.Kind(Move);
    public string ActionTone => _run is { } run ? run.Tone : Move switch
    {
        null => "",
        { Kind: MoveKind.Blocked } => "Bad",
        { Kind: MoveKind.Duplicate } or { Kind: MoveKind.ShelfMove } or { IsRenamed: true } => "Caution",
        _ => "Normal",
    };
    public string Note => Move?.Kind == MoveKind.Skipped ? "" : Move?.Note ?? "";
    public bool HasNote => Note.Length > 0;
    /// <summary>소스 폴더를 기준으로 한 현재 위치.</summary>
    public string CurrentPlace => IsShelved
        ? $"[대상] {System.IO.Path.GetRelativePath(ShelfRoot!, Folder)}"
        : System.IO.Path.GetRelativePath(source, Folder) is var path && path == "." ? makeItem is null ? "(소스 폴더)" : "(대상 폴더)" : path;
    public string FileName => Book.FileName;
    public string Format => Book.Extension.TrimStart('.').ToUpperInvariant();
    public string Subjects => string.Join(", ", Book.Metadata.Subjects);
    public string? Isbn => Book.Metadata.Isbn;
    public long Size => Book.Size;
    public string SizeText => FormatSize(Book.Size);
    public string Status => Labels.Status(Book.Status);
    public string StatusTone => Book.Status switch
    {
        BookStatus.Ready => "",
        BookStatus.Protected or BookStatus.NotBook => "Caution",
        _ => "Bad",
    };
    public string? Reason => Book.Reason;
    public string Folder => System.IO.Path.GetDirectoryName(Book.FullPath) ?? "";

    public string Title => Result?.Item.Title ?? Book.Metadata.Title ?? System.IO.Path.GetFileNameWithoutExtension(FileName);
    public string Authors => string.Join(", ", Result?.Item.DisplayAuthors ?? Book.Metadata.Authors);
    public string Genre => Result is null ? "" : Result.Classification.Genre ?? GenreCatalog.Unclassified;
    public string SubGenre => Result?.Classification.Genre is null ? "" : GenreCatalog.Show(Result.Classification.SubGenre);
    public string Series => Result?.Series ?? "";
    public string Volume => Result?.Item.Volume?.Text ?? "";
    /// <summary>1권, 2권, 10권 순서로 정렬하기 위한 값.</summary>
    public decimal VolumeOrder => Result?.Item.Volume is { } volume ? volume.Order : -1;
    public string Basis => Result?.Classification.Basis ?? Reason ?? "";
    /// <summary>근거로 쓴 온라인 서점의 상품 페이지.</summary>
    public string? Link => Result?.Classification.Link;
    public bool HasLink => Link is not null;
    public bool IsClassified => Result is not null;
    public string TargetFolder => Move is null ? Result?.Folder ?? "" : Move.ToFolder ?? Move.Kind switch { MoveKind.Blocked => "(옮기지 않음)", MoveKind.Keep => "(지금 위치 그대로)", MoveKind.Left => "(소스 폴더에 남김)", _ => "" };
    public bool NeedsReview => Result?.NeedsReview == true;
    public string Review => Result is null ? "" : string.Join(Environment.NewLine, Result.ReviewReasons);
    public int ConfidenceOrder => (int)(Result?.Classification.Confidence ?? 0);
    public string ConfidenceText => Result is { } result ? Labels.ConfidenceOf(result.Classification) : Book.Status == BookStatus.Ready ? "" : Status;
    public string ConfidenceTone => Result?.Classification.Confidence switch
    {
        null => StatusTone,
        Confidence.High => "Good",
        Confidence.Medium => "Normal",
        Confidence.Low => "Caution",
        _ => "Bad",
    };

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}
