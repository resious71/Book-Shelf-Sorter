using System.Security.Cryptography;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Ai;

public sealed record AiOptions
{
    public string Key { get; init; } = "";
    public AiModel Model { get; init; } = AiModel.Default;
    /// <summary>한 달 사용 한도(백만분의 1달러).</summary>
    public long MonthlyLimit { get; init; }
    /// <summary>저장된 답만 쓰고 새로 묻지 않는다.</summary>
    public bool SavedOnly { get; init; }
    /// <summary>권수와 예상 비용을 보여주고 진행할지 묻는다(R8).</summary>
    public Func<AiEstimate, Task<bool>> Confirm { get; init; } = _ => Task.FromResult(false);
    /// <summary>남은 질문을 그만둔다. 이미 보낸 요청은 요금이 나오므로 답을 받아 저장한다.</summary>
    public CancellationToken Stop { get; init; }
}

/// <summary>끝까지 판별하지 못한 책을 AI로 분류한다(R6, R8). 실패해도 앞 단계의 분류는 그대로 남는다.</summary>
public sealed class AiStage(AiClient client, AiStore store, AiOptions options) : IAutoStage
{
    public const int BooksPerRequest = 20;
    private const int Parallelism = 3, MaxFailures = 3;
    // 설계의 어림값: 책마다 답 50토큰, 요청마다 생각 1,000토큰
    private const int LikelyOutputPerBook = 50, LikelyThinking = 1000;

    private volatile string? _stopped;
    private int _failures, _classified, _missed;
    private long _spent, _used;
    private bool _hasAsked, _isDeclined;

    private sealed record Unit(AiBook Book, string Query, IReadOnlyList<BookItem> Items);

    public string Name => options.SavedOnly ? "저장된 AI 답 확인하는 중" : "AI로 분류하는 중";

    public string Report => options.SavedOnly || _missed == 0 ? _stopped ?? ""
        : $"{_stopped} AI로 확인하지 못한 책이 {_missed:N0}권 있습니다. 받은 답은 저장했으니, 다시 분류하면 이어서 묻습니다.".Trim();

    /// <summary>실제 사용량(R8). 새로 묻지 않았으면 빈 문자열.</summary>
    public string UsageText => _isDeclined ? "AI 분류를 건너뛰었습니다." : !_hasAsked || _classified == 0 && _spent == 0 ? ""
        : $"AI로 {_classified:N0}권을 분류했습니다. 이번 사용 요금 {Dollars(_spent)}, 이번 달 {Dollars(_used)} / 한도 {Dollars(options.MonthlyLimit)}";

    public static string Dollars(long micro) => micro is > 0 and < 10_000 ? "$0.01 미만" : $"${micro / 1_000_000m:0.00}";

