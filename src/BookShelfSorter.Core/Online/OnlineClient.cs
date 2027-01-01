using System.Net;
using System.Text.Json;

namespace BookShelfSorter.Core.Online;

/// <summary>
/// 도서 정보 서비스에 요청한다. 외부로 나가는 요청은 모두 여기서 만들며, <see cref="OnlineQuery"/>의 값과 인증키만 보낸다(R9).
/// </summary>
public sealed class OnlineClient : IDisposable
{
    /// <summary>키가 맞는지 확인할 때 쓰는 책. 사용자의 책 정보가 아니라 정보나루 안내문의 예시 ISBN이다.</summary>
    private const string SampleIsbn = "9788983921987";
    private const int MaxResults = 20;
    private readonly HttpClient _http;

    /// <param name="handler">테스트에서 가짜 응답을 넣을 때 쓴다.</param>
    public OnlineClient(HttpMessageHandler? handler = null)
    {
        // 다른 주소로 넘기는 응답은 따라가지 않고, 쿠키도 저장하지 않는다.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
        {
            Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BookDen/1.0");
    }

    public void Dispose() => _http.Dispose();

    public Task CheckKeyAsync(OnlineProvider provider, string key, CancellationToken ct) => SearchAsync(provider, key, OnlineQuery.ByIsbn(SampleIsbn), ct);

    /// <summary>찾은 책이 없으면 빈 목록, 조회하지 못했으면 <see cref="ProviderException"/>.</summary>
    public async Task<IReadOnlyList<OnlineBook>> SearchAsync(OnlineProvider provider, string key, OnlineQuery query, CancellationToken ct, int size = MaxResults, int page = 1)
    {
        using var request = CreateRequest(provider, key, query, size, page);
        HttpStatusCode status;
        string body;
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            status = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ProviderException(provider, ProviderFailure.Temporary);
        }
        catch (HttpRequestException e)
        {
            throw new ProviderException(provider, e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError ? ProviderFailure.Offline : ProviderFailure.Temporary);
        }
        try
        {
            using var json = JsonDocument.Parse(body);
            return provider switch
            {
                OnlineProvider.NationalLibrary => ReadNationalLibrary(status, json.RootElement),
                OnlineProvider.Data4Library => ReadData4Library(status, json.RootElement),
                OnlineProvider.Yes24 => ReadYes24(status, json.RootElement),
                OnlineProvider.AppleBooks => ReadApple(status, json.RootElement, query.Isbn),
                _ => ReadGoogle(status, json.RootElement),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new ProviderException(provider, status == HttpStatusCode.TooManyRequests ? ProviderFailure.TooFast : ProviderFailure.Temporary);
        }
    }

    /// <summary>국립중앙도서관이 준 표지를 받는다(R116). 인증키는 보내지 않고, 도서관 밖의 주소로 넘기면 따라가지 않는다.</summary>
    /// <returns>받지 못했으면 null.</returns>
    public async Task<byte[]?> LoadCoverAsync(string address, CancellationToken ct)
    {
        try
        {
            for (var hop = 0; hop < 4 && ReadCoverAddress(address) is { } safe; hop++)
            {
                using var response = await _http.GetAsync(safe, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } next) return null;
                address = new Uri(new Uri(safe), next).AbsoluteUri;
            }
        }
        catch (Exception e) when (e is HttpRequestException or UriFormatException || e is OperationCanceledException && !ct.IsCancellationRequested) { } // 표지 하나를 못 받아도 나머지는 계속 찾는다.
        return null;
    }

    /// <returns>국립중앙도서관의 https 주소. 다른 곳의 주소이면 null.</returns>
    internal static string? ReadCoverAddress(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return null;
        return uri.Host == "nl.go.kr" || uri.Host.EndsWith(".nl.go.kr", StringComparison.Ordinal) ? $"https://{uri.Host}{uri.PathAndQuery}" : null;
    }

