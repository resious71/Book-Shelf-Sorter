using System.IO;
using System.Windows.Media;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

public enum SimilarChoice { Shelve, ToDuplicates, Leave }

/// <summary>비교할 파일 하나.</summary>
/// <param name="row">이번 목록의 책. 대상 폴더에 이미 있어 보여주기만 하는 책이면 null.</param>
public sealed partial class SimilarFile(BookItem item, BookRow? row, string place, string group, SimilarChoice choice) : ObservableObject
{
    public BookRow? Row { get; } = row;
    public bool CanChoose => Row is not null;
    public bool IsShelved => Row is null;
    public string FileName => item.Book.FileName;
    public string Place { get; } = place;
    public string SizeText => BookRow.FormatSize(item.Book.Size);
    public string DateText => item.Book.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Authors => string.Join(", ", item.DisplayAuthors);
    /// <summary>크기나 날짜가 묶음에서 가장 크거나 최근이면 알려 준다.</summary>
    public string Remark { get; init; } = "";
    /// <summary>라디오 단추를 파일마다 따로 묶는 이름.</summary>
    public string GroupName { get; } = group;
    public bool HasNoCover => Cover is null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoCover))] public partial ImageSource? Cover { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsShelve), nameof(IsToDuplicates), nameof(IsLeave))] public partial SimilarChoice Choice { get; set; } = choice;

    public bool IsShelve { get => Choice == SimilarChoice.Shelve; set { if (value) Choice = SimilarChoice.Shelve; } }
    public bool IsToDuplicates { get => Choice == SimilarChoice.ToDuplicates; set { if (value) Choice = SimilarChoice.ToDuplicates; } }
    public bool IsLeave { get => Choice == SimilarChoice.Leave; set { if (value) Choice = SimilarChoice.Leave; } }

    public async Task LoadCoverAsync(CancellationToken ct) => Cover = await CoverImage.LoadAsync(item.Book, ct);
}

public sealed record SimilarBookGroup(string Title, IReadOnlyList<SimilarFile> Files);

/// <summary>유사 중복을 나란히 비교해 고른다(R64). 고른 내용은 목록에만 반영하고 파일은 옮기지 않는다.</summary>
public sealed class SimilarViewModel
{
    public SimilarViewModel(MovePlan plan, IEnumerable<BookRow> rows, IReadOnlySet<string> toDuplicates)
    {
        var listed = rows.Where(x => !x.IsShelved).ToDictionary(x => x.Book.FullPath, StringComparer.OrdinalIgnoreCase);
        var number = 0;
        Groups = [.. plan.Similar.Select(group =>
        {
            var (largest, newest) = (group.Books.Max(x => x.Book.Size), group.Books.Max(x => x.Book.LastWriteTimeUtc));
            var (smallest, oldest) = (group.Books.Min(x => x.Book.Size), group.Books.Min(x => x.Book.LastWriteTimeUtc));
            return new SimilarBookGroup(group.Title, [.. group.Books.Select(x =>
            {
                var path = x.Book.FullPath;
                var row = listed.GetValueOrDefault(path);
                var place = row?.CurrentPlace ?? $"[대상] {Path.GetRelativePath(plan.Target, Path.GetDirectoryName(path)!)}";
                var remarks = new[] { x.Book.Size == largest && largest != smallest ? "가장 큼" : "", x.Book.LastWriteTimeUtc == newest && newest != oldest ? "가장 최근" : "" };
                return new SimilarFile(x, row, place, $"similar{number++}", toDuplicates.Contains(path) ? SimilarChoice.ToDuplicates : SimilarChoice.Shelve)
                {
                    Remark = string.Join(" · ", remarks.Where(r => r.Length > 0)),
                };
            })]);
        })];
    }

    public IReadOnlyList<SimilarBookGroup> Groups { get; }
    public string Heading => $"내용이 다른 비슷한 책 {Groups.Count:N0}묶음";
}
