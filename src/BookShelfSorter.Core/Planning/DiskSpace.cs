using System.Runtime.InteropServices;
using BookShelfSorter.Core.Scanning;

namespace BookShelfSorter.Core.Planning;

/// <param name="Required">대상 드라이브에 새로 필요한 크기. 같은 드라이브 안에서 옮기면 0이다.</param>
/// <param name="Available">확인하지 못하면 null.</param>
public sealed record SpaceCheck(long Required, long? Available)
{
    public bool IsEnough => Available is null || Required <= Available;
}

public static class DiskSpace
{
    /// <summary>드라이브 문자뿐 아니라 폴더에 연결한 드라이브와 네트워크 폴더도 구분한다.</summary>
    public static bool IsSameVolume(string a, string b) =>
        Volume(a) is { } x && Volume(b) is { } y && x.Equals(y, StringComparison.OrdinalIgnoreCase);

    public static long? Available(string folder) =>
        GetDiskFreeSpaceExW(WithSeparator(ExistingPart(folder)), out var free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : null;

    /// <summary>계획대로 옮길 때 대상 드라이브에 더 필요한 크기. 복사하면 중복은 빼고, 같은 드라이브에서도 공간이 든다(R25, R37).</summary>
    public static SpaceCheck Check(string source, string target, IEnumerable<PlannedMove> moves, bool isCopy)
    {
        var required = !isCopy && IsSameVolume(source, target) ? 0
            : moves.Where(x => x.Kind == MoveKind.Shelve || !isCopy && x.Kind == MoveKind.Duplicate).Sum(x => x.File.Size);
        return new SpaceCheck(required, Available(target));
    }

    private static string? Volume(string folder)
    {
        var buffer = new char[1024];
        if (!GetVolumePathNameW(PathRules.Resolve(ExistingPart(folder)), buffer, (uint)buffer.Length)) return null;
        return new string(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0')));
    }

    private static string ExistingPart(string folder)
    {
        var current = PathRules.Normalize(folder);
        while (!Directory.Exists(current) && Path.GetDirectoryName(current) is { } parent) current = parent;
        return current;
    }

    private static string WithSeparator(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string folder, out ulong available, out ulong total, out ulong free);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, [Out] char[] volume, uint length);
}
