using System.Data.Common;
using System.IO;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Ocr;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.App.ViewModels;

/// <summary>온라인 조회에 필요한 인증키, 저장된 결과, 요청 기능을 한곳에 모은다.</summary>
public sealed class OnlineAccess(string dataDirectory)
{
    public const string ConsentTitle = "온라인 도서 정보를 사용할까요?";
    public const string ConsentText =
        """
        파일 정보로 장르를 알 수 없거나 제목으로만 추정한 책과 시리즈가 불확실한 책을 도서 정보 서비스에서 찾습니다.

        보내는 정보: 책의 ISBN, 제목, 저자
        보내지 않는 정보: 책 본문, 파일, 파일 위치

        받는 곳: 인증키를 입력한 서비스(국립중앙도서관, 도서관 정보나루, Google Books). 설정에서 켜면 온라인 서점 Apple Books에도 외국 책을 묻습니다. 내 인증키도 해당 서비스에 함께 보냅니다. 인터넷에 연결하므로 IP 주소는 서비스에 알려집니다.

        파일에 제목이 없으면 파일명에서 읽은 제목과 저자를 보냅니다. 스캔한 PDF는 앞쪽 몇 쪽을 이 PC 안에서 읽어, 찾은 제목이나 ISBN만 보냅니다. 전체 시뮬레이션과 실제 작업의 분류에 사용하며, 설정의 [온라인 조회]에서 언제든지 끌 수 있습니다.
        """;

    public KeyStore Keys { get; } = new(dataDirectory);
    public OnlineClient Client { get; } = new();
    private readonly OnlineStore _store = new(dataDirectory);
    private readonly OcrStore _ocrStore = new(dataDirectory);
    private readonly WindowsOcr _ocr = new();

    /// <summary>물어볼 수 있는 서비스가 하나라도 있는지 여부.</summary>
    public bool CanAsk(AppSettings settings) => LoadUsable(settings).Count > 0;

    /// <summary>키를 입력한 서비스와, 설정에서 켠 키 없는 서비스(R74).</summary>
    private IReadOnlyDictionary<OnlineProvider, string> LoadUsable(AppSettings settings) =>
        settings.UseAppleBooks ? new Dictionary<OnlineProvider, string>(LoadKeys()) { [OnlineProvider.AppleBooks] = "" } : LoadKeys();

    public IReadOnlyDictionary<OnlineProvider, string> LoadKeys()
    {
        try { return Keys.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Dictionary<OnlineProvider, string>(); }
    }

    /// <summary>온라인 조회와, 스캔 PDF를 읽어 다시 조회하는 단계.</summary>
    public (OnlineStage Online, OcrStage Ocr) CreateStages(AppSettings settings, CancellationToken stop)
    {
        var online = CreateStage(settings, stop);
        return (online, new OcrStage(_ocr, online, _ocrStore, stop));
    }

    private OnlineStage CreateStage(AppSettings settings, CancellationToken stop) => new(Client, _store, new OnlineOptions { Keys = LoadUsable(settings), Limits = settings.OnlineLimits, Stop = stop });

    /// <summary>저장된 결과만 쓴다. 외부로 아무것도 보내지 않는다.</summary>
    public IReadOnlyList<IAutoStage> CreateSavedStages()
    {
        var online = new OnlineStage(Client, _store, new OnlineOptions { SavedOnly = true });
        return [online, new OcrStage(_ocr, online, _ocrStore, savedOnly: true)];
    }

    public void Unblock(OnlineProvider provider)
    {
        try { _store.Unblock(provider); }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { } // 내일이면 저절로 풀린다.
    }
}
