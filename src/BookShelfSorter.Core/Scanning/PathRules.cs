using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BookShelfSorter.Core.Scanning;

public static class PathRules
{
    /// <summary>문제가 없으면 null, 있으면 사용자에게 보여줄 이유를 돌려준다.</summary>
    public static string? CheckSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "소스 폴더를 지정해 주세요.";
        if (!Path.IsPathFullyQualified(source)) return "소스 폴더는 드라이브부터 전체 경로로 입력해 주세요.";
        return Directory.Exists(source) ? null : "소스 폴더를 찾을 수 없습니다.";
    }

    /// <summary>소스와 대상이 같거나 서로 포함된 폴더이면 이유를 돌려준다(R4).</summary>
    public static string? CheckPair(string source, string target)
    {
        if (!Path.IsPathFullyQualified(target)) return "대상 폴더는 드라이브부터 전체 경로로 입력해 주세요.";
        if (File.Exists(target)) return "대상 폴더 자리에 파일이 있습니다. 다른 폴더를 지정해 주세요.";
        var s = Resolve(source);
        var t = Resolve(target);
        if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase))
            return "소스와 대상이 같은 폴더입니다. 서로 다른 폴더를 지정해 주세요.";
        if (IsInside(t, s)) return "대상 폴더가 소스 폴더 안에 있습니다. 서로 겹치지 않는 폴더를 지정해 주세요.";
        if (IsInside(s, t)) return "소스 폴더가 대상 폴더 안에 있습니다. 서로 겹치지 않는 폴더를 지정해 주세요.";
        return null;
    }

    /// <summary><paramref name="path"/>가 <paramref name="folder"/>와 같거나 그 안에 있는지 확인한다.</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        var p = Normalize(path);
        var f = Normalize(folder);
        return string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || IsInside(p, f);
    }

    /// <summary>폴더 찾기 창을 열 위치(R81). 이전 폴더가 없어졌으면 가까운 상위 폴더, 그것도 없으면 최근에 쓴 폴더.</summary>
    /// <returns>알맞은 폴더가 없으면 null.</returns>
    public static string? FindStart(string current, IEnumerable<string> recent)
    {
        for (var folder = Clean(current); folder is not null; folder = Path.GetDirectoryName(folder))
            if (Directory.Exists(folder) && (folder == Clean(current) || Path.GetDirectoryName(folder) is not null)) return folder;
        return recent.Select(Clean).FirstOrDefault(Directory.Exists);

        static string? Clean(string path)
        {
            try { return path.Trim() is { Length: > 0 } text && Path.IsPathFullyQualified(text) ? Normalize(text) : null; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
        }
    }

    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    private static bool IsInside(string path, string folder)
    {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>바로 가기 폴더, 짧은 이름, 가상 드라이브를 실제 경로로 바꾼다. 아직 없는 폴더는 있는 상위 폴더까지만 바꾼다.</summary>
    internal static string Resolve(string path)
    {
        var full = Normalize(path);
        var missing = new Stack<string>();
        for (var current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current))
            {
                var real = GetFinalPath(current) ?? current;
                return Normalize(missing.Aggregate(real, Path.Combine));
            }
            missing.Push(Path.GetFileName(current));
        }
        return full;
    }

    private static string? GetFinalPath(string folder)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        using var handle = CreateFileW(folder, 0, shareAll, 0, openExisting, backupSemantics, 0);
        if (handle.IsInvalid) return null;
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) return null;
        var result = new StringBuilder().Append(buffer, 0, (int)length).ToString();
        if (result.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + result[8..];
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result[4..] : result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
