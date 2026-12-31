using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>백업과 복원(R65).</summary>
public sealed class BackupTests : IDisposable
{
    private const string SecretKey = "sk-ant-secret-1234567890";
    private readonly TempFolder _temp = new();
    private readonly SettingsStore _store;
    private readonly CorrectionStore _corrections;
    private readonly BackupService _service;

    public BackupTests()
    {
        _store = new SettingsStore(_temp.At("data"));
        _corrections = new CorrectionStore(_temp.At("data"));
        _service = new BackupService(_store, _corrections);
    }

    public void Dispose() => _temp.Dispose();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppSettings Mine { get; } = new()
    {
        Source = @"C:\내 비밀 폴더", Target = @"C:\정리", UseOnline = true, UseAi = true, WatchSource = true,
        Genres = [new GenreDefinition("소설", ["무협", "판타지"]) { FormerNames = ["이야기"], FormerSubGenres = new Dictionary<string, string> { ["무림"] = "무협" } }, new GenreDefinition("요리책", [])],
        Rules = [new ClassificationRule(RuleKind.Author, "김용", "소설", "무협"), new ClassificationRule(RuleKind.Keyword, "레시피", "요리책", null)],
    };

    private BookItem Book(string name)
    {
        var path = _temp.Write("src/" + name, SampleBooks.Epub("", ("body.txt", name)));
        var info = new FileInfo(path);
        return new BookItem(new ScannedBook { FullPath = path, Extension = ".epub", Size = info.Length, LastWriteTimeUtc = info.LastWriteTimeUtc, Status = BookStatus.Ready, Metadata = BookMetadata.Empty });
    }

    private string Backup(AppSettings? settings = null, string name = "backup.json")
    {
        var path = _temp.At(name);
        _service.Save(path, settings ?? Mine);
        return path;
    }

    private string State() => File.ReadAllText(_temp.At("data/settings.json")) + System.Text.Json.JsonSerializer.Serialize(_corrections.Export());

    [Fact]
    public void Backup_restores_genres_rules_and_corrections()
    {
        var (book, first, second) = (Book("책.epub"), Book("시리즈 1.epub"), Book("시리즈 2.epub"));
        _corrections.Save([book], null, "요리책", null);
        _corrections.Save([first, second], "시리즈", "소설", "무협");
        _corrections.SaveSeries([book], "묶은 이름", isRename: true);
        _corrections.FillHashes(Ct);
        var path = Backup();
        var saved = _corrections.Export();
        Assert.All(saved.Books, x => Assert.NotNull(x.Hash));

        var now = new AppSettings { Source = @"C:\지금", UseAi = false };
        _store.Save(now);
        _corrections.Remove([book, first, second]);
        var (restored, _) = _service.Restore(BackupService.Load(path), now);

        Assert.Equal(["소설", "요리책"], restored.Genres.Select(x => x.Name));
        Assert.Equal("무협", restored.Genres[0].FormerSubGenres["무림"]);
        Assert.Equal(Mine.Rules, restored.Rules);
        Assert.Equal(@"C:\지금", restored.Source); // 폴더와 동의는 복원하지 않는다.
        Assert.False(restored.UseOnline || restored.UseAi || restored.WatchSource);
        Assert.Equal(["소설", "요리책"], _store.Load().Genres.Select(x => x.Name));
        Assert.Equal(saved.Books, _corrections.Export().Books);
        Assert.Equal(saved.Series, _corrections.Export().Series);
        Assert.Equal(saved.Edits, _corrections.Export().Edits);

        // 복원한 뒤 파일을 옮겨도 내용으로 찾는다.
        File.Move(book.Book.FullPath, _temp.At("src/옮긴 책.epub"));
        var moved = new BookItem(book.Book with { FullPath = _temp.At("src/옮긴 책.epub") });
        Assert.Equal("요리책", _corrections.Find([moved], Ct)[moved].Genre);
    }

