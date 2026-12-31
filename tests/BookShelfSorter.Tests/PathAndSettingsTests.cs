using System.Diagnostics;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

public sealed class PathAndSettingsTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("책", "책", true)]
    [InlineData("책", "책\\정리", true)]
    [InlineData("책\\새책", "책", true)]
    [InlineData("책", "책2", false)]
    [InlineData("책", "서재", false)]
    public void Overlapping_folders_are_blocked(string source, string target, bool blocked)
    {
        var s = _temp.Folder(source);
        var t = _temp.At(target); // 대상은 아직 없는 폴더일 수 있다.
        Assert.Equal(blocked, PathRules.CheckPair(s, t) is not null);
        Assert.Equal(blocked, PathRules.CheckPair(s.ToUpperInvariant() + "\\", t) is not null);
    }

    [Fact]
    public void Overlap_through_a_linked_folder_is_blocked()
    {
        var real = _temp.Folder("진짜");
        var link = _temp.At("링크");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, real]) { CreateNoWindow = true })!)
            process.WaitForExit();
        try { Assert.NotNull(PathRules.CheckPair(real, Path.Combine(link, "새 폴더"))); }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("책")]
    [InlineData("Z:\\없는 폴더\\책")]
    public void Bad_source_is_explained(string source) => Assert.NotNull(PathRules.CheckSource(source));

    [Fact]
    public void Settings_survive_a_round_trip_and_keep_korean_readable()
    {
        var store = new SettingsStore(_temp.At("data"));
        store.Save(new AppSettings { Source = "D:\\책", IncludeSubfolders = false, ExcludedFolders = ["D:\\책\\제외"], ShelfCovers = ShelfCoverSize.ExtraLarge, ShelfOrder = ShelfOrder.Read, ReadingGoalMinutes = 30, ReadingGoalBooks = 24 });
        var loaded = store.Load();
        Assert.Equal("D:\\책", loaded.Source);
        Assert.False(loaded.IncludeSubfolders);
        Assert.Equal(ShelfCoverSize.ExtraLarge, loaded.ShelfCovers);
        Assert.Equal((ShelfOrder.Read, 30, 24), (loaded.ShelfOrder, loaded.ReadingGoalMinutes, loaded.ReadingGoalBooks));
        Assert.Equal(ShelfCoverSize.Normal, new AppSettings().ShelfCovers); // 처음에는 지금까지의 크기다.
        Assert.Equal(["D:\\책\\제외"], loaded.ExcludedFolders);
        Assert.Contains("책", File.ReadAllText(_temp.At("data/settings.json")));
    }

    [Fact]
    public void Damaged_settings_are_kept_aside()
    {
        _temp.Write("data/settings.json", "{잘못된"u8.ToArray());
        Assert.Equal("", new SettingsStore(_temp.At("data")).Load().Source);
        Assert.Single(Directory.GetFiles(_temp.At("data"), "settings.damaged-*"));
    }

    [Fact]
    public void Recent_folders_are_unique_and_limited()
    {
        IReadOnlyList<string> recent = [];
        for (var i = 0; i < 15; i++) recent = AppSettings.AddRecent(recent, $"D:\\{i}");
        recent = AppSettings.AddRecent(recent, "d:\\12");
        Assert.Equal(AppSettings.MaxRecent, recent.Count);
        Assert.Equal("d:\\12", recent[0]);
        Assert.Single(recent, x => x.EndsWith("12"));
    }

    /// <summary>폴더 찾기는 이전 폴더, 가까운 상위 폴더, 최근 폴더 순서로 연다(R81).</summary>
    [Fact]
    public void Folder_dialog_starts_where_it_was_last_opened()
    {
        using var temp = new TempFolder();
        temp.Folder("책/안쪽");
        temp.Folder("최근");
        var (book, recent) = (Path.GetFullPath(temp.At("책")), Path.GetFullPath(temp.At("최근")));
        Assert.Equal(Path.Combine(book, "안쪽"), PathRules.FindStart(temp.At("책/안쪽") + @"\", [recent]));
        Assert.Equal(book, PathRules.FindStart(temp.At("책/지운 폴더/더 안쪽"), [recent]));
        Assert.Equal(recent, PathRules.FindStart("", [temp.At("없음"), recent]));
        Assert.Equal(recent, PathRules.FindStart("쓰다 만 글", [recent]));
        Assert.Null(PathRules.FindStart("", []));
    }
}
