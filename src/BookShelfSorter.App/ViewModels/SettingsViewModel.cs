using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using BookShelfSorter.Core.Ai;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

/// <param name="original">설정을 열 때의 이름. 새로 추가했으면 null.</param>
public sealed partial class GenreNode(string name, string? original) : ObservableObject
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Name;
    [ObservableProperty] public partial string Name { get; set; } = name;
    public string? Original { get; } = original;
    /// <summary>한 단계 아래의 장르. 장르에는 서브 장르, 서브 장르에는 세부 장르가 들어간다.</summary>
    public ObservableCollection<GenreNode> SubGenres { get; } = [];
    /// <summary>설정에 저장하는 모양의 서브 장르와 세부 장르(R76).</summary>
    public IEnumerable<string> Paths => SubGenres.SelectMany(x => x.SubGenres.Select(d => PathOf(x.Name, d.Name)).Prepend(x.Name));
    public static string PathOf(string subGenre, string detail) => subGenre + GenreCatalog.Separator + detail;
    public IReadOnlyList<string> FormerNames { get; init; } = [];

    /// <summary>이번에 바꾼 이름까지 더한 이전 이름들.</summary>
    public IReadOnlyList<string> AllFormerNames => [.. FormerNames.Append(Original ?? Name).Where(x => x != Name).Distinct()];
}

public sealed record AiModelOption(AiModel Model)
{
    public string Name => string.Create(CultureInfo.InvariantCulture, $"{Model.Name}  (100만 토큰당 입력 ${Model.InputPrice:0.##}, 출력 ${Model.OutputPrice:0.##})");
}

public sealed record CoverSizeChoice(ShelfCoverSize Size, string Name);