    [Fact]
    public void Current_settings_are_backed_up_before_restoring()
    {
        var book = Book("책.epub");
        var path = Backup();
        var now = new AppSettings { Rules = [new ClassificationRule(RuleKind.Keyword, "지금", "과학", null)] };
        _store.Save(now);
        _corrections.Save([book], null, "과학", "물리");
        var before = State();
        var (_, savedAs) = _service.Restore(BackupService.Load(path), now);
        Assert.NotEqual(before, State());
        Assert.Empty(_corrections.Export().Books);

        Assert.StartsWith(_service.AutomaticFolder, savedAs);
        _service.Restore(BackupService.Load(savedAs), _store.Load());
        Assert.Equal(before, State());
    }

    [Fact]
    public void Backup_has_no_keys_consent_or_folders()
    {
        var keys = new KeyStore(_temp.At("data"));
        foreach (var provider in Enum.GetValues<OnlineProvider>()) keys.Save(provider, SecretKey);
        _store.Save(Mine);
        var text = File.ReadAllText(Backup());
        var (_, savedAs) = _service.Restore(BackupService.Load(_temp.At("backup.json")), Mine);
        Assert.All(new[] { text, File.ReadAllText(savedAs) }, x =>
        {
            Assert.Contains("김용", x);
            foreach (var secret in new[] { SecretKey, "keys", "UseAi", "UseOnline", "내 비밀 폴더", Convert.ToBase64String(File.ReadAllBytes(_temp.At("data/keys.dat")))[..40] })
                Assert.DoesNotContain(secret, x, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>2단계로 만든 설정과 백업에는 기본 세부 장르를 한 번만 더하고, 사용자가 만든 이름은 그대로 둔다(R76).</summary>
    [Fact]
    public void Two_level_genres_get_details_once()
    {
        _store.Save(Mine with { Genres = [new("소설", ["판타지", "내 장르"])] });
        var path = _temp.At("data/settings.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"GenreLevels\"", "\"Ignored\""));
        var genre = _store.Load().Genres[0];
        Assert.Equal(["판타지", "내 장르"], genre.Parents);
        Assert.Equal(["아카데미물", "헌터·레이드물", "연예계물", "전문가물", "재벌·경영물", "영지·전쟁물", "정통 판타지", "현대 판타지", "퓨전 판타지", "게임 판타지"], genre.DetailsOf("판타지"));
        Assert.Empty(genre.DetailsOf("내 장르"));

        _store.Save(_store.Load() with { Genres = [new("소설", ["판타지", "내 장르"])] }); // 세부 장르를 모두 지움
        Assert.Empty(_store.Load().Genres[0].DetailsOf("판타지"));

        var backup = File.ReadAllText(Backup());
        File.WriteAllText(_temp.At("old.json"), backup.Replace("\"Version\": 3", "\"Version\": 1"));
        Assert.Contains(BackupService.Load(_temp.At("old.json")).Data.Genres, x => x.DetailsOf("판타지").Count == 10);
    }

    /// <summary>잘게 나누기 전의 설정과 백업에는 새 항목만 한 번 더하고, 지우거나 바꾼 항목은 그대로 둔다(R80).</summary>
    [Fact]
    public void Finer_genres_are_added_once_without_reviving_removed_ones()
    {
        IReadOnlyList<GenreDefinition> mine =
        [
            new("이야기", ["환상", "환상\\정통 판타지", "무협", "내 장르", "내 장르\\내 세부"]) { FormerNames = ["소설"], FormerSubGenres = new Dictionary<string, string> { ["판타지"] = "환상" } },
            new("만화", ["웹툰"]),
        ];
        _store.Save(Mine with { Genres = mine });
        var path = _temp.At("data/settings.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"GenreEdition\"", "\"Ignored\""));

        var genres = _store.Load().Genres;
        Assert.Equal(["이야기", "만화"], genres.Select(x => x.Name)); // 지운 장르
        Assert.Equal(["환상", "무협", "내 장르", "스포츠소설", "모험·밀리터리"], genres[0].Parents); // 지운 서브 장르
        Assert.Equal(["정통 판타지", "아카데미물"], genres[0].DetailsOf("환상").Take(2));
        Assert.DoesNotContain("게임 판타지", genres[0].DetailsOf("환상")); // 지운 세부 장르
        Assert.Empty(genres[0].DetailsOf("무협")); // 세부 장르를 쓰지 않는 서브 장르
        Assert.Equal(["내 세부"], genres[0].DetailsOf("내 장르"));
        Assert.Empty(genres[1].DetailsOf("웹툰")); // 사용자가 먼저 만든 이름
        Assert.Contains("그래픽노블", genres[1].Parents);

        _store.Save(_store.Load() with { Genres = mine });
        Assert.Equal(mine[0].SubGenres, _store.Load().Genres[0].SubGenres); // 다음부터는 더하지 않는다.
        _service.Save(_temp.At("backup2.json"), _store.Load());
        File.WriteAllText(_temp.At("old2.json"), File.ReadAllText(_temp.At("backup2.json")).Replace("\"Version\": 3", "\"Version\": 2"));
        Assert.Contains("스포츠소설", BackupService.Load(_temp.At("old2.json")).Data.Genres[0].Parents);
        Assert.DoesNotContain("스포츠소설", BackupService.Load(_temp.At("backup2.json")).Data.Genres[0].Parents);
    }

    [Fact]
    public void Backup_made_under_the_former_name_still_opens()
    {
        var text = File.ReadAllText(Backup());
        Assert.Contains("BookDen", text);
        File.WriteAllText(_temp.At("former.json"), text.Replace("BookDen", "Book Shelf Sorter"));
        Assert.Equal(Mine.Rules, BackupService.Load(_temp.At("former.json")).Data.Rules);
    }

    [Fact]
    public void Damaged_or_wrong_files_change_nothing()
    {
        _store.Save(Mine);
        _corrections.Save([Book("책.epub")], null, "요리책", null);
        var good = File.ReadAllText(Backup());
        var before = State();
        string[] bad =
        [
            "", "null", "[]", "{}", "이북이 아닌 글", good[..(good.Length / 2)], good.Replace("김용", "고룡"), good.Replace("\"Version\": 3", "\"Version\": 99"),
            good.Replace("BookDen", "다른 앱"), """{"App":"BookDen","Version":1,"Data":null}""", """{"App":"BookDen","Version":1,"Data":{"Genres":null}}""",
            File.ReadAllText(_temp.At("data/settings.json")),
        ];
        foreach (var text in bad)
        {
            File.WriteAllText(_temp.At("bad.json"), text);
            Assert.Throws<BackupException>(() => BackupService.Load(_temp.At("bad.json")));
        }
        File.WriteAllBytes(_temp.At("bad.json"), [0, 159, 146, 150, 255]);
        Assert.Throws<BackupException>(() => BackupService.Load(_temp.At("bad.json")));
        Assert.Throws<BackupException>(() => BackupService.Load(_temp.At("없는 파일.json")));
        Assert.Equal(before, State());
        Assert.False(Directory.Exists(_service.AutomaticFolder));
    }

    [Fact]
    public void Failure_while_restoring_keeps_everything()
    {
        var path = Backup();
        var now = new AppSettings { Rules = [new ClassificationRule(RuleKind.Keyword, "지금", "과학", null)] };
        _store.Save(now);
        _corrections.Save([Book("책.epub")], null, "과학", "물리");
        var before = State();
        var saved = _corrections.Export();
        Assert.Throws<IOException>(() => _corrections.Import(new SavedCorrections([], [], []), () => throw new IOException("저장 실패")));
        Assert.Equal(before, State());
        // 자동 백업을 만들 수 없으면 복원을 시작하지 않는다.
        File.WriteAllText(_service.AutomaticFolder, "폴더 자리에 있는 파일");
        Assert.ThrowsAny<IOException>(() => _service.Restore(BackupService.Load(path), now));
        Assert.Equal(before, State());
        Assert.Equal(saved.Books, _corrections.Export().Books);
    }

    [Fact]
    public void Description_shows_what_will_change()
    {
        var text = BackupService.Describe(BackupService.Load(Backup()), new AppSettings(), 3);
        Assert.Contains("생기는 장르: 요리책", text);
        Assert.Contains("없어지는 장르: ", text);
        Assert.Contains("분류 규칙: 지금 0개 → 백업 2개", text);
        Assert.Contains("직접 고친 책: 지금 3건 → 백업 0건", text);
        Assert.Equal("BookDen_백업_20261225_0930.json", BackupService.FileName(new DateTime(2026, 12, 25, 9, 30, 0)));
    }
}
