using System.Runtime.InteropServices;

namespace BookShelfSorter.Core.Execution;

internal static class RecycleBin
{
    /// <summary>
    /// 창을 띄우지 않고 휴지통으로 보낸다. 휴지통이 없는 드라이브에서는 Windows가 바로 지울 수 있으므로,
    /// 원본이 같은 내용으로 남아 있는 복사본에만 쓴다.
    /// </summary>
    public static void Send(string path) => Send(path, 0);

    /// <summary>휴지통에 넣지 못하고 바로 지워야 하면 Windows가 사용자에게 묻는다. 거절하면 지우지 않는다.</summary>
    public static void SendOrAsk(string path) => Send(path, 0x4000);

    /// <summary>네트워크 드라이브와 USB 메모리에는 휴지통이 없다.</summary>
    public static bool IsAvailable(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)) is { Length: > 0 } root && !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Fixed; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Send(string path, ushort more)
    {
        const uint delete = 3;
        const ushort silent = 4, noConfirmation = 0x10, allowUndo = 0x40, noErrorUi = 0x400;
        var operation = new FileOperation { Function = delete, From = path + "\0\0", Flags = (ushort)(silent | noConfirmation | allowUndo | noErrorUi | more) };
        var error = SHFileOperationW(ref operation);
        if (error != 0 || operation.Aborted) throw new MoveRefusedException($"휴지통으로 보낼 수 없음 (오류 {error})");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Mappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);
}
