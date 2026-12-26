namespace BookShelfSorter.Core.Models;

/// <summary>책 파일에서 읽은 정보. 없는 값은 null이다.</summary>
public sealed record BookMetadata
{
    public static readonly BookMetadata Empty = new();

    public string? Title { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = [];
    /// <summary>파일에 적힌 원래 장르명. 우리 장르로 바꾸기 전의 값이다.</summary>
    public IReadOnlyList<string> Subjects { get; init; } = [];
    public string? Series { get; init; }
    public string? SeriesIndex { get; init; }
    public string? Isbn { get; init; }
    /// <summary>책의 판권면에서 ISBN 옆에 적힌 부가기호 다섯 자리(R79). 외부로 보내지 않는다.</summary>
    public string? AddCode { get; init; }
    public string? Publisher { get; init; }
    public string? Language { get; init; }
    public int? PageCount { get; init; }
    public string? TextEncoding { get; init; }

    /// <summary>이 값을 우선하고, 비어 있는 항목만 <paramref name="other"/>에서 채운다.</summary>
    public BookMetadata FillFrom(BookMetadata other) => new()
    {
        Title = Title ?? other.Title,
        Authors = Authors.Count > 0 ? Authors : other.Authors,
        Subjects = Subjects.Count > 0 ? Subjects : other.Subjects,
        Series = Series ?? other.Series,
        SeriesIndex = Series is null ? other.SeriesIndex : SeriesIndex,
        Isbn = Isbn ?? other.Isbn,
        AddCode = AddCode ?? other.AddCode,
        Publisher = Publisher ?? other.Publisher,
        Language = Language ?? other.Language,
        PageCount = PageCount ?? other.PageCount,
        TextEncoding = TextEncoding ?? other.TextEncoding,
    };
}

public enum BookStatus
{
    /// <summary>정리할 수 있는 책.</summary>
    Ready,
    /// <summary>암호나 DRM이 있어 일부 정보만 읽은 책. 정리는 할 수 있다.</summary>
    Protected,
    /// <summary>이북이 아닌 것으로 의심되어 기본으로 제외한 파일.</summary>
    NotBook,
    /// <summary>크기가 0이거나 열리지 않는 파일.</summary>
    Damaged,
    /// <summary>사용 중이거나 권한이 없어 읽지 못한 파일.</summary>
    Inaccessible,
    /// <summary>클라우드에만 있어 열지 않은 파일.</summary>
    CloudOnly,
}

public sealed record ScannedBook
{
    public required string FullPath { get; init; }
    public required string Extension { get; init; }
    public required long Size { get; init; }
    public required DateTime LastWriteTimeUtc { get; init; }
    public required BookStatus Status { get; init; }
    /// <summary>상태의 이유. 정상이면 null.</summary>
    public string? Reason { get; init; }
    public BookMetadata Metadata { get; init; } = BookMetadata.Empty;

    public string FileName => Path.GetFileName(FullPath);
    public bool CanBeOrganized => Status is BookStatus.Ready or BookStatus.Protected or BookStatus.NotBook;
    public bool IncludedByDefault => Status is BookStatus.Ready or BookStatus.Protected;
}
