using System.Diagnostics;

namespace BookShelfSorter.Core.Progress;

/// <param name="Total">전체 개수를 아직 모르면 null.</param>
public sealed record JobProgress(string Stage, int Done, int? Total, string? CurrentFile, TimeSpan? Remaining)
{
    /// <summary>크기까지 헤아린 진행 비율(0~1). 없으면 개수로 계산한다.</summary>
    public double? Fraction { get; init; }
}

/// <summary>여러 스레드에서 보고해도 초당 10회까지만 전달하고, 남은 시간을 계산한다.</summary>
public sealed class ProgressReporter(IProgress<JobProgress>? target)
{
    private const long IntervalMs = 100;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _gate = new();
    private long _lastReport = -IntervalMs;
    private TimeSpan _stageStart;
    private string _stage = "";
    private int? _total;

    public void StartStage(string stage, int? total)
    {
        lock (_gate)
        {
            _stage = stage;
            _total = total;
            _stageStart = _clock.Elapsed;
            _lastReport = _clock.ElapsedMilliseconds;
            target?.Report(new JobProgress(stage, 0, total, null, null));
        }
    }

    /// <summary>일시정지한 시간은 남은 시간 계산에서 뺀다.</summary>
    public void Exclude(TimeSpan paused)
    {
        lock (_gate) _stageStart += paused;
    }

    public void Report(int done, string? currentFile, double? fraction = null)
    {
        if (target is null) return;
        lock (_gate)
        {
            var now = _clock.ElapsedMilliseconds;
            if (now - _lastReport < IntervalMs && done != _total) return;
            _lastReport = now;
            var remaining = _total is { } total ? fraction is { } f ? EstimateRemaining(_clock.Elapsed - _stageStart, f) : EstimateRemaining(_clock.Elapsed - _stageStart, done, total) : null;
            target.Report(new JobProgress(_stage, done, _total, currentFile, remaining) { Fraction = fraction });
        }
    }

    public static TimeSpan? EstimateRemaining(TimeSpan elapsed, double fraction)
    {
        if (fraction >= 1) return TimeSpan.Zero;
        if (fraction < 0.01 || elapsed < TimeSpan.FromSeconds(2)) return null;
        return TimeSpan.FromTicks((long)(elapsed.Ticks / fraction * (1 - fraction)));
    }

    /// <summary>처음에는 추정이 크게 흔들리므로 2초와 20개가 지난 뒤부터 계산한다.</summary>
    public static TimeSpan? EstimateRemaining(TimeSpan elapsed, int done, int total)
    {
        if (done >= total) return TimeSpan.Zero;
        if (done < 20 || elapsed < TimeSpan.FromSeconds(2)) return null;
        return TimeSpan.FromTicks((long)(elapsed.Ticks / (double)done * (total - done)));
    }
}
