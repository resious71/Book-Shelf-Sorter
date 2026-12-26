using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

public abstract record HelpBlock;
public sealed record HelpParagraph(string Text) : HelpBlock;
public sealed record HelpHeading(string Text) : HelpBlock;
public sealed record HelpBullet(string Text) : HelpBlock;
/// <param name="IsMark">사진 속의 번호를 설명하면 true, 차례대로 따라 하는 순서면 false.</param>
public sealed record HelpNumber(string Number, string Text, bool IsMark) : HelpBlock;
public sealed record HelpTip(string Text, bool IsWarning) : HelpBlock;
public sealed record HelpPicture(string Caption, BitmapImage Image) : HelpBlock;
public sealed record HelpTopic(string Group, string Title, SymbolRegular Icon, IReadOnlyList<HelpBlock> Blocks)
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Title;
}

/// <summary>앱에 들어 있는 도움말(R70). Assets/Help/help.md의 글과 같은 폴더의 사진을 읽는다.</summary>
public static class HelpContent
{
    private const string Folder = "pack://application:,,,/Assets/Help/";

    public static IReadOnlyList<HelpTopic> Load()
    {
        var topics = new List<HelpTopic>();
        var blocks = new List<HelpBlock>();
        var group = "";
        using var reader = new StreamReader(Application.GetResourceStream(new Uri(Folder + "help.md")).Stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal)) group = line[3..];
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                var parts = line[2..].Split(" | ");
                topics.Add(new HelpTopic(group, parts[0], Enum.Parse<SymbolRegular>(parts[1]), blocks = []));
            }
            else blocks.Add(Parse(line));
        }
        return topics;
    }

    private static HelpBlock Parse(string line)
    {
        if (line.StartsWith("### ", StringComparison.Ordinal)) return new HelpHeading(line[4..]);
        if (line.StartsWith("- ", StringComparison.Ordinal)) return new HelpBullet(line[2..]);
        if (line.StartsWith("> ", StringComparison.Ordinal)) return new HelpTip(line[2..], IsWarning: false);
        if (line.StartsWith("! ", StringComparison.Ordinal)) return new HelpTip(line[2..], IsWarning: true);
        if (line.StartsWith("![", StringComparison.Ordinal))
        {
            var middle = line.IndexOf("](", StringComparison.Ordinal);
            return new HelpPicture(line[2..middle], LoadImage(line[(middle + 2)..^1]));
        }
        if (line[0] == '(' && line.IndexOf(") ", StringComparison.Ordinal) is var end and > 0) return new HelpNumber(line[1..end], line[(end + 2)..], IsMark: true);
        if (char.IsAsciiDigit(line[0]) && line.IndexOf(". ", StringComparison.Ordinal) is var dot and > 0) return new HelpNumber(line[..dot], line[(dot + 2)..], IsMark: false);
        return new HelpParagraph(line);
    }

    private static BitmapImage LoadImage(string name)
    {
        // 화면에 나올 때 읽어, 도움말을 열지 않으면 메모리를 쓰지 않는다.
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnDemand;
        image.CreateOptions = BitmapCreateOptions.DelayCreation;
        image.UriSource = new Uri($"{Folder}{name}.png");
        image.EndInit();
        return image;
    }
}

/// <summary>[단추 이름]을 굵게 보여주는 글.</summary>
public sealed class HelpText : System.Windows.Controls.TextBlock
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(HelpText),
        new PropertyMetadata("", (x, e) => ((HelpText)x).Fill((string)e.NewValue)));

    public string Source
    {
        get => (string)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private void Fill(string text)
    {
        Inlines.Clear();
        for (var i = 0; i < text.Length;)
        {
            var open = text.IndexOf('[', i);
            var close = open < 0 ? -1 : text.IndexOf(']', open);
            if (close < 0 || char.IsAsciiDigit(text[open + 1])) // '책 [2].epub'의 번호는 단추가 아니다.
            {
                var end = close < 0 ? text.Length : close + 1;
                Inlines.Add(new Run(text[i..end]));
                i = end;
                continue;
            }
            Inlines.Add(new Run(text[i..open]));
            Inlines.Add(new Run(text[open..(close + 1)]) { FontWeight = FontWeights.SemiBold });
            i = close + 1;
        }
    }
}
