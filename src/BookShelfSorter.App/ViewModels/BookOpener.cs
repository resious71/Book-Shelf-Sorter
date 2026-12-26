using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace BookShelfSorter.App.ViewModels;

/// <summary>책이나 책이 있는 폴더를 연다(R61).</summary>
internal static class BookOpener
{
    /// <returns>열지 못한 이유. 열었으면 빈 문자열.</returns>
    public static string OpenFile(string path) => Start(path, path, "");
    public static string OpenFolder(string path) => Start(path, "explorer.exe", $"/select,\"{path}\"");

    private static string Start(string path, string file, string arguments)
    {
        if (!File.Exists(path)) return $"파일을 찾을 수 없습니다. {path}";
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose();
            return "";
        }
        catch (Win32Exception e)
        {
            return $"열 수 없습니다. 이 형식을 여는 프로그램이 있는지 확인해 주세요. {e.Message}";
        }
    }
}
