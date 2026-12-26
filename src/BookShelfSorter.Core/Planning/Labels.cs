using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Planning;

/// <summary>화면과 CSV에 함께 쓰는 짧은 말.</summary>
public static class Labels
{
    public static string Status(BookStatus status) => status switch
    {
        BookStatus.Ready => "정상",
        BookStatus.Protected => "암호·DRM",
        BookStatus.NotBook => "제외(의심)",
        BookStatus.Damaged => "손상",
        BookStatus.Inaccessible => "접근 불가",
        BookStatus.CloudOnly => "클라우드 전용",
        _ => status.ToString(),
    };

    public static string ConfidenceOf(Classification.Classification value) => value switch
    {
        { Source: ClassificationSource.Manual } => "직접 수정",
        { Confidence: Confidence.High } => "높음",
        { Confidence: Confidence.Medium } => "보통",
        { Confidence: Confidence.Low } => "낮음",
        _ => "미분류",
    };

    public static string Kind(PlannedMove move) => move switch
    {
        { Kind: MoveKind.Shelve, IsRenamed: true } => "번호 붙임",
        { Kind: MoveKind.Shelve } => "이동",
        { Kind: MoveKind.Duplicate } => "중복",
        { Kind: MoveKind.Reshelve, IsRenamed: true } => "번호 붙임",
        { Kind: MoveKind.Reshelve } => "이동",
        { Kind: MoveKind.Keep } => "그대로",
        { Kind: MoveKind.Left } => "남김",
        { Kind: MoveKind.ShelfMove } => "기존 책 이동",
        { Kind: MoveKind.Blocked } => "옮길 수 없음",
        _ => "건너뜀",
    };
}
