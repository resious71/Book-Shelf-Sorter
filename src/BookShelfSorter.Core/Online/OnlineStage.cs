using System.Collections.Concurrent;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Online;

public sealed record OnlineOptions
{
    /// <summary>조회할 수 있는 서비스와 인증키.</summary>
    public IReadOnlyDictionary<OnlineProvider, string> Keys { get; init; } = new Dictionary<OnlineProvider, string>();
    public IReadOnlyDictionary<OnlineProvider, int> Limits { get; init; } = new Dictionary<OnlineProvider, int>();
    /// <summary>저장된 결과만 쓰고 새로 조회하지 않는다. 목록을 고친 뒤 다시 계산할 때 쓴다.</summary>
    public bool SavedOnly { get; init; }
    /// <summary>같은 서비스에 요청하는 간격.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>남은 조회를 그만두고, 지금까지 찾은 정보로 분류를 끝낸다.</summary>
    public CancellationToken Stop { get; init; }
}

/// <summary>온라인 도서 정보로 분류하는 단계(R6). 조회하지 못해도 예외를 내지 않아 오프라인 분류는 끝까지 진행된다(R14).</summary>
public sealed class OnlineStage(OnlineClient client, OnlineStore store, OnlineOptions options) : IAutoStage
{
    private const int MaxIsbns = 3;
    private const int MaxFailures = 3;
    private readonly Dictionary<OnlineProvider, Lane> _lanes = ProviderInfo.All.ToDictionary(x => x.Id, _ => new Lane());
    private readonly ConcurrentDictionary<BookItem, byte> _missed = new();
    /// <summary>지금 묻고 있는 서비스. 함께 진행하는 조회마다 하나씩이다.</summary>
    private readonly Dictionary<object, OnlineProvider> _asking = [];

    public Action<string>? DetailChanged { get; set; }

    private void ShowAsking(object lane, OnlineProvider? provider)
    {
        lock (_asking)
        {
            if (provider is { } id) _asking[lane] = id;
            else _asking.Remove(lane);
            DetailChanged?.Invoke(string.Join(", ", _asking.Values.Distinct().Order().Select(x => ProviderInfo.Of(x).ShortName)));
        }
    }

