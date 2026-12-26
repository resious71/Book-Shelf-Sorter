using System.Data.Common;
using System.IO;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Scanning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>작업 기록의 한 줄.</summary>
public sealed class WorkRow(WorkItem item, WorkJob job)
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => item.FileName;
    public ResultKind Kind { get; } = WorkResults.KindOf(item, job);
    public string Result => WorkResults.Label(Kind);
    public string Tone => Kind switch
    {
        ResultKind.Shelved => "Good",
        ResultKind.Failed or ResultKind.NeedsCheck => "Bad",
        ResultKind.Unclassified or ResultKind.Duplicate or ResultKind.ShelfMove => "Caution",
        _ => "Normal",
    };
    /// <summary>사용자가 살펴볼 파일.</summary>
    public bool IsProblem => Kind is ResultKind.Failed or ResultKind.NeedsCheck or ResultKind.Skipped || item.Undo == UndoState.Failed;
    public string FileName => item.FileName;
    public string From => Shorten(item.From);
    public string Now => Shorten(item.CurrentPath);
    public string FromPath => item.From;
    public string NowPath => item.CurrentPath;

    private string Shorten(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var (name, root) = PathRules.IsSameOrInside(folder, job.Target) ? ("[대상]", job.Target) : ("[소스]", job.Source);
        return Path.GetRelativePath(root, folder) is var relative && relative == "." ? name : $"{name} {relative}";
    }
    public string Note => WorkResults.NoteOf(item);
}

public sealed partial class RecordFilter(string name, string tone, int count) : ObservableObject
{
    public string Name { get; } = name;
    public string Tone { get; } = tone;
    public int Count { get; } = count;
}

/// <summary>작업 하나의 결과 요약과 파일별 기록(R32, R38).</summary>
public sealed partial class WorkRecordViewModel : ObservableObject
{
    private readonly WorkJob _job;
    private readonly IReadOnlyList<WorkItem> _items;
    private readonly IReadOnlyList<WorkRow> _rows;

    public WorkRecordViewModel(WorkJob job, IReadOnlyList<WorkItem> items)
    {
        _job = job;
        _items = items;
        _rows = [.. items.Select(x => new WorkRow(x, job))];
        var counts = WorkResults.Count(job, items).ToDictionary(x => x.Kind);
        // 0권이어도 늘 보여줄 결과와, 있을 때만 보여줄 결과
        Summary = [.. new[]
        {
            (ResultKind.Shelved, true, "Good"), (ResultKind.Failed, true, "Bad"), (ResultKind.Duplicate, true, "Caution"), (ResultKind.Unclassified, true, "Caution"),
            (ResultKind.Skipped, true, "Normal"), (ResultKind.ShelfMove, false, "Caution"), (ResultKind.NeedsCheck, false, "Bad"), (ResultKind.NotRun, false, "Normal"), (ResultKind.Undone, false, "Source"),
        }.Where(x => x.Item2 && job.Undo is null || counts.ContainsKey(x.Item1)).Select(x =>
        {
            var (_, books, files) = counts.GetValueOrDefault(x.Item1);
            return new SummaryItem(WorkResults.Label(x.Item1), $"{books:N0}권{(files == books ? "" : $" (파일 {files:N0}개)")}", files == 0 ? "Normal" : x.Item3);
        })];
        Filters = [new("전체", "", _rows.Count), new("살펴볼 파일", "Bad", _rows.Count(x => x.IsProblem))];
        SelectedFilter = Filters[0];
    }

    public long JobId => _job.Id;
    public string Title => _job switch
    {
        { Undo: JobState.Finished } when _job.Done == _job.Undone => "모두 되돌렸습니다",
        { Undo: JobState.Finished } => "되돌렸지만 일부 파일은 그대로 두었습니다",
        { Undo: JobState.Cancelled } => "되돌리기를 취소했습니다",
        { IsUnfinished: true } => "아직 끝나지 않은 작업입니다",
        { State: JobState.Cancelled } => "작업을 취소했습니다",
        _ => "정리가 끝났습니다",
    };
    public string Details => $"{_job.StartedAt:yyyy-MM-dd HH:mm} {(IsReclassify ? $"재분류   {_job.Target}" : $"{(_job.IsCopy ? "복사" : "이동")}   {_job.Source} → {_job.Target}")}";
    private bool IsReclassify => _job.Source.Equals(_job.Target, StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<SummaryItem> Summary { get; }
    /// <summary>알림에 넣을 결과. 예: 성공 15권, 중복 1권</summary>
    public string ShortSummary => string.Join(", ", Summary.Where(x => !x.Value.StartsWith("0권", StringComparison.Ordinal)).Select(x => $"{x.Label} {x.Value}"));
    public IReadOnlyList<RecordFilter> Filters { get; }
    [ObservableProperty] public partial RecordFilter SelectedFilter { get; set; }
    [ObservableProperty] public partial IReadOnlyList<WorkRow> Rows { get; set; } = [];
    [ObservableProperty] public partial string Message { get; set; } = "";

    partial void OnSelectedFilterChanged(RecordFilter value) => Rows = value == Filters[0] ? _rows : [.. _rows.Where(x => x.IsProblem)];

    public string CsvName => $"BookShelfSorter_작업기록_{_job.StartedAt:yyyyMMdd_HHmm}.csv";

    public async Task ExportCsvAsync(string path)
    {
        try
        {
            await Task.Run(() =>
            {
                using var stream = File.Create(path);
                WorkCsv.Write(stream, _job, _items);
            });
            Message = $"CSV로 저장했습니다. {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = $"CSV 파일을 저장하지 못했습니다. Excel에서 열려 있으면 닫고 다시 시도해 주세요. {e.Message}";
        }
    }
}

/// <summary>지난 작업을 골라 보는 창.</summary>
public sealed partial class WorkHistoryViewModel(WorkJournal journal) : ObservableObject
{
    public IReadOnlyList<WorkJob> Jobs { get; private set; } = [];
    [ObservableProperty] public partial WorkJob? SelectedJob { get; set; }
    [ObservableProperty] public partial WorkRecordViewModel? Record { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";

    public async Task LoadAsync()
    {
        try
        {
            Jobs = await Task.Run(journal.List);
            OnPropertyChanged(nameof(Jobs));
            SelectedJob = Jobs.FirstOrDefault();
            if (Jobs.Count == 0) Message = "아직 실행한 작업이 없습니다.";
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Message = $"작업 기록을 읽지 못했습니다. {e.Message}";
        }
    }

    async partial void OnSelectedJobChanged(WorkJob? value)
    {
        Record = null;
        if (value is null) return;
        try
        {
            var record = await Task.Run(() => new WorkRecordViewModel(value, journal.Items(value.Id)));
            if (SelectedJob == value) Record = record;
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Message = $"작업 기록을 읽지 못했습니다. {e.Message}";
        }
    }
}