    private static HttpRequestMessage CreateRequest(OnlineProvider provider, string key, OnlineQuery query, int size, int page)
    {
        var isbn = query.Isbn;
        switch (provider)
        {
            case OnlineProvider.NationalLibrary:
                return Get("https://www.nl.go.kr/seoji/SearchApi.do",
                    ("cert_key", key), ("result_style", "json"), ("page_no", $"{page}"), ("page_size", $"{size}"), ("isbn", isbn), ("title", query.Title), ("author", query.Author));
            case OnlineProvider.Data4Library when isbn is not null:
                return Get("https://data4library.kr/api/srchDtlList", ("authKey", key), ("isbn13", isbn), ("format", "json"));
            case OnlineProvider.Data4Library:
                return Get("https://data4library.kr/api/srchBooks",
                    ("authKey", key), ("title", query.Title), ("author", query.Author), ("pageNo", "1"), ("pageSize", $"{MaxResults}"), ("format", "json"));
            case OnlineProvider.Yes24:
                var yes24 = isbn is not null ? Get("https://apis.yes24.com/v1/goods/itemDetail", ("searchType", "ISBN13"), ("query", isbn))
                    : Get("https://apis.yes24.com/v1/goods/itemList", ("query", $"{query.Title} {query.Author}".Trim()), ("category", "ALL"), ("sort", "RELATION"), ("page", "1"), ("pageSize", $"{MaxResults}"));
                yes24.Headers.TryAddWithoutValidation("X-Api-Key", key);
                return yes24;
            // 키를 보내지 않는다. 무료로 검색할 수 있는 온라인 서점이다(R74).
            case OnlineProvider.AppleBooks when isbn is not null:
                return Get("https://itunes.apple.com/lookup", ("isbn", isbn), ("country", "US"), ("entity", "ebook"));
            case OnlineProvider.AppleBooks:
                return Get("https://itunes.apple.com/search", ("term", $"{query.Title} {query.Author}".Trim()), ("country", "US"), ("media", "ebook"), ("entity", "ebook"), ("limit", $"{MaxResults}"));
            default:
                var text = isbn is not null ? $"isbn:{isbn}" : $"intitle:{Quote(query.Title!)}{(query.Author is null ? "" : $" inauthor:{Quote(query.Author)}")}";
                var request = Get("https://www.googleapis.com/books/v1/volumes", ("q", text), ("maxResults", $"{MaxResults}"), ("printType", "books"),
                    ("fields", "totalItems,items(volumeInfo(title,subtitle,authors,categories,mainCategory,industryIdentifiers,language))"));
                request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", key);
                return request;
        }

        static string Quote(string text) => $"\"{text.Replace('"', ' ').Trim()}\"";
        static HttpRequestMessage Get(string address, params (string Name, string? Value)[] values) => new(HttpMethod.Get,
            $"{address}?{string.Join('&', values.Where(x => x.Value is not null).Select(x => $"{x.Name}={Uri.EscapeDataString(x.Value!)}"))}");
    }

    // ── 국립중앙도서관: 오류도 200으로 오고 본문에 RESULT가 있다 ──

    private static IReadOnlyList<OnlineBook> ReadNationalLibrary(HttpStatusCode status, JsonElement root)
    {
        const OnlineProvider provider = OnlineProvider.NationalLibrary;
        if (Text(root, "ERR_CODE") is { } code)
            throw new ProviderException(provider, code is "010" or "011" ? ProviderFailure.InvalidKey : LooksLikeLimit(Text(root, "ERR_MESSAGE")) ? ProviderFailure.LimitReached : ProviderFailure.Temporary);
        CheckStatus(provider, status);
        if (!root.TryGetProperty("docs", out var docs)) return Text(root, "TOTAL_COUNT") is not null ? [] : throw new ProviderException(provider, ProviderFailure.Temporary);
        return [.. docs.EnumerateArray().Select(x => new OnlineBook
        {
            Title = Text(x, "TITLE") ?? "", Volume = Text(x, "VOL"), Authors = OnlineMatcher.SplitAuthors(Text(x, "AUTHOR")), Isbns = Values(Text(x, "EA_ISBN")),
            Kdc = Text(x, "KDC"), AddCode = Text(x, "EA_ADD_CODE"), Series = Text(x, "SERIES_TITLE"), SeriesNumber = Text(x, "SERIES_NO"),
            Publisher = Text(x, "PUBLISHER"), Year = Text(x, "PUBLISH_PREDATE") is { Length: >= 4 } date ? date[..4] : null, Cover = ReadCoverAddress(Text(x, "TITLE_URL")),
        })];
    }

