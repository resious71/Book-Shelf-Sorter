using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Online;

public enum OnlineProvider
{
    NationalLibrary,
    Data4Library,
    GoogleBooks,
    AppleBooks,
    Yes24,
}

/// <param name="DailyLimit">하루 최대 조회 수의 처음 값. 0이면 앱에서 제한하지 않는다.</param>
public sealed record ProviderInfo(OnlineProvider Id, string Name, string Purpose, string KeyUrl, int DailyLimit, string LimitNote)
{
    /// <summary>키 없이 쓰는 서비스는 처음에 꺼져 있다(R74).</summary>
    public bool NeedsKey { get; init; } = true;
    /// <summary>기본 간격의 몇 배로 천천히 조회할지.</summary>
    public int Pace { get; init; } = 1;
    /// <summary>한국십진분류 번호를 주는 도서관인지 여부.</summary>
    public bool IsLibrary => Id is OnlineProvider.NationalLibrary or OnlineProvider.Data4Library;

    /// <summary>진행 상태에 적는 짧은 이름.</summary>
    public string ShortName => Name.Split(" (")[0];

    public static IReadOnlyList<ProviderInfo> All { get; } =
    [
        new(OnlineProvider.NationalLibrary, "국립중앙도서관", "한국 책을 먼저 찾습니다.", "https://www.nl.go.kr/NL/contents/N31101010000.do", 0,
            "공식 문서에 하루 한도가 없습니다. 키를 받을 때 안내받은 한도가 있으면 적어 주세요."),
        new(OnlineProvider.Data4Library, "도서관 정보나루", "국립중앙도서관에서 장르를 찾지 못한 한국 책을 찾습니다.", "https://www.data4library.kr/apiUtilization", 500,
            "정보나루 마이페이지에 IP를 등록하면 하루 30,000건까지 쓸 수 있습니다. 등록했으면 30000으로 바꿔 주세요."),
        new(OnlineProvider.Yes24, "예스24", "온라인 서점입니다. 도서관에서 장르를 찾지 못한 한국 책을 찾습니다. 분야를 넓게만 알려 줍니다.", "https://developers.yes24.com", 5000,
            "키마다 한도가 다를 수 있습니다. 예스24 개발자센터에서 확인한 한도를 적어 주세요."),
        new(OnlineProvider.GoogleBooks, "Google Books", "외국 책을 찾습니다.", "https://console.cloud.google.com/apis/library/books.googleapis.com", 1000,
            "Google Cloud에서 Books API를 사용 설정한 뒤 만든 API 키가 필요합니다. 한도는 Google Cloud의 할당량 화면에서 확인할 수 있습니다."),
        new(OnlineProvider.AppleBooks, "Apple Books (온라인 서점)", "키 없이 무료로 외국 책을 찾습니다. 한국 책은 거의 없어 한글 제목은 보내지 않습니다.",
            "https://performance-partners.apple.com/search-api", 0, "1분에 20건까지만 받으므로 한 권에 4초쯤 걸립니다.") { NeedsKey = false, Pace = 4 },
    ];

    public static ProviderInfo Of(OnlineProvider id) => All.First(x => x.Id == id);
}

/// <summary>외부로 보내는 정보의 전부. ISBN, 제목, 저자만 담을 수 있다(R9).</summary>
public sealed record OnlineQuery
{
    private OnlineQuery() { }
    public string? Isbn { get; private init; }
    public string? Title { get; private init; }
    public string? Author { get; private init; }

    public static OnlineQuery ByIsbn(string isbn) => new() { Isbn = isbn };
    public static OnlineQuery ByTitle(string title, string? author) => new() { Title = title, Author = author };
}

/// <summary>서비스가 돌려준 책 한 권.</summary>
public sealed record OnlineBook
{
    public string Title { get; init; } = "";
    public string? Volume { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = [];
    public IReadOnlyList<string> Isbns { get; init; } = [];
    /// <summary>한국십진분류 번호.</summary>
    public string? Kdc { get; init; }
    /// <summary>ISBN 부가기호 다섯 자리.</summary>
    public string? AddCode { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public string? Language { get; init; }
    public string? Series { get; init; }
    public string? SeriesNumber { get; init; }
    /// <summary>출처로 보여줄 상품 페이지.</summary>
    public string? Link { get; init; }
    public string? Publisher { get; init; }
    public string? Year { get; init; }
    /// <summary>표지 그림의 주소. 저장할 수 있는 국립중앙도서관의 것만 읽는다(R116).</summary>
    public string? Cover { get; init; }
}

public enum ProviderFailure
{
    InvalidKey,
    /// <summary>하루 한도에 닿았다.</summary>
    LimitReached,
    /// <summary>짧은 시간에 너무 많이 요청했다.</summary>
    TooFast,
    /// <summary>인터넷에 연결할 수 없다.</summary>
    Offline,
    /// <summary>서비스 오류나 알 수 없는 응답.</summary>
    Temporary,
}

/// <summary>조회 실패. 키나 주소가 섞이지 않도록 원래 예외와 서버의 문구는 담지 않는다.</summary>
public sealed class ProviderException(OnlineProvider provider, ProviderFailure failure) : Exception(Describe(provider, failure))
{
    public OnlineProvider Provider { get; } = provider;
    public ProviderFailure Failure { get; } = failure;

    public static string Describe(OnlineProvider provider, ProviderFailure failure)
    {
        var name = ProviderInfo.Of(provider).Name;
        return failure switch
        {
            ProviderFailure.InvalidKey => $"{name}: 인증키가 올바르지 않거나 아직 사용할 수 없는 키입니다.",
            ProviderFailure.LimitReached => $"{name}: 오늘의 조회 한도에 닿았습니다.",
            ProviderFailure.TooFast => $"{name}: 요청이 많아 잠시 조회할 수 없습니다.",
            ProviderFailure.Offline => $"{name}: 연결할 수 없습니다. 인터넷 연결을 확인해 주세요.",
            _ => $"{name}: 서비스가 응답하지 않거나 오류를 보냈습니다.",
        };
    }
}

/// <summary>온라인 정보에서 얻은 시리즈의 단서(R18).</summary>
/// <param name="Volumes">같은 제목의 책에 실제로 있는 권수. 제목 뒤의 숫자가 권수인지 확인한다.</param>
/// <param name="IsTitle">숫자까지 포함한 이름이 책 제목과 같다. 예: 1984</param>
/// <param name="Name">총서명. 출판사의 전집이나 문고이면 null.</param>
public sealed record SeriesHint(IReadOnlyList<decimal> Volumes, bool IsTitle, string? Name, decimal? Number, IReadOnlyList<string> AuthorKeys);

/// <summary>일치하는 책을 골라 정리한 조회 결과. 이 값만 저장해 재사용한다(R40).</summary>
/// <param name="Match">찾는 책과 같은 책이라고 볼 수 있는 정도. 찾지 못했으면 None.</param>
/// <param name="Genre">우리 장르로 바꾼 결과. Google은 응답을 오래 보관할 수 없어 이 값만 저장한다.</param>
public sealed record OnlineAnswer(Confidence Match)
{
    public static readonly OnlineAnswer NotFound = new(Confidence.None);
    public string? MatchedBy { get; init; }
    public string? Kdc { get; init; }
    public string? AddCode { get; init; }
    public string? Genre { get; init; }
    public string? SubGenre { get; init; }
    public bool IsBroad { get; init; }
    public bool IsRough { get; init; }
    public string? Conflict { get; init; }
    public SeriesHint? Series { get; init; }
    public string? Link { get; init; }
}
