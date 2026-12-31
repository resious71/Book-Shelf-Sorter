using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Reading;

namespace BookShelfSorter.Core.Storage;

/// <summary>책장의 표지 크기(R111).</summary>
public enum ShelfCoverSize { Normal, Large, ExtraLarge }

/// <summary>책장의 순서(R112).</summary>
public enum ShelfOrder { Title, Author, Added, Read }

public sealed record AppSettings
{
    public const int MaxRecent = 10;

    public string Source { get; init; } = "";
    public string Target { get; init; } = "";
    public IReadOnlyList<string> RecentSources { get; init; } = [];
    public IReadOnlyList<string> RecentTargets { get; init; } = [];
    public bool IncludeSubfolders { get; init; } = true;
    public IReadOnlyList<string> ExcludedFolders { get; init; } = [];
    /// <summary>작업하는 동안 절전 모드를 막는다(R62).</summary>
    public bool KeepAwake { get; init; } = true;
    /// <summary>책을 옮겨서 비워진 소스 폴더를 지운다(R26).</summary>
    public bool RemoveEmptyFolders { get; init; } = true;
    /// <summary>장르를 찾은 책만 정리하고, 미분류는 소스 폴더에 둔다(R77).</summary>
    public bool ClassifiedOnly { get; init; }
    /// <summary>작업이 끝나거나 오류로 멈추면 Windows 알림을 보낸다(R62).</summary>
    public bool NotifyWhenDone { get; init; } = true;
    /// <summary>소스 폴더를 감시하고, 창을 닫아도 알림 영역에서 계속 실행한다(R67).</summary>
    public bool WatchSource { get; init; }
    /// <summary>분류할 때 온라인 도서 정보를 쓴다. 켜기 전에 보내는 정보를 안내하고 동의를 받으므로, 켜져 있으면 동의한 것이다(R9).</summary>
    public bool UseOnline { get; init; }
    /// <summary>키가 필요 없는 온라인 서점(Apple Books)에서도 외국 책을 찾는다(R74). <see cref="UseOnline"/>을 켰을 때만 쓴다.</summary>
    public bool UseAppleBooks { get; init; }
    /// <summary>키가 필요한 서비스 가운데 사용자가 끈 것(R96). 키는 그대로 둔다.</summary>
    public IReadOnlyList<OnlineProvider> OnlineOff { get; init; } = [];
    /// <summary>책장 탭에서 마지막으로 연 폴더(R75). 비어 있으면 대상 폴더를 보여준다.</summary>
    public string ShelfFolder { get; init; } = "";
    /// <summary>책장의 책 정보를 늘 띄워 둔다(R104).</summary>
    public bool PinShelfDetails { get; init; }
    /// <summary>책장의 표지 크기(R111).</summary>
    public ShelfCoverSize ShelfCovers { get; init; }
    /// <summary>책장의 순서(R112).</summary>
    public ShelfOrder ShelfOrder { get; init; }
    /// <summary>하루에 읽을 시간(분)과 한 해에 다 읽을 권수(R113). 0이면 정하지 않은 것이다.</summary>
    public int ReadingGoalMinutes { get; init; }
    public int ReadingGoalBooks { get; init; }
    /// <summary>독서대의 보기 설정(R99).</summary>
    public ReaderSettings Reader { get; init; } = new();
    /// <summary>서비스별 하루 최대 조회 수. 적지 않은 서비스는 처음 값을 쓰고, 0이면 제한하지 않는다.</summary>
    public IReadOnlyDictionary<OnlineProvider, int> OnlineLimits { get; init; } = new Dictionary<OnlineProvider, int>();
    /// <summary>남은 책을 AI로 분류한다. 켜기 전에 보내는 정보를 안내하고 동의를 받는다(R8, R9).</summary>
    public bool UseAi { get; init; }
    public string AiModel { get; init; } = Ai.AiModel.Default.Id;
    /// <summary>한 달 사용 한도(달러).</summary>
    public decimal AiMonthlyLimit { get; init; } = 5;
    public IReadOnlyList<GenreDefinition> Genres { get; init; } = GenreCatalog.Default;
    /// <summary>장르 목록의 단계 수. 2단계로 저장한 이전 설정에는 이 값이 없다(R76).</summary>
    public int GenreLevels { get; init; } = 3;
    /// <summary>기본 장르 목록의 판. 잘게 나누기 전에 저장한 설정에는 이 값이 없다(R80).</summary>
    public int GenreEdition { get; init; } = 2;
    /// <summary>위에 있는 규칙을 먼저 적용한다.</summary>
    public IReadOnlyList<ClassificationRule> Rules { get; init; } = [];