    // ── 정보나루: 상세 조회는 detail[].book, 검색은 docs[].doc ──

    private static IReadOnlyList<OnlineBook> ReadData4Library(HttpStatusCode status, JsonElement root)
    {
        const OnlineProvider provider = OnlineProvider.Data4Library;
        if (!root.TryGetProperty("response", out var response))
        {
            CheckStatus(provider, status);
            throw new ProviderException(provider, ProviderFailure.Temporary);
        }
        var error = Text(response, "error");
        if (LooksLikeLimit(error)) throw new ProviderException(provider, ProviderFailure.LimitReached);
        if (Text(response, "errCode") is { } code) throw new ProviderException(provider, code == "authErr" ? ProviderFailure.InvalidKey : ProviderFailure.Temporary);
        if (error is not null) throw new ProviderException(provider, ProviderFailure.Temporary);
        CheckStatus(provider, status);
        var (list, item) = response.TryGetProperty("detail", out var detail) ? (detail, "book") : response.TryGetProperty("docs", out var docs) ? (docs, "doc") : (default, "");
        if (list.ValueKind != JsonValueKind.Array) return [];
        return [.. list.EnumerateArray().Where(x => x.TryGetProperty(item, out _)).Select(x => x.GetProperty(item)).Select(x => new OnlineBook
        {
            Title = Text(x, "bookname") ?? "", Volume = Text(x, "vol"), Authors = OnlineMatcher.SplitAuthors(Text(x, "authors")), Isbns = Values(Text(x, "isbn13")),
            Kdc = Text(x, "class_no"), AddCode = Text(x, "addition_symbol"),
        })];
    }

    // ── Google Books ──

    private static IReadOnlyList<OnlineBook> ReadGoogle(HttpStatusCode status, JsonElement root)
    {
        const OnlineProvider provider = OnlineProvider.GoogleBooks;
        if (root.TryGetProperty("error", out var error))
        {
            var all = error.GetRawText();
            bool Has(string text) => all.Contains(text, StringComparison.OrdinalIgnoreCase);
            // 짧은 시간의 한도도 429로 오므로, 하루 한도인지는 문구로 구분한다.
            throw new ProviderException(provider,
                Has("dailyLimitExceeded") || Has("per day") || Has("PerDay") ? ProviderFailure.LimitReached
                : status == HttpStatusCode.TooManyRequests || Has("rateLimitExceeded") || Has("RESOURCE_EXHAUSTED") ? ProviderFailure.TooFast
                : Has("API_KEY") || Has("API key") || Has("keyInvalid") || Has("SERVICE_DISABLED") || Has("accessNotConfigured") || status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? ProviderFailure.InvalidKey
                : ProviderFailure.Temporary);
        }
        CheckStatus(provider, status);
        if (!root.TryGetProperty("items", out var items)) return [];
        return [.. items.EnumerateArray().Where(x => x.TryGetProperty("volumeInfo", out _)).Select(x => x.GetProperty("volumeInfo")).Select(x => new OnlineBook
        {
            Title = Text(x, "title") ?? "", Authors = Strings(x, "authors"), Language = Text(x, "language"),
            Isbns = x.TryGetProperty("industryIdentifiers", out var ids) ? [.. ids.EnumerateArray().Select(i => Text(i, "identifier")).OfType<string>()] : [],
            Categories = [.. Strings(x, "categories").Concat(Text(x, "mainCategory") is { } main ? [main] : []).Distinct()],
        })];
    }

