using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BookShelfSorter.Core.Execution;

/// <summary>작업하는 동안 절전 모드로 들어가지 않게 한다(R62). 화면은 꺼질 수 있다.</summary>
public sealed class KeepAwake : IDisposable
{
    private const int SystemRequired = 1;
    private readonly SafeFileHandle _request;

    public KeepAwake(string reason)
    {
        var context = new ReasonContext { Flags = 1, Reason = reason };
        _request = PowerCreateRequest(ref context);
        IsActive = !_request.IsInvalid && PowerSetRequest(_request, SystemRequired);
    }

    /// <summary>막지 못해도 작업은 계속한다.</summary>
    public bool IsActive { get; private set; }

    public void Dispose()
    {
        if (IsActive) PowerClearRequest(_request, SystemRequired);
        IsActive = false;
        _request.Dispose();
    }

    // 실제 구조체의 합집합 부분이 더 크므로 크기를 맞춘다.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
        public nint Unused1;
        public nint Unused2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, int type);
}