    private sealed class Lane
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long NextAt;
        public int Failures;
        public volatile string? Stopped;
    }

    private sealed class Unit(OnlineTarget target, IReadOnlyList<BookItem> books, IReadOnlyList<string> isbns)
    {
        public OnlineTarget Target => target;
        public IReadOnlyList<BookItem> Books => books;
        public IReadOnlyList<string> Isbns => isbns;
        public bool IsKorean { get; } = isbns.Count > 0
            ? isbns[0].StartsWith("97889", StringComparison.Ordinal) || isbns[0].StartsWith("97911", StringComparison.Ordinal)
            : target.Title.Any(x => x is >= '가' and <= '힣');
        /// <summary>함께 진행하는 조회를 구분하는 이름.</summary>
        public object Lane => IsKorean;
        /// <summary>조회했다면 찾았을 수도 있는 서비스가 남아 있다.</summary>
        public bool IsIncomplete;
    }

    public string Name => options.SavedOnly ? "저장된 도서 정보 확인하는 중" : "온라인 도서 정보 조회하는 중";
    public bool ChecksSeries => true;

    /// <summary>끝난 뒤 사용자에게 알릴 내용. 모두 조회했으면 빈 문자열.</summary>
    public string Report
    {
        get
        {
            if (options.SavedOnly) return "";
            var problems = _lanes.Values.Select(x => x.Stopped).OfType<string>().ToList();
            if (_missed.IsEmpty) return string.Join(" ", problems);
            var why = problems.Count > 0 ? string.Join(" ", problems) + " " : "";
            return $"{why}온라인 조회를 마치지 못한 책이 {_missed.Count:N0}권 있습니다. 조회한 결과는 저장했으니, 나중에 다시 분류하면 이어서 조회합니다.";
        }
    }

    public async Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct)
    {
        var units = new List<Unit>();
        foreach (var group in books.GroupBy(KeyOf))
        {
            var first = group.First();
            var isbns = group.Select(x => MetadataText.FindIsbn(x.Book.Metadata.Isbn)).OfType<string>().Distinct().Take(MaxIsbns).ToList();
            if (first.SearchTitle.Length == 0 && isbns.Count == 0)
            {
                foreach (var book in group) done(book, null);
                continue;
            }
            var possible = group.SelectMany(x => x.RuleAuthorKeys).Where(x => x.Length > 0).ToHashSet();
            units.Add(new Unit(new OnlineTarget(first.SearchTitle, first.Authors.FirstOrDefault(), first.AuthorKeys, possible), [.. group], isbns));
        }
        if (units.Count == 0) return;
        using var session = store.Open();
        // 한국 책과 외국 책은 다른 서비스에서 찾으므로 함께 진행한다.
        await Task.WhenAll(units.GroupBy(x => x.IsKorean).Select(x => Task.Run(() => RunLaneAsync(x, session, catalog, done, ct), ct))).ConfigureAwait(false);
    }

    /// <summary>OCR로 찾은 제목이나 ISBN으로 한 권을 다시 찾는다.</summary>
    public async Task<StageResult?> LookUpAsync(BookItem book, OnlineTarget target, string? isbn, GenreCatalog catalog, CancellationToken ct)
    {
        using var session = store.Open();
        var unit = new Unit(target, [book], isbn is null ? [] : [isbn]);
        StageResult? result;
        try { result = await FindAsync(unit, session, catalog, ct, book).ConfigureAwait(false); }
        finally { ShowAsking(book, null); }
        if (result?.Classification.Genre is not null) _missed.TryRemove(book, out _);
        else if (unit.IsIncomplete) _missed[book] = 0;
        return result;
    }

    // 저자일 수도 있는 이름까지 같아야 같은 책으로 본다. "선택 - 김철수"와 "선택 - 이영희"는 따로 찾는다.
    // 같은 제목과 저자의 여러 권은 한 번만 조회한다. 제목을 모르면 ISBN마다 따로 조회한다.
    internal static (string, string) KeyOf(BookItem book) => book.SearchTitle.Length == 0
        ? ("", book.Book.Metadata.Isbn ?? "")
        : (TextKey.ForTitle(book.SearchTitle), string.Join('|', book.RuleAuthorKeys.Order(StringComparer.Ordinal)));

    private async Task RunLaneAsync(IEnumerable<Unit> units, OnlineStore.Session session, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct)
    {
        object? lane = null;
        foreach (var unit in units)
        {
            ct.ThrowIfCancellationRequested();
            var result = await FindAsync(unit, session, catalog, ct).ConfigureAwait(false);
            if (unit.IsIncomplete && result is null or { Classification.Genre: null })
                foreach (var book in unit.Books) _missed[book] = 0;
            foreach (var book in unit.Books) done(book, result);
            lane = unit.Lane;
        }
        if (lane is not null) ShowAsking(lane, null);
    }

    private IEnumerable<OnlineProvider> OrderOf(Unit unit)
    {
        OnlineProvider[] korean = [OnlineProvider.NationalLibrary, OnlineProvider.Data4Library, OnlineProvider.Yes24], foreign = [OnlineProvider.GoogleBooks];
        // Apple에는 외국 책만 있다. 찾을 수 없는 한글 제목은 보내지 않는다(R74).
        if (!unit.IsKorean && !unit.Target.Title.Any(x => x is >= '가' and <= '힣')) foreign = [.. foreign, OnlineProvider.AppleBooks];
        if (options.SavedOnly) return unit.IsKorean ? [.. korean, .. foreign] : [.. foreign, .. korean];
        var (first, second) = unit.IsKorean ? (korean, foreign) : (foreign, korean);
        var usable = first.Where(options.Keys.ContainsKey).ToList();
        return usable.Count > 0 ? usable : second.Where(options.Keys.ContainsKey); // 알맞은 서비스의 키가 없으면 다른 서비스라도 쓴다.
    }

    /// <summary>ISBN으로 먼저 찾고, 없으면 제목과 저자로 찾는다. 장르를 찾으면 멈춘다.</summary>
    private async Task<StageResult?> FindAsync(Unit unit, OnlineStore.Session session, GenreCatalog catalog, CancellationToken ct, object? lane = null)
    {
        StageResult? best = null;
        var queries = unit.Isbns.Select(OnlineQuery.ByIsbn).ToList();
        if (unit.Target.Title.Length > 0) queries.Add(OnlineQuery.ByTitle(unit.Target.Title, unit.Target.Author));
        foreach (var query in queries)
            foreach (var provider in OrderOf(unit))
            {
                // 전자책의 ISBN은 종이책과 달라 거의 찾지 못하므로, 제목을 알면 제목으로만 찾는다.
                if (provider == OnlineProvider.AppleBooks && query.Isbn is not null && unit.Target.Title.Length > 0) continue;
                if (await AskAsync(provider, query, unit, session, catalog, lane ?? unit.Lane, ct).ConfigureAwait(false) is not { Match: > 0 } answer) continue;
                var result = Classify(provider, answer, catalog);
                if (result.Classification.Genre is not null) return result with { Series = result.Series ?? best?.Series };
                best ??= result;
            }
        return best;
    }

    private async Task<OnlineAnswer?> AskAsync(OnlineProvider provider, OnlineQuery query, Unit unit, OnlineStore.Session session, GenreCatalog catalog, object lane, CancellationToken ct)
    {
        var key = $"{query.Isbn}|{TextKey.ForTitle(unit.Target.Title)}|{string.Join(',', unit.Target.PossibleAuthorKeys.Order(StringComparer.Ordinal))}";
        if (session.Find(provider, key, DateTime.UtcNow) is { } saved) return saved;
        if (options.SavedOnly) return null;
        var found = await RequestAsync(provider, query, session, () => ShowAsking(lane, provider), ct).ConfigureAwait(false);
        if (found is null)
        {
            unit.IsIncomplete = true;
            return null;
        }
        var answer = Judge(provider, unit.Target, query, found, catalog);
        session.Save(provider, key, answer, DateTime.UtcNow);
        return answer;
    }

    /// <returns>조회하지 못했으면 null.</returns>
    private async Task<IReadOnlyList<OnlineBook>?> RequestAsync(OnlineProvider provider, OnlineQuery query, OnlineStore.Session session, Action asking, CancellationToken ct)
    {
        var lane = _lanes[provider];
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, options.Stop);
        try
        {
            await lane.Gate.WaitAsync(either.Token).ConfigureAwait(false);
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    if (lane.Stopped is not null) return null;
                    var (count, isBlocked) = session.Usage(provider, DateTime.UtcNow);
                    var limit = options.Limits.TryGetValue(provider, out var mine) ? mine : ProviderInfo.Of(provider).DailyLimit;
                    if (isBlocked || limit > 0 && count >= limit)
                    {
                        lane.Stopped = ProviderException.Describe(provider, ProviderFailure.LimitReached);
                        return null;
                    }
                    asking();
                    var wait = lane.NextAt - Environment.TickCount64;
                    if (wait > 0) await Task.Delay((int)wait, either.Token).ConfigureAwait(false);
                    lane.NextAt = Environment.TickCount64 + (long)options.Interval.TotalMilliseconds * ProviderInfo.Of(provider).Pace;
                    session.AddRequest(provider, DateTime.UtcNow);
                    try
                    {
                        var found = await client.SearchAsync(provider, options.Keys[provider], query, either.Token).ConfigureAwait(false);
                        lane.Failures = 0;
                        return found;
                    }
                    catch (ProviderException e)
                    {
                        if (e.Failure == ProviderFailure.LimitReached) session.Block(provider, DateTime.UtcNow);
                        if (e.Failure is ProviderFailure.LimitReached or ProviderFailure.InvalidKey)
                        {
                            lane.Stopped = e.Message;
                            return null;
                        }
                        // 잠깐의 문제일 수 있으므로 한두 번 다시 해 본다.
                        if (attempt < (e.Failure == ProviderFailure.TooFast ? 2 : 1))
                        {
                            await Task.Delay(options.RetryDelay * (e.Failure == ProviderFailure.TooFast ? 4 * (attempt + 1) : 1), either.Token).ConfigureAwait(false);
                            continue;
                        }
                        if (e.Failure != ProviderFailure.Temporary || ++lane.Failures >= MaxFailures) lane.Stopped = e.Message;
                        return null;
                    }
                }
            }
            finally
            {
                lane.Gate.Release();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // 사용자가 남은 조회를 그만두었다.
        }
    }

    private static OnlineAnswer Judge(OnlineProvider provider, OnlineTarget target, OnlineQuery query, IReadOnlyList<OnlineBook> found, GenreCatalog catalog)
    {
        var (level, by, books) = OnlineMatcher.Find(target, query.Isbn, found);
        if (level == Confidence.None) return OnlineAnswer.NotFound;
        var answer = new OnlineAnswer(level) { MatchedBy = by };
        if (ProviderInfo.Of(provider).IsLibrary)
        {
            var numbered = books.FirstOrDefault(x => KdcMapper.Map(x.Kdc, x.AddCode) is not null && x.Kdc is not null) ?? books.FirstOrDefault(x => KdcMapper.Map(x.Kdc, x.AddCode) is not null);
            return answer with { Kdc = numbered?.Kdc, AddCode = numbered?.AddCode, Series = OnlineMatcher.ReadSeries(target, books) };
        }
        if (provider == OnlineProvider.Yes24)
        {
            // 약관이 서점의 자료를 모아 두지 못하게 하므로, 우리 장르로 바꾼 결과와 출처만 남긴다(R97).
            answer = answer with { Series = OnlineMatcher.ReadSeries(target, books), Link = books.Select(x => x.Link).FirstOrDefault(x => x is not null) };
            var key = TextKey.ForTitle(target.Title);
            var same = books.Where(x => TextKey.ForTitle(x.Title) == key).ToList();
            return Yes24Reader.PickGenre(same.Count > 0 ? same : books, catalog) is { } genre ? answer with
            {
                Genre = genre.Genre, SubGenre = genre.SubGenre, IsRough = genre.IsRough, Conflict = genre.Conflict, Link = genre.Link ?? answer.Link,
            } : answer;
        }
        if (provider == OnlineProvider.AppleBooks) return PickApple(target, books, catalog) is { } picked ? answer with
        {
            Genre = picked.Genre, SubGenre = picked is { IsBroad: true, Genre: "소설", SubGenre: null } ? "외국소설" : picked.SubGenre,
            IsBroad = picked.IsBroad, IsRough = picked is { IsBroad: true, Genre: "소설", SubGenre: null },
        } : answer;
        // Google의 API 약관은 응답을 오래 보관하지 못하게 하므로, 우리 장르로 바꾼 결과만 남긴다.
        if (GenreMapper.Map(books.SelectMany(x => x.Categories).Distinct(), catalog, out var conflict) is not { } match) return answer;
        var isRough = match.IsBroad && match.Genre == "소설" && match.SubGenre is null;
        return answer with
        {
            Genre = match.Genre, SubGenre = isRough ? books.Any(x => x.Language == "ko") ? "한국소설" : "외국소설" : match.SubGenre,
            IsBroad = match.IsBroad, IsRough = isRough, Conflict = conflict,
        };
    }

    /// <summary>대표 장르로 정하고, 뒤에 적힌 같은 장르의 자세한 이름이 있으면 서브 장르로 쓴다. 만화판처럼 부제목이 붙은 다른 책보다 제목이 같은 책을 먼저 본다.</summary>
    private static GenreMatch? PickApple(OnlineTarget target, IReadOnlyList<OnlineBook> books, GenreCatalog catalog)
    {
        var key = TextKey.ForTitle(target.Title);
        var best = books.FirstOrDefault(x => TextKey.ForTitle(x.Title) == key) ?? books[0];
        var matches = best.Categories.Select(x => GenreMapper.Map([x], catalog, out _)).OfType<GenreMatch>().ToList();
        if (matches.Count == 0) return null;
        var same = matches.Where(x => x.Genre == matches[0].Genre).ToList();
        return same.FirstOrDefault(x => x.SubGenre is not null) ?? same.FirstOrDefault(x => !x.IsBroad) ?? same[0];
    }

    private static StageResult Classify(OnlineProvider provider, OnlineAnswer answer, GenreCatalog catalog)
    {
        var name = ProviderInfo.Of(provider).Name;
        var kdc = !ProviderInfo.Of(provider).IsLibrary ? null : KdcMapper.Map(answer.Kdc, answer.AddCode);
        var (wanted, wantedSub, isRough, conflict) = kdc is null ? (answer.Genre, answer.SubGenre, answer.IsRough, answer.Conflict) : (kdc.Genre, kdc.SubGenre, kdc.IsRough, kdc.Conflict);
        if (!catalog.TryResolve(wanted, wantedSub, out var genre, out var sub)) return new StageResult(Classification.Classification.Unknown) { Series = answer.Series };
        var isExact = sub is not null || !catalog.HasSubGenres(genre);
        var level = isRough || answer.IsBroad || conflict is not null ? Confidence.Low : isExact ? answer.Match : Confidence.Medium;
        var number = answer.Kdc is not null ? $"KDC {answer.Kdc}, " : answer.AddCode is not null && kdc is not null ? $"부가기호 {answer.AddCode}, " : "";
        return new StageResult(new Classification.Classification(genre, sub, ClassificationSource.Automatic, level, $"{name}({number}{answer.MatchedBy} 일치)",
            IsProvisional: level == Confidence.Low || !isExact) { Method = ClassificationMethod.Online, Link = answer.Link }, conflict) 
        {
            IsRough = isRough, Series = answer.Series, IsGenreSure = conflict is null && answer.Match >= Confidence.Medium && (isRough || !answer.IsBroad),
        };
    }
}