    public async Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct)
    {
        var labels = new GenreLabels(catalog);
        using var session = store.Open();
        var waiting = new List<Unit>();
        // 시리즈는 한 번만 묻는다.
        foreach (var group in books.GroupBy(x => x.SearchTitle.Length == 0 ? ("", x.Book.FileName) : OnlineStage.KeyOf(x)))
        {
            var unit = CreateUnit([.. group]);
            if (session.Find(options.Model.Id, unit.Query, labels, options.SavedOnly) is { } saved) Finish(unit, saved.Choice, saved.Model, labels, catalog, done);
            else waiting.Add(unit);
        }
        if (waiting.Count == 0) return;
        if (options.SavedOnly || options.Stop.IsCancellationRequested || !await options.Confirm(Estimate(waiting, labels, session)).ConfigureAwait(false))
        {
            _isDeclined = !options.SavedOnly;
            foreach (var unit in waiting) Finish(unit, null, options.Model, labels, catalog, done);
            return;
        }
        ct.ThrowIfCancellationRequested();
        _hasAsked = true;
        await Parallel.ForEachAsync(waiting.Chunk(BooksPerRequest), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (units, token) => await AskAsync(units, labels, catalog, session, done, token).ConfigureAwait(false)).ConfigureAwait(false);
        _used = session.Used();
    }

    private static Unit CreateUnit(IReadOnlyList<BookItem> items)
    {
        // OCR로 읽은 제목은 넣지 않는다. 파일명과 파일에 적힌 제목, 저자만 보낸다.
        var first = items[0];
        var book = new AiBook(Path.GetFileNameWithoutExtension(first.Book.FileName), first.Book.Metadata.Title, first.Authors.Count == 0 ? null : string.Join(", ", first.Authors.Take(3)));
        return new Unit(book, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{book.File}\n{book.Title}\n{book.Author}"))), items);
    }

    private AiEstimate Estimate(List<Unit> units, GenreLabels labels, AiStore.Session session)
    {
        var cost = units.Chunk(BooksPerRequest).Sum(x => options.Model.Cost(AiClient.LikelyInput(labels, [.. x.Select(u => u.Book)]), LikelyThinking + LikelyOutputPerBook * x.Length));
        return new AiEstimate(options.Model, units.Sum(x => x.Items.Count), units.Count, cost, session.Used(), options.MonthlyLimit);
    }

    private async Task AskAsync(Unit[] units, GenreLabels labels, GenreCatalog catalog, AiStore.Session session, Action<BookItem, StageResult?> done, CancellationToken ct)
    {
        AiBook[] books = [.. units.Select(x => x.Book)];
        AiReply? reply = null;
        if (_stopped is null && !options.Stop.IsCancellationRequested)
        {
            var maxCost = options.Model.Cost(AiClient.MaxInput(labels, books), AiClient.MaxOutput);
            if (session.Reserve(options.Model.Id, maxCost, options.MonthlyLimit) is not { } id)
                _stopped ??= $"AI: 다음 요청이 이번 달 사용 한도({Dollars(options.MonthlyLimit)})를 넘을 수 있어 멈췄습니다.";
            else
                reply = await SendAsync(id, maxCost, labels, books, session, ct).ConfigureAwait(false);
        }
        if (reply?.IsRejected == true && units.Length > 1)
        {
            foreach (var half in units.Chunk((units.Length + 1) / 2)) await AskAsync(half, labels, catalog, session, done, ct).ConfigureAwait(false);
            return;
        }
        for (var i = 0; i < units.Length; i++)
        {
            // 한 권만 물었는데도 답을 받지 못하는 책은 모르는 책으로 저장해, 다시 묻느라 요금이 나오지 않게 한다.
            var choice = reply?.IsRejected == true ? new AiChoice(null, false) : reply?.Choices[i];
            if (choice is not null) session.Save(options.Model.Id, units[i].Query, labels, choice);
            else Interlocked.Add(ref _missed, units[i].Items.Count);
            if (choice?.Label is not null) Interlocked.Add(ref _classified, units[i].Items.Count);
            Finish(units[i], choice, options.Model, labels, catalog, done);
        }
    }

    private async Task<AiReply?> SendAsync(long id, long maxCost, GenreLabels labels, AiBook[] books, AiStore.Session session, CancellationToken ct)
    {
        try
        {
            var reply = await client.AskAsync(options.Key, options.Model, labels, books, ct).ConfigureAwait(false);
            var cost = options.Model.Cost(reply.InputTokens, reply.OutputTokens);
            session.Settle(id, cost, reply.InputTokens, reply.OutputTokens);
            Interlocked.Add(ref _spent, cost);
            Interlocked.Exchange(ref _failures, 0);
            return reply;
        }
        catch (AiException e)
        {
            // 요금이 나왔는지 모르면 최대 요금을 쓴 것으로 남긴다.
            if (e.MayBeBilled) Interlocked.Add(ref _spent, maxCost);
            else session.Settle(id, 0, 0, 0);
            if (e.Failure != AiFailure.Temporary || Interlocked.Increment(ref _failures) >= MaxFailures) _stopped ??= e.Message;
            return null;
        }
    }

    private void Finish(Unit unit, AiChoice? choice, AiModel model, GenreLabels labels, GenreCatalog catalog, Action<BookItem, StageResult?> done)
    {
        StageResult? result = null;
        if (labels.Find(choice?.Label) is { } found)
        {
            var isExact = found.SubGenre is not null || !catalog.HasSubGenres(found.Genre);
            result = new StageResult(new Classification.Classification(found.Genre, found.SubGenre, ClassificationSource.Automatic, choice!.IsSure ? Confidence.Medium : Confidence.Low,
                $"AI({model.Name}{(choice.IsSure ? "" : ", 짐작")})", IsProvisional: !choice.IsSure || !isExact) { Method = ClassificationMethod.Ai });
        }
        foreach (var book in unit.Items) done(book, result);
    }
}