    /// <summary>온라인 조회에서 이 서비스를 켜 두었는지 여부(R96).</summary>
    public bool IsOn(OnlineProvider provider) => ProviderInfo.Of(provider).NeedsKey ? !OnlineOff.Contains(provider) : UseAppleBooks;

    /// <summary>조회할 수 있는 서비스와 인증키. 켜 두었고 키가 있거나 키가 필요 없는 곳만 고른다.</summary>
    public IReadOnlyDictionary<OnlineProvider, string> UsableKeys(IReadOnlyDictionary<OnlineProvider, string> keys) =>
        ProviderInfo.All.Where(x => IsOn(x.Id) && (!x.NeedsKey || keys.ContainsKey(x.Id))).ToDictionary(x => x.Id, x => x.NeedsKey ? keys[x.Id] : "");

    /// <summary>방금 쓴 폴더를 맨 앞에 두고, 같은 폴더는 하나만 남긴다.</summary>
    public static IReadOnlyList<string> AddRecent(IReadOnlyList<string> recent, string folder) =>
        string.IsNullOrWhiteSpace(folder)
            ? recent
            : [.. recent.Where(x => !string.Equals(x, folder, StringComparison.OrdinalIgnoreCase)).Prepend(folder).Take(MaxRecent)];
}

public sealed class SettingsStore(string dataDirectory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() },
    };

    public string DataDirectory { get; } = Path.GetFullPath(dataDirectory);
    private string FilePath => Path.Combine(DataDirectory, "settings.json");

    /// <summary>앱 이름을 BookDen으로 바꾼 뒤에도 쓰던 설정과 작업 기록이 이어지도록 폴더 이름은 그대로 둔다(R69).</summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookShelfSorter");

    /// <summary>설정 파일이 손상되었으면 옆에 보관하고 기본값으로 시작한다.</summary>
    public AppSettings Load()
    {
        if (!File.Exists(FilePath)) return new AppSettings();
        try
        {
            var text = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings();
            using var document = JsonDocument.Parse(text);
            // 이전 설정에는 기본 세부 장르를 한 번만 더한다. 그 뒤에 사용자가 지운 세부 장르는 되살리지 않는다.
            var isOld = document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.TryGetProperty(nameof(AppSettings.GenreLevels), out _);
            var isCoarse = document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.TryGetProperty(nameof(AppSettings.GenreEdition), out _);
            return loaded with
            {
                Source = loaded.Source ?? "",
                Target = loaded.Target ?? "",
                ShelfFolder = loaded.ShelfFolder ?? "",
                RecentSources = loaded.RecentSources ?? [],
                RecentTargets = loaded.RecentTargets ?? [],
                ExcludedFolders = loaded.ExcludedFolders ?? [],
                OnlineOff = loaded.OnlineOff ?? [],
                Reader = loaded.Reader ?? new(),
                OnlineLimits = loaded.OnlineLimits ?? new Dictionary<OnlineProvider, int>(),
                Genres = loaded.Genres is { Count: > 0 } saved ? Upgrade(saved, isOld, isCoarse) : GenreCatalog.Default,
                GenreLevels = 3,
                GenreEdition = 2,
                Rules = [.. (loaded.Rules ?? []).Where(x => x is { Text: not null, Genre: not null })],
            };
        }
        catch (JsonException)
        {
            File.Move(FilePath, Path.Combine(DataDirectory, $"settings.damaged-{DateTime.Now:yyyyMMddHHmmssfff}.json"));
            return new AppSettings();
        }
    }

    /// <summary>이전 판의 장르 목록에 기본 항목을 더한다.</summary>
    internal static IReadOnlyList<GenreDefinition> Upgrade(IReadOnlyList<GenreDefinition> genres, bool isTwoLevel, bool isCoarse)
    {
        var upgraded = isTwoLevel ? GenreDetails.AddTo(genres) : new GenreCatalog(genres).Genres;
        return isCoarse ? GenreDetails.AddNew(upgraded) : upgraded;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json));
        File.Move(temporary, FilePath, overwrite: true);
    }
}