public sealed record RuleKindChoice(RuleKind Kind, string Name);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;

    public SettingsViewModel(AppSettings settings, OnlineAccess online, AiAccess ai)
    {
        UseAi = settings.UseAi;
        AiModelChoice = AiModel.Of(settings.AiModel);
        AiLimit = settings.AiMonthlyLimit.ToString("0.##", CultureInfo.InvariantCulture);
        AiKey = new KeyRow(ai.LoadKey(), (key, ct) => ai.Client.CheckKeyAsync(key, AiModelChoice, ct));
        AiUsage = ai.UsedThisMonth() is { } used ? $"이번 달 사용: {AiStage.Dollars(used)}" : "이번 달 사용량을 읽지 못했습니다.";
        _settings = settings;
        UseOnline = settings.UseOnline;
        var keys = online.LoadKeys();
        Providers = [.. ProviderInfo.All.Select(x => new ProviderRow(x, online.Client, keys.GetValueOrDefault(x.Id), settings.OnlineLimits.TryGetValue(x.Id, out var limit) ? limit : x.DailyLimit, settings.IsOn(x.Id)))];
        IncludeSubfolders = settings.IncludeSubfolders;
        KeepAwake = settings.KeepAwake;
        NotifyWhenDone = settings.NotifyWhenDone;
        ShelfCovers = settings.ShelfCovers;
        WatchSource = settings.WatchSource;
        ExcludedFolders = new(settings.ExcludedFolders);
        foreach (var genre in settings.Genres)
        {
            var node = new GenreNode(genre.Name, genre.Name) { FormerNames = genre.FormerNames };
            foreach (var sub in genre.Parents)
            {
                var child = new GenreNode(sub, sub) { FormerNames = [.. genre.FormerSubGenres.Where(x => x.Value == sub).Select(x => x.Key)] };
                foreach (var detail in genre.DetailsOf(sub))
                    child.SubGenres.Add(new GenreNode(detail, detail) { FormerNames = [.. genre.FormerSubGenres.Where(x => x.Value == GenreNode.PathOf(sub, detail)).Select(x => GenreCatalog.DetailOf(x.Key)).OfType<string>()] });
                node.SubGenres.Add(child);
            }
            Genres.Add(node);
        }
        SelectedGenre = Genres.FirstOrDefault();
        foreach (var rule in settings.Rules) Rules.Add(new RuleRow(this, rule));
        RuleKindChoice = RuleKinds[0];
    }

    // ── 일반 ──

    [ObservableProperty] public partial bool IncludeSubfolders { get; set; }
    [ObservableProperty] public partial bool KeepAwake { get; set; }
    [ObservableProperty] public partial bool NotifyWhenDone { get; set; }
    /// <summary>책장의 표지 크기(R111).</summary>
    [ObservableProperty] public partial ShelfCoverSize ShelfCovers { get; set; }
    public IReadOnlyList<CoverSizeChoice> CoverSizes { get; } = [new(ShelfCoverSize.Normal, "보통"), new(ShelfCoverSize.Large, "크게"), new(ShelfCoverSize.ExtraLarge, "아주 크게")];
    [ObservableProperty] public partial bool WatchSource { get; set; }
    public string WatchedFolder => string.IsNullOrWhiteSpace(_settings.Source) ? "아직 소스 폴더를 정하지 않았습니다. 메인 화면에서 정하면 그 폴더를 감시합니다." : $"감시할 폴더: {_settings.Source}";
    public ObservableCollection<string> ExcludedFolders { get; }

    // ── 백업·복원 ──

    [ObservableProperty] public partial string BackupResult { get; set; } = "";
    [ObservableProperty] public partial string BackupTone { get; set; } = "";
    [ObservableProperty] public partial bool IsBackingUp { get; set; }

    public void ShowBackup(string text, bool isError) => (BackupTone, BackupResult) = (isError ? "Bad" : "Good", text);

    // ── 온라인 조회 ──

    [ObservableProperty] public partial bool UseOnline { get; set; }
    public IReadOnlyList<ProviderRow> Providers { get; }
    [ObservableProperty] public partial string OnlineError { get; set; } = "";

    /// <summary>바뀐 키만 암호화해 저장한다. 저장하지 못하면 이유를 보여주고 false.</summary>
    public bool SaveKeys(OnlineAccess online)
    {
        if (Providers.FirstOrDefault(x => x.LimitValue is null) is { } wrong)
        {
            OnlineError = $"{wrong.Info.Name}의 하루 최대 조회 수는 0 이상의 숫자로 적어 주세요.";
            return false;
        }
        try
        {
            foreach (var row in Providers)
            {
                if (row.IsKeyChanged) online.Keys.Save(row.Info.Id, row.KeyToSave);
                var old = _settings.OnlineLimits.TryGetValue(row.Info.Id, out var limit) ? limit : row.Info.DailyLimit;
                if (row.IsKeyChanged || row.LimitValue != old) online.Unblock(row.Info.Id);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            OnlineError = "인증키를 저장하지 못했습니다. 설정 폴더에 쓸 수 있는지 확인해 주세요.";
            return false;
        }
    }

    // ── AI ──

    [ObservableProperty] public partial bool UseAi { get; set; }
    public KeyRow AiKey { get; }
    public IReadOnlyList<AiModelOption> AiModels { get; } = [.. AiModel.All.Select(x => new AiModelOption(x))];
    [ObservableProperty] public partial AiModel AiModelChoice { get; set; }
    [ObservableProperty] public partial string AiLimit { get; set; }
    public string AiUsage { get; }
    [ObservableProperty] public partial string AiError { get; set; } = "";

    /// <summary>한 달 사용 한도(달러). 잘못 적었으면 null.</summary>
    private decimal? AiLimitValue => decimal.TryParse(AiLimit.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 10_000 ? value : null;

    /// <summary>바뀐 API 키만 암호화해 저장한다. 저장하지 못하면 이유를 보여주고 false.</summary>
    public bool SaveAiKey(AiAccess ai)
    {
        if (AiLimitValue is null)
        {
            AiError = "한 달 사용 한도는 0에서 10,000 사이의 숫자(달러)로 적어 주세요.";
            return false;
        }
        try
        {
            if (AiKey.IsKeyChanged) ai.Keys.SaveClaude(AiKey.KeyToSave);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            AiError = "API 키를 저장하지 못했습니다. 설정 폴더에 쓸 수 있는지 확인해 주세요.";
            return false;
        }
    }

    // ── 장르 목록 ──

    public ObservableCollection<GenreNode> Genres { get; } = [];
    [ObservableProperty] public partial GenreNode? SelectedGenre { get; set; }
    [ObservableProperty] public partial GenreNode? SelectedSubGenre { get; set; }
    [ObservableProperty] public partial GenreNode? SelectedDetail { get; set; }
    [ObservableProperty] public partial string GenreName { get; set; } = "";
    [ObservableProperty] public partial string SubGenreName { get; set; } = "";
    [ObservableProperty] public partial string DetailName { get; set; } = "";
    [ObservableProperty] public partial string GenreError { get; set; } = "";

    /// <summary>지우거나 이름을 바꿨을 때, 이미 정리된 책이 어떻게 되는지 알려 준다(R71).</summary>
    [ObservableProperty] public partial string GenreNote { get; set; } = "";
    private const string AfterRename = "이미 정리된 책은 옛 이름의 폴더에 그대로 있습니다. 저장한 뒤 [재분류]를 하면 새 이름의 폴더로 옮길 목록이 나옵니다.";

    private string AfterRemove(string name, Func<ClassificationRule, bool> uses) =>
        $"'{name}'을(를) 목록에서 뺐습니다. 이미 정리된 책과 폴더는 그대로 둡니다.{(Rules.Count(x => uses(x.Rule)) is var count and > 0 ? $" 이 장르를 쓰는 규칙 {count:N0}개는 [분류 규칙]에서 고쳐 주세요." : "")} 잘못 지웠으면 [취소]를 누르세요.";

    partial void OnSelectedGenreChanged(GenreNode? value)
    {
        GenreName = value?.Name ?? "";
        SubGenreName = "";
        GenreError = "";
    }

    partial void OnSelectedSubGenreChanged(GenreNode? value)
    {
        SubGenreName = value?.Name ?? "";
        DetailName = "";
    }

    partial void OnSelectedDetailChanged(GenreNode? value) => DetailName = value?.Name ?? "";

    [RelayCommand]
    private void AddGenre()
    {
        if (!Accept(GenreCatalog.CheckGenreName(GenreName, Names(Genres, null)))) return;
        Genres.Add(new GenreNode(GenreCatalog.CleanName(GenreName), null));
        SelectedGenre = Genres[^1];
        RefreshRules();
    }

    [RelayCommand]
    private void RenameGenre()
    {
        if (SelectedGenre is not { } node || !Accept(GenreCatalog.CheckGenreName(GenreName, Names(Genres, node)))) return;
        var old = node.Name;
        node.Name = GenreCatalog.CleanName(GenreName);
        GenreNote = AfterRename;
        foreach (var row in Rules.Where(x => x.Rule.Genre == old)) row.Rule = row.Rule with { Genre = node.Name };
        RefreshRules();
    }

    [RelayCommand]
    private void RemoveGenre()
    {
        if (SelectedGenre is not { } node) return;
        if (!Accept(Genres.Count == 1 ? "장르는 하나 이상 있어야 합니다." : null)) return;
        SelectedGenre = Remove(Genres, node);
        GenreNote = AfterRemove(node.Name, x => x.Genre == node.Name);
        RefreshRules();
    }

    [RelayCommand] private void MoveGenreUp() => Move(Genres, SelectedGenre, -1);
    [RelayCommand] private void MoveGenreDown() => Move(Genres, SelectedGenre, 1);

    [RelayCommand]
    private void AddSubGenre()
    {
        if (SelectedGenre is not { } genre || !Accept(GenreCatalog.CheckSubGenreName(SubGenreName, Names(genre.SubGenres, null)))) return;
        genre.SubGenres.Add(new GenreNode(GenreCatalog.CleanName(SubGenreName), null));
        SelectedSubGenre = genre.SubGenres[^1];
        RefreshRules();
    }

    [RelayCommand]
    private void RenameSubGenre()
    {
        if (SelectedGenre is not { } genre || SelectedSubGenre is not { } node ||
            !Accept(GenreCatalog.CheckSubGenreName(SubGenreName, Names(genre.SubGenres, node)))) return;
        var old = node.Name;
        node.Name = GenreCatalog.CleanName(SubGenreName);
        GenreNote = AfterRename;
        foreach (var row in Rules.Where(x => x.Rule.Genre == genre.Name && (x.Rule.SubGenre == old || GenreCatalog.IsDetailOf(x.Rule.SubGenre, old))))
            row.Rule = row.Rule with { SubGenre = node.Name + row.Rule.SubGenre![old.Length..] };
        RefreshRules();
    }

    [RelayCommand]
    private void RemoveSubGenre()
    {
        if (SelectedGenre is not { } genre || SelectedSubGenre is not { } node) return;
        SelectedSubGenre = Remove(genre.SubGenres, node);
        GenreNote = AfterRemove(node.Name, x => x.Genre == genre.Name && (x.SubGenre == node.Name || GenreCatalog.IsDetailOf(x.SubGenre, node.Name)));
        RefreshRules();
    }

    [RelayCommand] private void MoveSubGenreUp() => Move(SelectedGenre?.SubGenres, SelectedSubGenre, -1);
    [RelayCommand] private void MoveSubGenreDown() => Move(SelectedGenre?.SubGenres, SelectedSubGenre, 1);

    [RelayCommand]
    private void AddDetail()
    {
        if (!Accept(SelectedSubGenre is null ? "세부 장르를 넣을 서브 장르를 먼저 골라 주세요." : GenreCatalog.CheckSubGenreName(DetailName, Names(SelectedSubGenre.SubGenres, null)))) return;
        SelectedSubGenre!.SubGenres.Add(new GenreNode(GenreCatalog.CleanName(DetailName), null));
        SelectedDetail = SelectedSubGenre.SubGenres[^1];
        RefreshRules();
    }

    [RelayCommand]
    private void RenameDetail()
    {
        if (SelectedGenre is not { } genre || SelectedSubGenre is not { } sub || SelectedDetail is not { } node ||
            !Accept(GenreCatalog.CheckSubGenreName(DetailName, Names(sub.SubGenres, node)))) return;
        var old = GenreNode.PathOf(sub.Name, node.Name);
        node.Name = GenreCatalog.CleanName(DetailName);
        GenreNote = AfterRename;
        foreach (var row in Rules.Where(x => x.Rule.Genre == genre.Name && x.Rule.SubGenre == old)) row.Rule = row.Rule with { SubGenre = GenreNode.PathOf(sub.Name, node.Name) };
        RefreshRules();
    }

    [RelayCommand]
    private void RemoveDetail()
    {
        if (SelectedGenre is not { } genre || SelectedSubGenre is not { } sub || SelectedDetail is not { } node) return;
        SelectedDetail = Remove(sub.SubGenres, node);
        GenreNote = AfterRemove(node.Name, x => x.Genre == genre.Name && x.SubGenre == GenreNode.PathOf(sub.Name, node.Name));
        RefreshRules();
    }

    [RelayCommand] private void MoveDetailUp() => Move(SelectedSubGenre?.SubGenres, SelectedDetail, -1);
    [RelayCommand] private void MoveDetailDown() => Move(SelectedSubGenre?.SubGenres, SelectedDetail, 1);

    private bool Accept(string? problem)
    {
        GenreError = problem ?? "";
        GenreNote = "";
        return problem is null;
    }

    private static IEnumerable<string> Names(IEnumerable<GenreNode> nodes, GenreNode? except) => nodes.Where(x => x != except).Select(x => x.Name);

    // ── 분류 규칙 ──

    public IReadOnlyList<RuleKindChoice> RuleKinds { get; } = [new(RuleKind.Author, "저자"), new(RuleKind.Keyword, "키워드")];
    public ObservableCollection<RuleRow> Rules { get; } = [];
    [ObservableProperty] public partial RuleRow? SelectedRule { get; set; }
    [ObservableProperty] public partial RuleKindChoice RuleKindChoice { get; set; }
    [ObservableProperty] public partial string RuleText { get; set; } = "";
    [ObservableProperty] public partial GenreNode? RuleGenre { get; set; }
    [ObservableProperty] public partial string? RuleSubGenre { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> RuleSubGenres { get; set; } = [];
    [ObservableProperty] public partial string? RuleDetail { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> RuleDetails { get; set; } = [];
    [ObservableProperty] public partial string RuleError { get; set; } = "";

    partial void OnRuleGenreChanged(GenreNode? value) => RefreshRuleSubGenres();

    private void RefreshRuleSubGenres()
    {
        var old = RuleSubGenre;
        RuleSubGenres = RuleGenre is null ? [] : [.. RuleGenre.SubGenres.Select(x => x.Name), GenreCatalog.Other];
        RuleSubGenre = RuleGenre is null ? null : old is not null && RuleSubGenres.Contains(old) ? old : GenreCatalog.Other;
        RefreshRuleDetails();
    }

    partial void OnRuleSubGenreChanged(string? value) => RefreshRuleDetails();

    private void RefreshRuleDetails()
    {
        var old = RuleDetail;
        RuleDetails = RuleSubGenre is null ? [] : [.. RuleGenre?.SubGenres.FirstOrDefault(x => x.Name == RuleSubGenre)?.SubGenres.Select(x => x.Name) ?? [], GenreCatalog.Other];
        RuleDetail = RuleSubGenre is null ? null : old is not null && RuleDetails.Contains(old) ? old : GenreCatalog.Other;
    }

    partial void OnSelectedRuleChanged(RuleRow? value)
    {
        RuleError = "";
        if (value is null) return;
        RuleKindChoice = RuleKinds.First(x => x.Kind == value.Rule.Kind);
        RuleText = value.Rule.Text;
        RuleGenre = Genres.FirstOrDefault(x => x.Name == value.Rule.Genre);
        RuleSubGenre = value.Rule.SubGenre is { } sub && RuleSubGenres.Contains(GenreCatalog.ParentOf(sub)) ? GenreCatalog.ParentOf(sub) : RuleGenre is null ? null : GenreCatalog.Other;
        RuleDetail = GenreCatalog.DetailOf(value.Rule.SubGenre) is { } detail && RuleDetails.Contains(detail) ? detail : RuleGenre is null ? null : GenreCatalog.Other;
    }

    private ClassificationRule? ReadRule(RuleRow? except)
    {
        var text = RuleText.Trim();
        RuleError = !text.Any(char.IsLetterOrDigit) ? "저자나 키워드를 입력해 주세요."
            : RuleGenre is null ? "장르를 골라 주세요."
            : Rules.Any(x => x != except && x.Rule.Kind == RuleKindChoice.Kind && string.Equals(x.Rule.Text, text, StringComparison.OrdinalIgnoreCase)) ? "같은 규칙이 이미 있습니다."
            : "";
        return RuleError.Length > 0 ? null
            : new ClassificationRule(RuleKindChoice.Kind, text, RuleGenre!.Name, RuleSubGenre is null or GenreCatalog.Other ? null : RuleDetail is null or GenreCatalog.Other ? RuleSubGenre : GenreNode.PathOf(RuleSubGenre, RuleDetail));
    }

    [RelayCommand]
    private void AddRule()
    {
        if (ReadRule(null) is not { } rule) return;
        Rules.Add(new RuleRow(this, rule));
        SelectedRule = null;
        RuleText = "";
    }

    [RelayCommand]
    private void ChangeRule()
    {
        if (SelectedRule is not { } row) RuleError = "바꿀 규칙을 목록에서 골라 주세요.";
        else if (ReadRule(row) is { } rule) row.Rule = rule;
    }

    [RelayCommand]
    private void RemoveRule()
    {
        if (SelectedRule is { } row) SelectedRule = Remove(Rules, row);
    }

    [RelayCommand] private void MoveRuleUp() => Move(Rules, SelectedRule, -1);
    [RelayCommand] private void MoveRuleDown() => Move(Rules, SelectedRule, 1);

    private void RefreshRules()
    {
        if (RuleGenre is not null && !Genres.Contains(RuleGenre)) RuleGenre = null;
        else RefreshRuleSubGenres();
        foreach (var row in Rules) row.Refresh();
    }

    private static void Move<T>(ObservableCollection<T>? list, T? item, int by) where T : class
    {
        var index = item is null || list is null ? -1 : list.IndexOf(item);
        if (index >= 0 && index + by >= 0 && index + by < list!.Count) list.Move(index, index + by);
    }

    /// <summary>지운 자리의 다음 항목을 돌려준다.</summary>
    private static T? Remove<T>(ObservableCollection<T> list, T item) where T : class
    {
        var index = list.IndexOf(item);
        list.RemoveAt(index);
        return list.Count == 0 ? null : list[Math.Min(index, list.Count - 1)];
    }

    // ── 결과 ──

    public AppSettings Result => _settings with
    {
        IncludeSubfolders = IncludeSubfolders,
        KeepAwake = KeepAwake,
        NotifyWhenDone = NotifyWhenDone,
        ShelfCovers = ShelfCovers,
        WatchSource = WatchSource,
        UseOnline = UseOnline,
        UseAppleBooks = Providers.Any(x => !x.Info.NeedsKey && x.IsEnabled),
        OnlineOff = [.. Providers.Where(x => x.Info.NeedsKey && !x.IsEnabled).Select(x => x.Info.Id)],
        UseAi = UseAi,
        AiModel = AiModelChoice.Id,
        AiMonthlyLimit = AiLimitValue ?? _settings.AiMonthlyLimit,
        OnlineLimits = Providers.Where(x => x.LimitValue is { } value && value != x.Info.DailyLimit).ToDictionary(x => x.Info.Id, x => x.LimitValue!.Value),
        ExcludedFolders = [.. ExcludedFolders],
        Genres = [.. Genres.Select(x => new GenreDefinition(x.Name, [.. x.Paths])
        {
            FormerNames = x.AllFormerNames,
            FormerSubGenres = x.SubGenres.SelectMany(s => s.AllFormerNames.Select(old => (Old: old, New: s.Name))
                .Concat(s.SubGenres.SelectMany(d => d.AllFormerNames.Select(old => (Old: GenreNode.PathOf(s.Name, old), New: GenreNode.PathOf(s.Name, d.Name)))))).DistinctBy(s => s.Old).ToDictionary(s => s.Old, s => s.New),
        })],
        Rules = [.. Rules.Select(x => x.Rule)],
    };

    /// <summary>이름을 바꾼 장르가 있으면 직접 수정한 분류에도 적용할 함수. 없으면 null.</summary>
    public Func<string, string?, (string, string?)>? Rename
    {
        get
        {
            var genres = Genres.Where(x => x.Original is not null)
                .ToDictionary(x => x.Original!, x => (x.Name, Subs: x.SubGenres.Where(s => s.Original is not null)
                    .SelectMany(s => s.SubGenres.Where(d => d.Original is not null).Select(d => (Old: GenreNode.PathOf(s.Original!, d.Original!), New: GenreNode.PathOf(s.Name, d.Name))).Prepend((Old: s.Original!, New: s.Name))).ToDictionary(s => s.Old, s => s.New)));
            if (genres.All(x => x.Key == x.Value.Name && x.Value.Subs.All(s => s.Key == s.Value))) return null;
            return (genre, sub) => genres.TryGetValue(genre, out var changed)
                ? (changed.Name, sub is null ? null : changed.Subs.TryGetValue(sub, out var name) ? name : GenreCatalog.DetailOf(sub) is { } detail && changed.Subs.TryGetValue(GenreCatalog.ParentOf(sub), out var parent) ? GenreNode.PathOf(parent, detail) : sub)
                : (genre, sub);
        }
    }
}

public sealed class RuleRow(SettingsViewModel owner, ClassificationRule rule) : ObservableObject
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => $"{Condition} {Target}";
    public ClassificationRule Rule
    {
        get;
        set
        {
            field = value;
            Refresh();
        }
    } = rule;

    public string Condition => Rule.Describe();

    public string Target => !IsBroken ? $"{Rule.Genre} › {GenreCatalog.Show(Rule.SubGenre)}" : $"{Rule.Genre} › {GenreCatalog.Show(Rule.SubGenre)} (목록에 없는 장르)";

    private bool IsBroken => owner.Genres.FirstOrDefault(x => x.Name == Rule.Genre) is not { } genre ||
        Rule.SubGenre is not null && !genre.Paths.Contains(Rule.SubGenre);

    public void Refresh() => OnPropertyChanged(string.Empty);
}
