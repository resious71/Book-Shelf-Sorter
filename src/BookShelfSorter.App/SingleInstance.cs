using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BookShelfSorter.App;

/// <summary>같은 설정 폴더로는 앱을 하나만 실행한다.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _waiting;

    public SingleInstance(string dataDirectory)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDirectory.TrimEnd('\\').ToUpperInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\BookShelfSorter-{key}", out var isFirst);
        IsFirst = isFirst;
    }

    public bool IsFirst { get; }

    public void ShowFirst()
    {
        AllowSetForegroundWindow(-1); // 먼저 실행한 앱이 창을 앞으로 가져올 수 있게 한다.
        _show.Set();
    }

    public void Listen(Action show) => _waiting = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _waiting?.Unregister(null);
        _show.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
