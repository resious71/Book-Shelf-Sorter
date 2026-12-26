using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Planning;

public enum MoveKind
{
    /// <summary>새 책을 장르 폴더나 미분류에 넣는다.</summary>
    Shelve,
    /// <summary>내용이 같은 책이 있어 중복 폴더로 옮긴다.</summary>
    Duplicate,
    /// <summary>대상 폴더에 있던 앞 권을 새 시리즈 폴더로 옮긴다(R21).</summary>
    ShelfMove,
    /// <summary>옮길 자리를 만들 수 없어 그대로 둔다.</summary>
    Blocked,
    /// <summary>제외했거나, 손상되었거나, 접근할 수 없어 그대로 둔다.</summary>
    Skipped,
    /// <summary>다시 분류한 책을 새 위치로 옮긴다(R4).</summary>
    Reshelve,
    /// <summary>다시 분류했지만 이미 맞는 위치에 있다.</summary>
    Keep,
    /// <summary>장르를 찾은 책만 정리하기로 해서, 미분류를 소스 폴더에 남긴다(R77).</summary>
    Left,
}

/// <param name="To">대상 폴더를 기준으로 한 상대 경로. 옮기지 않으면 null.</param>
/// <param name="Book">분류 결과. 분류하지 않은 파일이면 null.</param>
/// <param name="Note">사용자에게 보여줄 설명.</param>
public sealed record PlannedMove(ScannedBook File, MoveKind Kind, string? To, ClassifiedBook? Book, string? Note)
{
    /// <summary>이름이 겹쳐 [2] 같은 번호를 붙였는지 여부(R17).</summary>
    public bool IsRenamed { get; init; }
    /// <summary>중복이면 남기는 파일.</summary>
    public string? Original { get; init; }
    public string? ToFolder => To is null ? null : Path.GetDirectoryName(To);
}

/// <summary>무엇을 어디로 옮길지 정한 결과. 시뮬레이션과 실제 작업이 함께 쓴다.</summary>
/// <param name="Moves">옮기는 순서. 기존 책의 이동이 먼저 온다.</param>
public sealed record MovePlan(string Source, string Target, IReadOnlyList<PlannedMove> Moves, SpaceCheck Space)
{
    /// <summary>내용이 달라 자동으로 정하지 않은 유사 중복(R64).</summary>
    public IReadOnlyList<SimilarGroup> Similar { get; init; } = [];
    /// <summary>대상 폴더 안에서 다시 분류하는 계획인지 여부.</summary>
    public bool IsReclassify => IsSameFolder(Source, Target);
    internal static bool IsSameFolder(string a, string b) => PathRules.Normalize(a).Equals(PathRules.Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 분류가 끝나 먼저 옮겨도 되는 책(R31). 미분류, 확인 필요, 아직 고르지 않은 유사 중복과 그 책의 사본은 남긴다.
    /// </summary>
    public IReadOnlyList<ClassifiedBook> FindSettled(IReadOnlySet<string> toDuplicates)
    {
        var undecided = Similar.Select(x => x.Books.Where(b => !toDuplicates.Contains(b.Book.FullPath)).ToList()).Where(x => x.Count > 1)
            .SelectMany(x => x).Select(x => x.Book.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var settled = Moves.Where(x => x is { Kind: MoveKind.Shelve, Book: { NeedsReview: false, Classification.Genre: not null } } && !undecided.Contains(x.File.FullPath))
            .Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = Moves.Where(x => x.Kind != MoveKind.ShelfMove).Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Moves.Where(x => settled.Contains(x.File.FullPath) ||
                x.Kind == MoveKind.Duplicate && (x.Original is null || settled.Contains(x.Original) || !listed.Contains(x.Original)))
            .Select(x => x.Book!)];
    }

    /// <summary>실행하면 옮길 파일.</summary>
    public IEnumerable<PlannedMove> Movable => Moves.Where(x => x.To is not null);

    /// <summary>같은 책의 여러 형식은 한 권으로 센다(R19).</summary>
    public int CountBooks(Func<PlannedMove, bool> filter) => Moves.Where(filter).Select(BookKey).Distinct().Count();

    internal static object BookKey(PlannedMove move) => move.Book is { } book
        ? (book.Group, Title: book.Item.Volume is null && book.SeriesEdited ? book.Item.FileTitleKey : "", book.Item.Volume?.Identity, move.ToFolder)
        : StemKey(move.ToFolder ?? "", move.File.FileName);

    internal static object StemKey(string folder, string fileName) => (folder.ToUpperInvariant(), TextKey.ForTitle(Path.GetFileNameWithoutExtension(fileName)));

    /// <summary>계획을 만든 뒤 바뀌었거나 사라진 파일(R48).</summary>
    public static IReadOnlyList<ScannedBook> FindChanged(IEnumerable<ScannedBook> files, CancellationToken ct) =>
        [.. files.AsParallel().AsOrdered().WithCancellation(ct).Where(x =>
        {
            var now = new FileInfo(x.FullPath);
            return !now.Exists || now.Length != x.Size || now.LastWriteTimeUtc != x.LastWriteTimeUtc;
        })];
}
