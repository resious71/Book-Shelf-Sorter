using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace BookShelfSorter.Tests;

/// <summary>앱에 넣는 도움말의 글과 사진이 서로 맞는지 확인한다(R70).</summary>
public class HelpTests
{
    private static string Folder([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src", "BookShelfSorter.App", "Assets", "Help"));

    [Fact]
    public void Every_picture_in_help_exists_and_every_file_is_used()
    {
        var text = File.ReadAllText(Path.Combine(Folder(), "help.md"));
        var used = Regex.Matches(text, @"^!\[.+\]\((\S+)\)\r?$", RegexOptions.Multiline).Select(x => x.Groups[1].Value).Order().ToList();
        var files = Directory.GetFiles(Folder(), "*.png").Select(x => Path.GetFileNameWithoutExtension(x)!).Order().ToList();
        Assert.Equal(files, used);
        byte[] png = [0x89, 0x50, 0x4E, 0x47];
        Assert.All(files, x => Assert.Equal(png, File.ReadAllBytes(Path.Combine(Folder(), x + ".png"))[..4]));
    }

    [Fact]
    public void Marks_and_steps_are_numbered_from_one()
    {
        var expected = 1;
        foreach (var line in File.ReadLines(Path.Combine(Folder(), "help.md")))
        {
            var number = Regex.Match(line, @"^(?:\((\d+)\)|(\d+)\.) ");
            if (!number.Success)
            {
                expected = 1;
                continue;
            }
            Assert.True(int.Parse(number.Groups[1].Value + number.Groups[2].Value) == expected++, line);
        }
    }
}