    // ── Apple Books: 첫 번째 장르가 대표 장르이고, 결과에 ISBN이 없다 ──

    private static IReadOnlyList<OnlineBook> ReadApple(HttpStatusCode status, JsonElement root, string? isbn)
    {
        const OnlineProvider provider = OnlineProvider.AppleBooks;
        // 키가 없는 서비스라 403은 요청이 너무 잦다는 뜻이다.
        if (status == HttpStatusCode.Forbidden) throw new ProviderException(provider, ProviderFailure.TooFast);
        CheckStatus(provider, status);
        if (!root.TryGetProperty("results", out var results)) throw new ProviderException(provider, ProviderFailure.Temporary);
        return [.. results.EnumerateArray().Where(x => Text(x, "trackName") is not null).Select(x => new OnlineBook
        {
            Title = Text(x, "trackName")!, Authors = Text(x, "artistName")?.Split([',', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [],
            Isbns = isbn is null ? [] : [isbn], Categories = [.. Strings(x, "genres").Where(g => g != "Books")],
        })];
    }

    // ── 예스24: 찾지 못하면 404와 오류 코드가 온다 ──

    private static IReadOnlyList<OnlineBook> ReadYes24(HttpStatusCode status, JsonElement root)
    {
        const OnlineProvider provider = OnlineProvider.Yes24;
        if (Text(root, "errorCode") is { } code && (code.StartsWith("SEARCH_00", StringComparison.Ordinal) || code.StartsWith("GOODS_00", StringComparison.Ordinal))) return [];
        // 초당 한도도 429로 오므로, 하루 한도인지는 문구로 구분한다.
        if (status == HttpStatusCode.TooManyRequests && Text(root, "message") is { } message && (message.Contains("일일", StringComparison.Ordinal) || message.Contains("하루", StringComparison.Ordinal) || message.Contains("1일", StringComparison.Ordinal)))
            throw new ProviderException(provider, ProviderFailure.LimitReached);
        if (Text(root, "errorCode")?.StartsWith("AUTH_", StringComparison.Ordinal) == true) throw new ProviderException(provider, ProviderFailure.InvalidKey);
        CheckStatus(provider, status);
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new ProviderException(provider, ProviderFailure.Temporary);
        return [.. items.EnumerateArray().Where(x => Text(x, "title") is not null).Select(x =>
        {
            var (authors, isTranslated) = Yes24Reader.ReadAuthors(Text(x, "author"));
            var category = Text(x, "goodsSortNm");
            return new OnlineBook
            {
                Title = Text(x, "title")!, Authors = authors, Isbns = [.. new[] { Text(x, "isbn13"), Text(x, "isbn10") }.OfType<string>()], Categories = category is null ? [] : [category],
                Language = isTranslated || category?.StartsWith("외국도서", StringComparison.Ordinal) == true ? null : "ko", Link = Yes24Reader.ReadLink(Text(x, "link")),
            };
        })];
    }

    private static void CheckStatus(OnlineProvider provider, HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new ProviderException(provider, status switch
        {
            HttpStatusCode.TooManyRequests => ProviderFailure.TooFast,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProviderFailure.InvalidKey,
            _ => ProviderFailure.Temporary,
        });
    }

    // "1일 500건 이상 요청 시 IP 등록이 필요합니다"
    private static bool LooksLikeLimit(string? message) => message is not null && (message.Contains("1일", StringComparison.Ordinal) || message.Contains("초과", StringComparison.Ordinal) || message.Contains("한도", StringComparison.Ordinal));

    /// <summary>글자나 숫자 값. 비어 있으면 null.</summary>
    private static string? Text(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)) return null;
        var text = value.ValueKind switch { JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetRawText(), _ => null };
        return string.IsNullOrWhiteSpace(text) ? null : WebUtility.HtmlDecode(text).Trim();
    }

    private static IReadOnlyList<string> Strings(JsonElement parent, string name) => parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
        ? [.. list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

    private static IReadOnlyList<string> Values(string? text) => text is null ? [] : [.. text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)];
}
