namespace BookShelfSorter.Core.Execution;

public enum StopKind
{
    None,
    /// <summary>여기까지로 작업을 끝낸다.</summary>
    Cancel,
    /// <summary>끝내지 않고 멈춘다. 다음에 이어서 할 수 있다.</summary>
    Suspend,
}

/// <summary>실행 중인 작업을 일시정지, 재개, 중단한다(R30).</summary>
public sealed class RunControl
{
    private readonly ManualResetEventSlim _go = new(true);
    private volatile StopKind _stop;

    public StopKind Stop => _stop;
    public bool IsPaused => !_go.IsSet;

    public void Pause()
    {
        if (_stop == StopKind.None) _go.Reset();
    }

    public void Resume() => _go.Set();

    public void RequestStop(StopKind kind)
    {
        _stop = kind;
        _go.Set();
    }

    /// <summary>일시정지 중이면 기다리고, 중단을 요청했으면 <see cref="OperationCanceledException"/>을 던진다.</summary>
    internal void Check(Action? beforeWait, Action<TimeSpan>? afterWait)
    {
        if (!_go.IsSet)
        {
            beforeWait?.Invoke();
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            _go.Wait();
            afterWait?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(started));
        }
        if (_stop != StopKind.None) throw new OperationCanceledException();
    }
}
