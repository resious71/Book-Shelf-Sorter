using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Online;

/// <summary>온라인에서 찾은 표지 하나.</summary>
/// <param name="IsSure">제목, 저자, 권이 모두 같아 미리 골라 둘 만한지 여부.</param>
public sealed record FoundCover(string Title, string Detail, byte[] Image, bool IsSure);

/// <summary>표지가 없는 책의 표지를 국립중앙도서관에서 찾는다(R116). 다른 서비스는 약관이 표지를 저장하지 못하게 하므로 쓰지 않는다. 보내는 것은 ISBN, 제목, 저자뿐이다(R9).</summary>
public sealed class CoverFinder(OnlineClient client, OnlineStore store, string key, int limit, TimeSpan? interval = null)
{
    public const OnlineProvider Provider = OnlineProvider.NationalLibrary;
    private const int PageSize = 100, MaxPages = 3, MaxCovers = 6, MaxCoversOfMany = 3;
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromSeconds(1);
    private long _nextAt;

    /// <param name="accept">그릴 수 있는 그림인지 확인한다.</param>
    /// <param name="found">책마다 찾은 표지를 알린다. 찾지 못했으면 빈 목록이다.</param>
    /// <returns>끝까지 찾지 못한 까닭. 모두 찾아봤으면 빈 글.</returns>
    public async Task<string> FindAsync(IReadOnlyList<BookItem> books, Func<byte[], bool> accept, Action<BookItem, IReadOnlyList<FoundCover>> found, CancellationToken ct)
    {
        using var session = store.Open();
        try
        {
            // 같은 제목과 저자의 여러 권은 한 번만 묻는다.
            foreach (var group in books.GroupBy(OnlineStage.KeyOf))
            {
                var first = group.First();
                var target = new OnlineTarget(first.SearchTitle, first.Authors.FirstOrDefault(), first.AuthorKeys, group.SelectMany(x => x.RuleAuthorKeys).Where(x => x.Length > 0).ToHashSet());
                var (level, listed) = target.Title.Length == 0 ? (Confidence.None, []) : await SearchAsync(target, session, ct).ConfigureAwait(false);
                var rest = new System.Collections.Concurrent.ConcurrentBag<(BookItem Book, string Isbn)>(); // 제목으로 찾지 못해 ISBN으로 한 번 더 물을 책
                await Parallel.ForEachAsync(group, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (book, token) =>
                {
                    var covers = await LoadAsync(Pick(book, level, listed), books.Count == 1 ? MaxCovers : MaxCoversOfMany, accept, token).ConfigureAwait(false);
                    if (covers.Count == 0 && MetadataText.FindIsbn(book.Book.Metadata.Isbn) is { } isbn) rest.Add((book, isbn));
                    else found(book, covers);
                }).ConfigureAwait(false);
                foreach (var (book, isbn) in rest)
                {
                    var (sure, _, same) = OnlineMatcher.Find(target, isbn, await AskAsync(OnlineQuery.ByIsbn(isbn), 1, session, ct).ConfigureAwait(false));
                    found(book, await LoadAsync([.. same.Where(x => x.Cover is not null).Select(x => (x, sure == Confidence.High))], MaxCovers, accept, ct).ConfigureAwait(false));
                }
            }
            return "";
        }
        catch (ProviderException e)
        {
            if (e.Failure == ProviderFailure.LimitReached) session.Block(Provider, DateTime.UtcNow);
            return e.Message;
        }
    }

    private async Task<(Confidence, IReadOnlyList<OnlineBook>)> SearchAsync(OnlineTarget target, OnlineStore.Session session, CancellationToken ct)
    {
        // 저자를 적는 방법이 달라 찾지 못하면 제목으로만 찾는다. 같은 책인지는 저자까지 보고 정한다.
        foreach (var query in target.Author is null ? [OnlineQuery.ByTitle(target.Title, null)] : new[] { OnlineQuery.ByTitle(target.Title, target.Author), OnlineQuery.ByTitle(target.Title, null) })
        {
            var all = new List<OnlineBook>();
            for (var page = 1; page <= MaxPages; page++)
            {
                var books = await AskAsync(query, page, session, ct).ConfigureAwait(false);
                all.AddRange(books);
                if (books.Count < PageSize) break;
            }
            var (level, _, same) = OnlineMatcher.Find(target, null, all);
            if (same.Any(x => x.Cover is not null)) return (level, same);
        }
        return (Confidence.None, []);
    }

    /// <summary>권이 같은 책의 표지를 고른다. 권을 적지 않은 책은 그다음으로 보여주고 미리 고르지 않는다.</summary>
    internal static IReadOnlyList<(OnlineBook Book, bool IsSure)> Pick(BookItem book, Confidence level, IReadOnlyList<OnlineBook> listed)
    {
        var all = listed.Where(x => x.Cover is not null).Select(x => (Book: x, Volume: OnlineMatcher.VolumeOf(x))).DistinctBy(x => x.Book.Cover).ToList();
        if (book.Volume?.Start is { } volume)
        {
            var same = all.Where(x => x.Volume == volume).ToList();
            return same.Count > 0 ? [.. same.Select(x => (x.Book, level == Confidence.High))] : [.. all.Where(x => x.Volume is null).Select(x => (x.Book, false))];
        }
        return [.. all.OrderBy(x => x.Volume is not null).Select(x => (x.Book, level == Confidence.High && x.Volume is null))];
    }

    private async Task<IReadOnlyList<FoundCover>> LoadAsync(IReadOnlyList<(OnlineBook Book, bool IsSure)> books, int max, Func<byte[], bool> accept, CancellationToken ct)
    {
        var covers = new List<FoundCover>();
        foreach (var (book, isSure) in books.Take(max * 2)) // 받지 못하는 그림이 있으면 다음 것을 본다.
        {
            if (covers.Count == max) break;
            if (await client.LoadCoverAsync(book.Cover!, ct).ConfigureAwait(false) is not { } image || !CoverReader.IsImage(image) || !accept(image)) continue;
            covers.Add(new FoundCover(book.Volume is { Length: > 0 } volume && !book.Title.Contains(volume, StringComparison.Ordinal) ? $"{book.Title} {volume}" : book.Title,
                string.Join(" · ", new[] { string.Join(", ", book.Authors), book.Publisher ?? "", book.Year ?? "" }.Where(x => x.Length > 0)), image, isSure));
        }
        return covers;
    }

    private async Task<IReadOnlyList<OnlineBook>> AskAsync(OnlineQuery query, int page, OnlineStore.Session session, CancellationToken ct)
    {
        var (count, isBlocked) = session.Usage(Provider, DateTime.UtcNow);
        if (isBlocked || limit > 0 && count >= limit) throw new ProviderException(Provider, ProviderFailure.LimitReached);
        for (var attempt = 0; ; attempt++)
        {
            var wait = _nextAt - Environment.TickCount64;
            if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
            _nextAt = Environment.TickCount64 + (long)_interval.TotalMilliseconds;
            session.AddRequest(Provider, DateTime.UtcNow);
            try { return await client.SearchAsync(Provider, key, query, ct, PageSize, page).ConfigureAwait(false); }
            catch (ProviderException e) when (attempt == 0 && e.Failure is ProviderFailure.Temporary or ProviderFailure.TooFast)
            {
                await Task.Delay(_interval * 3, ct).ConfigureAwait(false);
            }
        }
    }
}
