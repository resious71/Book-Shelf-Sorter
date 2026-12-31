using BookShelfSorter.Core.Progress;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>탭 하나의 진행 상태(R29, R59).</summary>
public sealed partial class JobViewModel(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; }
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial string Text { get; set; } = "대기 중";
    [ObservableProperty] public partial string CurrentFile { get; set; } = "";

    public void Start()
    {
        IsPaused = false;
        IsRunning = true;
        IsIndeterminate = true;
        Percent = 0;
        Text = "준비 중";
        CurrentFile = "";
    }

    public void Update(JobProgress progress)
    {
        if (!IsRunning) return; // 끝난 뒤 늦게 도착한 보고는 무시한다.
        _last = progress;
        IsIndeterminate = progress.Total is null;
        CurrentFile = progress.CurrentFile ?? "";
        var stage = progress.Detail.Length > 0 ? $"{progress.Stage} · {progress.Detail}" : progress.Stage;
        if (progress.Total is { } total)
        {
            Percent = total == 0 ? 100 : 100 * (progress.Fraction ?? (double)progress.Done / total);
            Text = $"{(IsPaused ? "일시정지" : stage)}  {progress.Done:N0} / {total:N0}권 ({Math.Floor(Percent):0}%){(IsPaused ? "" : RemainingText(progress.Remaining))}";
        }
        else
        {
            Text = $"{stage}  {progress.Done:N0}개";
        }
    }

    private JobProgress? _last;

    public void SetPaused(bool value)
    {
        IsPaused = value;
        if (_last is not null) Update(_last with { Remaining = null });
    }

    public void Finish(string text, bool completed)
    {
        IsRunning = IsPaused = false;
        _last = null;
        IsIndeterminate = false;
        if (completed) Percent = 100;
        Text = text;
        CurrentFile = "";
    }

    private static string RemainingText(TimeSpan? remaining) => remaining switch
    {
        null => "",
        { TotalSeconds: < 1 } => "",
        { TotalMinutes: < 1 } time => $"  약 {Math.Ceiling(time.TotalSeconds):0}초 남음",
        { TotalHours: < 1 } time => $"  약 {Math.Ceiling(time.TotalMinutes):0}분 남음",
        { } time => $"  약 {(int)time.TotalHours}시간 {time.Minutes}분 남음",
    };
}
