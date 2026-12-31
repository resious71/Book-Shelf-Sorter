using System.Collections.Concurrent;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Classification;

/// <param name="Series">시리즈 폴더 이름. 단권이면 null.</param>
/// <param name="ReviewReasons">확인이 필요한 이유. 없으면 비어 있다.</param>
public sealed record ClassifiedBook(
    BookItem Item, Classification Classification, string? Series, int SeriesVolumes, IReadOnlyList<string> ReviewReasons)
{
    public bool NeedsReview => ReviewReasons.Count > 0;
    /// <summary>대상 폴더 안의 저장 위치.</summary>
    public string Folder => Item.CurrentFolder is { } now && Classification.Genre is null ? now : ShelfPath.For(Classification.Genre, Classification.SubGenre, null, IsFlat) is var folder && Classification.Genre is not null && Series is not null
        ? Path.Combine(folder, SeriesFolderExists ? Series : ShelfPath.CleanFolderName(Series), OwnFolder)
        : folder;
    /// <summary>2단계 위치의 시리즈를 3단계 위치로 옮길 때, 시리즈 폴더 안에 사용자가 만든 폴더도 그대로 옮긴다.</summary>
    private string OwnFolder => Item is { CurrentFolder: { } now, Shelf: { IsFlat: true, Series: { } name } shelf } && name.Equals(Series, StringComparison.OrdinalIgnoreCase) &&
        Path.Combine(ShelfPath.For(shelf.Genre, shelf.SubGenre, null, true), name) + Path.DirectorySeparatorChar is var old && now.StartsWith(old, StringComparison.OrdinalIgnoreCase) ? now[old.Length..] : "";
    /// <summary>다시 분류했지만 이미 맞는 위치에 있어 옮기지 않는다. 시리즈 폴더 안에 사용자가 만든 폴더도 그대로 둔다.</summary>
    public bool StaysInPlace => Item.CurrentFolder is { } now && (now.Equals(Folder, StringComparison.OrdinalIgnoreCase) ||
        Series is not null && now.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    /// <summary>같은 자리에 시리즈 폴더가 이미 있어, 그 이름을 그대로 쓴다(R21).</summary>
    public bool SeriesFolderExists { get; init; }
    /// <summary>같은 시리즈나 같은 책이 2단계 위치에 정리되어 있다. 서로 나뉘지 않게 그 자리를 그대로 쓴다(R76).</summary>
    public bool IsFlat { get; init; }
    /// <summary>사용자가 시리즈를 묶거나 풀거나 이름을 바꿨는지 여부(R23).</summary>
    public bool SeriesEdited { get; init; }
    /// <summary>함께 분류되는 책. 한 권을 고치면 모두에 적용한다(R20).</summary>
    public required IReadOnlyList<BookItem> Group { get; init; }
}

/// <summary>직접 수정 → 사용자 규칙 → 자동 분류 순서로 장르를 정한다(R5).</summary>
public sealed class ClassificationService(CorrectionStore corrections, IReadOnlyList<IAutoStage> stages)
{
    /// <param name="more">파일 정보 다음에 쓸 온라인, OCR, AI 단계. 넘기지 않으면 외부로 아무것도 보내지 않는다.</param>
    /// <param name="found">뒤 단계가 책을 확인할 때마다 그때까지의 결과를 알린다(R72). 여러 스레드에서 부른다. 확정된 결과는 돌려주는 값이다.</param>
    public Task<IReadOnlyList<ClassifiedBook>> ClassifyAsync(
        IReadOnlyList<BookItem> books, AppSettings settings, IProgress<JobProgress>? progress, CancellationToken ct, TargetLibrary? library = null, IReadOnlyList<IAutoStage>? more = null,
        Action<IReadOnlyList<ClassifiedBook>>? found = null) =>
        Task.Run(() => ClassifyCoreAsync(books, settings, library, [.. stages, .. more ?? []], new ProgressReporter(progress), ct, found), ct);

    private async Task<IReadOnlyList<ClassifiedBook>> ClassifyCoreAsync(
        IReadOnlyList<BookItem> added, AppSettings settings, TargetLibrary? library, IReadOnlyList<IAutoStage> stages, ProgressReporter progress, CancellationToken ct,
        Action<IReadOnlyList<ClassifiedBook>>? found)
    {
        var catalog = new GenreCatalog(settings.Genres);
        var details = new DetailFinder(catalog);
        progress.StartStage("시리즈 찾는 중", added.Count);
        var edits = new Dictionary<BookItem, SeriesEdit>(corrections.FindSeriesEdits(added, ct));
        var keys = added.SelectMany(x => new[] { x.SeriesKey, x.FileTitleKey }).Concat(edits.Values.Select(x => TextKey.ForTitle(x.Name)));
        var shelved = library?.FindRelated(keys, settings.Genres, ct) ?? [];
        // 클라우드에만 있는 파일은 내용을 비교하려고 열면 안 된다.
        foreach (var (book, edit) in corrections.FindSeriesEdits([.. shelved.Where(x => x.Book.Status != BookStatus.CloudOnly)], ct)) edits[book] = edit;
        IReadOnlyList<BookItem> books = [.. added, .. shelved];
        var grouping = SeriesGrouper.Group(books, edits);
        var groupOf = grouping.Groups.SelectMany(g => g.Books.Select(b => (b, g))).ToDictionary(x => x.b, x => x.g);
        var results = new ConcurrentDictionary<BookItem, StageResult>();

        progress.StartStage("직접 수정한 분류 확인하는 중", books.Count);
        ApplyCorrections(books, grouping.Groups, catalog, results, ct);
        ApplyRules(added, settings.Rules, catalog, results);
        foreach (var book in shelved)
            results.TryAdd(book, new StageResult(new Classification(book.Shelf!.Genre, book.Shelf.SubGenre, ClassificationSource.Shelf, Confidence.High, "이미 정리된 위치")));

        var hints = new ConcurrentDictionary<BookItem, SeriesHint>();
        var isShown = false;
        var isAdded = found is null ? null : added.ToHashSet();
        ClassifiedBook Preview(BookItem x) => Settle(Finish(x, groupOf[x], results, grouping.Doubts, edits, details));
        foreach (var stage in stages)
        {
            ct.ThrowIfCancellationRequested();
            // 시리즈의 한 권이라도 확정되면 나머지 권은 다시 판별하지 않는다. 첫 단계는 엇갈림을 알 수 있게 모두 확인한다.
            var pending = grouping.Groups
                .Where(g => ReferenceEquals(stage, stages[0])
                    ? !g.Books.Any(b => results.TryGetValue(b, out var r) && r.Classification.Source != ClassificationSource.Automatic)
                    : !g.Books.Any(b => results.TryGetValue(b, out var r) && !r.Classification.IsProvisional))
                .SelectMany(g => g.Books).ToList();
            if (stage.ChecksSeries) pending = [.. pending.Union(grouping.Doubts.Keys.Where(x => x.Shelf is null))];
            pending = [.. pending.Where(x => stage.Accepts(x) && !(stage.OnlyUnknown && results.TryGetValue(x, out var known) && known.Classification.Genre is not null))];
            if (pending.Count == 0) continue;
            progress.StartStage(stage.Name, pending.Count);
            stage.DetailChanged = progress.SetDetail;
            var done = 0;
            // 오래 걸리는 단계에 들어가기 전에, 지금까지 정한 결과를 모두 보여준다.
            if (found is not null && !ReferenceEquals(stage, stages[0]) && !isShown)
            {
                isShown = true;
                found([.. added.AsParallel().AsOrdered().WithCancellation(ct).Select(Preview)]);
            }
            await stage.RunAsync(pending, catalog, (book, result) =>
            {
                if (result?.Series is { } hint) hints[book] = hint;
                if (result is { Classification.Source: not ClassificationSource.None }) results.AddOrUpdate(book, result, (_, old) => Merge(old, result));
                if (isShown && isAdded!.Contains(book)) found!([Preview(book)]);
                progress.Report(Interlocked.Increment(ref done), book.Book.FileName);
            }, ct).ConfigureAwait(false);
        }
        var doubts = grouping.Doubts.ToDictionary();
        // 온라인 정보로 시리즈가 확실해진 책은 다시 묶는다. 사용자가 정한 시리즈는 바꾸지 않는다.
        var decided = OnlineSeries.Decide([.. added.Where(x => x.CurrentSeries is null)], hints, grouping.Doubts, edits);
        if (decided.Count > 0)
        {
            grouping = SeriesGrouper.Group(books, edits.Concat(decided.Select(x => KeyValuePair.Create(x.Key, x.Value.Edit))).ToDictionary());
            groupOf = grouping.Groups.SelectMany(g => g.Books.Select(b => (b, g))).ToDictionary(x => x.b, x => x.g);
            ApplyCorrections(books, grouping.Groups, catalog, results, ct);
            doubts = grouping.Doubts.ToDictionary();
            foreach (var (book, series) in decided)
                if (series.Review is not null && groupOf[book].Name is not null) doubts[book] = series.Review;
        }
        return added.Select(x => Finish(x, groupOf[x], results, doubts, edits, details)).Select(Settle).ToList();

        static ClassifiedBook Settle(ClassifiedBook x) => x.StaysInPlace ? x with { ReviewReasons = [] } : x;
    }

    /// <summary>뒤 단계의 결과를 더한다. 같은 장르이면 서브 장르를 아는 쪽을 쓰고 근거를 합친다.</summary>
    private static StageResult Merge(StageResult old, StageResult added)
    {
        var (before, after) = (old.Classification, added.Classification);
        if (!before.IsProvisional) return old;
        // 도서관이 장르를 확실히 알려 준 책은 AI가 다른 장르로 바꾸지 못한다.
        if (after.Method == ClassificationMethod.Ai && before.Method is (ClassificationMethod.Online or ClassificationMethod.Ocr) && before.Genre is not null &&
            before.Genre != after.Genre && old.Conflict is null && (old.IsRough || before.Confidence >= Confidence.Medium)) return old;
        if (before.Source == ClassificationSource.Automatic && before.Genre is not null && before.Genre == after.Genre)
        {
            var basis = $"{before.Basis}, {after.Basis}";
            var link = after.Link ?? before.Link;
            // 제목으로 추정한 장르를 다른 정보로 확인했으면 더 묻지 않는다.
            if (old.IsTitleGuess && (added.IsGenreSure || !after.IsProvisional)) (before, old) = (before with { IsProvisional = false }, old with { IsTitleGuess = false });
            if (before.SubGenre is not null && (after.SubGenre is null || added.IsRough))
                return old with { Classification = before with { Confidence = (Confidence)Math.Max((int)before.Confidence, (int)Confidence.Medium), Basis = basis, Method = after.Method, Link = link } };
            if (GenreCatalog.IsDetailOf(before.SubGenre, after.SubGenre)) return old with { Classification = before with { Confidence = (Confidence)Math.Max((int)before.Confidence, (int)after.Confidence), Basis = basis, Method = after.Method, Link = link } };
            if (before.SubGenre is null && after.SubGenre is not null || GenreCatalog.IsDetailOf(after.SubGenre, before.SubGenre)) return added with { Classification = after with { Basis = basis, Link = link } };
        }
        // 제목의 낱말보다 도서관이나 서점이 알려 준 장르를 믿는다.
        if (old.IsTitleGuess && added.IsGenreSure && before.Genre != after.Genre) return added;
        return after.Rank.CompareTo(before.Rank) >= 0 ? added : old;
    }

    private void ApplyCorrections(IReadOnlyList<BookItem> books, IReadOnlyList<BookGroup> groups, GenreCatalog catalog,
        ConcurrentDictionary<BookItem, StageResult> results, CancellationToken ct)
    {
        var found = corrections.Find([.. books.Where(x => x.Book.Status != BookStatus.CloudOnly)], ct);
        foreach (var group in groups)
        {
            // 묶음 안에서 서로 다르면 가장 나중에 고친 것을 따른다.
            var latest = group.Books.Select(x => found.GetValueOrDefault(x)).OfType<Correction>().OrderByDescending(x => x.SavedAt).FirstOrDefault();
            // 장르 목록에서 지운 장르로 고친 기록은 쓰지 않는다.
            if (latest is null || !catalog.TryResolve(latest.Genre, latest.SubGenre, out var genre, out var sub)) continue;
            var result = new StageResult(new Classification(genre, sub, ClassificationSource.Manual, Confidence.High, "직접 수정"));
            foreach (var book in group.Books) results[book] = result;
        }
    }

    private static void ApplyRules(IReadOnlyList<BookItem> books, IReadOnlyList<ClassificationRule> rules, GenreCatalog catalog,
        ConcurrentDictionary<BookItem, StageResult> results)
    {
        var matchers = new List<(RuleMatcher Matcher, Classification Classification)>();
        foreach (var rule in rules)
            if (catalog.TryResolve(rule.Genre, rule.SubGenre, out var genre, out var sub))
                matchers.Add((new RuleMatcher(rule), new Classification(genre, sub, ClassificationSource.Rule, Confidence.High, $"내 규칙: {rule.Describe()}")));
        if (matchers.Count == 0) return;
        Parallel.ForEach(books, book =>
        {
            if (results.ContainsKey(book)) return;
            foreach (var (matcher, classification) in matchers)
            {
                if (!matcher.Matches(book)) continue;
                results[book] = new StageResult(classification);
                return;
            }
        });
    }

    private static ClassifiedBook Finish(BookItem book, BookGroup group, ConcurrentDictionary<BookItem, StageResult> results, IReadOnlyDictionary<BookItem, string> doubts, IReadOnlyDictionary<BookItem, SeriesEdit> edits, DetailFinder details)
    {
        var own = results.GetValueOrDefault(book);
        var candidates = group.Books.Select(x => (Book: x, Result: results.GetValueOrDefault(x))).Where(x => x.Result is not null).ToList();
        var best = candidates
            .GroupBy(x => PlaceOf(x.Result!.Classification))
            .OrderByDescending(x => x.Max(y => y.Result!.Classification.Rank)).ThenByDescending(x => x.Count())
            .Select(x => Pick(x, null)).FirstOrDefault();

        if (group.Books.Any(x => x.CurrentFolder is not null)) best = Reconsider(group, candidates!);

        var reasons = new List<string>();
        if (doubts.TryGetValue(book, out var doubt)) reasons.Add(doubt);
        var result = best.Result;
        if (result is null) return Make(Classification.Unknown);

        var classification = result.Classification;
        if (own is not null && (own.Classification.Genre, own.Classification.SubGenre) == (classification.Genre, classification.SubGenre)) classification = own.Classification with
        {
            Confidence = classification.Confidence, IsProvisional = classification.IsProvisional,
        };
        else if (group.Books.Count > 1) classification = classification with { Basis = $"같은 {(group.Name is null ? "책" : "시리즈")}의 {best.Book.Book.FileName}: {classification.Basis}" };

        if (classification.Source != ClassificationSource.Manual)
        {
            var different = candidates.Where(x => !x.Result!.Classification.IsProvisional || x.Result.IsTitleGuess && result.IsTitleGuess).Select(x => x.Result!.Classification)
                .Where(x => x.Source == classification.Source && x.Genre != classification.Genre).Select(x => x.Genre).Distinct().ToList();
            if (different.Count > 0) reasons.Add($"시리즈 안에서 장르가 엇갈림: {string.Join(", ", different.Prepend(classification.Genre))}");
            if (result.Conflict is not null) reasons.Add($"장르 후보가 여러 개: {result.Conflict}");
            else if (result.IsRough) reasons.Add("소설의 종류를 알 수 없어 나라로만 나눔");
            else if (classification.Confidence == Confidence.Low) reasons.Add("장르의 근거가 약함");
        }
        return Make(AddDetail(result.Conflict is null ? AddParent(classification) : classification));

        // 장르만 정해졌으면 제목에서 서브 장르를 찾는다(R80). 이미 정리된 책은 재분류할 때만 바꾼다.
        Classification AddParent(Classification c) =>
            c is { Genre: not null, SubGenre: null } && (c.Source == ClassificationSource.Automatic || IsMovable(c)) && details.FindParent(c.Genre, group.Books) is { } hit
                ? c with { SubGenre = hit.SubGenre, Basis = $"{c.Basis}, 서브 장르는 '{hit.Matched}'" } : c;

        bool IsMovable(Classification c) => c.Source == ClassificationSource.Shelf && book.CurrentFolder is not null && group.Books.All(x => x.Shelf is null || x.CurrentFolder is not null);

        // 서브 장르까지만 정해졌으면 같은 시리즈의 다른 권이나 제목에서 세부 장르를 찾는다. 사용자가 정한 장르는 바꾸지 않는다.
        Classification AddDetail(Classification c)
        {
            if (c.Genre is null || c.SubGenre is null || GenreCatalog.DetailOf(c.SubGenre) is not null) return c;
            if (c.Source != ClassificationSource.Automatic && !IsMovable(c)) return c;
            var known = candidates.Select(x => x.Result!.Classification).Where(x => x.Source == ClassificationSource.Automatic && x.Genre == c.Genre && GenreCatalog.IsDetailOf(x.SubGenre, c.SubGenre))
                .GroupBy(x => x.SubGenre).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault();
            if (known is not null) return c with { SubGenre = known.Key, Basis = $"{c.Basis}, {known.First().Basis}" };
            return details.Find(c.Genre, c.SubGenre, group.Books) is { } hit ? c with { SubGenre = hit.SubGenre, Basis = $"{c.Basis}, 세부 장르는 '{hit.Matched}'" } : c;
        }

        ClassifiedBook Make(Classification c)
        {
            var folders = group.Books.Where(x => x.Shelf?.Series is not null).Select(x => x.Shelf!).ToList();
            var same = folders.FirstOrDefault(x => x.Genre == c.Genre && x.SubGenre == c.SubGenre);
            // 다시 분류하면서 시리즈 이름을 바꿨으면 폴더도 새 이름으로 옮긴다.
            var isRenamed = group.Books.All(x => x.Shelf?.Series is null || x.CurrentFolder is not null && x.Book.Status != BookStatus.CloudOnly) &&
                group.Books.Any(x => edits.TryGetValue(x, out var edit) && edit.Name is not null);
            if (same is not null && isRenamed && TextKey.ForTitle(same.Series) != TextKey.ForTitle(group.Name)) same = folders.FirstOrDefault(x => x.Genre == c.Genre && x.SubGenre == c.SubGenre && TextKey.ForTitle(x.Series) == TextKey.ForTitle(group.Name));
            if (group.Name is not null && same is null && folders.Count > 0 && book.CurrentFolder is null)
                reasons.Add($"같은 시리즈가 다른 위치에 이미 정리되어 있음: {ShelfPath.For(folders[0].Genre, folders[0].SubGenre, null, folders[0].IsFlat)}");
            // 이번에 다시 분류하지 않는 책이 2단계 위치에 있으면, 함께 둘 책도 그 자리에 둔다.
            var isFlat = c.SubGenre is not null && group.Books.Any(x => x.CurrentFolder is null && x.Shelf is { IsFlat: true } shelf && shelf.Genre == c.Genre && shelf.SubGenre == c.SubGenre && (same is null || shelf == same));
            return new(book, c, group.Name is null ? null : same?.Series ?? group.Name, group.VolumeCount, reasons)
            {
                Group = group.Books, SeriesFolderExists = same is not null, IsFlat = isFlat, SeriesEdited = edits.ContainsKey(book),
            };
        }
    }

    /// <summary>근거의 수를 셀 때는 세부 장르가 달라도 서브 장르가 같으면 같은 의견으로 본다.</summary>
    private static (string? Genre, string? Parent) PlaceOf(Classification c) => (c.Genre, c.SubGenre is null ? null : GenreCatalog.ParentOf(c.SubGenre));

    /// <summary>근거가 가장 확실한 결과를 고른다. 비슷하면 더 많은 권이 가리키는 세부 장르, 지금의 세부 장르 순서로 고른다.</summary>
    private static (BookItem Book, StageResult? Result) Pick(IEnumerable<(BookItem Book, StageResult? Result)> results, string? now)
    {
        var all = results.ToList();
        return all.OrderByDescending(x => x.Result!.Classification.Rank).ThenByDescending(x => all.Count(y => y.Result!.Classification.SubGenre == x.Result!.Classification.SubGenre))
            .ThenByDescending(x => x.Result!.Classification.SubGenre == now).ThenBy(x => x.Result!.Classification.SubGenre, StringComparer.Ordinal).First();
    }

    /// <summary>
    /// 이미 정리된 책은 더 확실한 근거가 있을 때만 옮긴다. 근거가 약하거나 없으면 지금 위치를 유지한다.
    /// 여러 후보가 비슷하면 지금 위치를 고르므로, 다시 실행해도 결과가 바뀌지 않는다(R4).
    /// </summary>
    private static (BookItem Book, StageResult? Result) Reconsider(BookGroup group, List<(BookItem Book, StageResult? Result)> candidates)
    {
        var place = group.Books.Where(x => x.Shelf is not null).GroupBy(x => (x.Shelf!.Genre, x.Shelf.SubGenre))
            .OrderByDescending(x => x.Count()).ThenByDescending(x => x.Any(b => b.Shelf!.Series is not null)).ThenBy(x => $"{x.Key.Genre}/{x.Key.SubGenre}", StringComparer.Ordinal).FirstOrDefault();
        // 이번 범위 밖에 정리된 권이 있으면 자동 분류로 시리즈를 떼어 놓지 않는다.
        var isAllListed = group.Books.All(x => x.Shelf is null || x.CurrentFolder is not null);
        var ranked = candidates.Where(x => x.Result!.Classification.Source != ClassificationSource.Shelf && (place is null || IsSure(x.Result)))
            .GroupBy(x => PlaceOf(x.Result!.Classification))
            // 정리된 시리즈 전체를 몇 권의 정보만으로 옮기지 않는다. 절반이 넘는 권의 근거가 같아야 한다.
            .Where(x => place is null || x.Any(y => y.Result!.Classification.Source != ClassificationSource.Automatic) || x.Count() * 2 > group.Books.Count)
            .OrderByDescending(x => x.Max(y => y.Result!.Classification.Rank)).ThenByDescending(x => x.Count())
            .ThenByDescending(x => place is not null && x.Key == (place.Key.Genre, place.Key.SubGenre is null ? null : GenreCatalog.ParentOf(place.Key.SubGenre)))
            .ThenBy(x => $"{x.Key.Genre}/{x.Key.Parent}", StringComparer.Ordinal).FirstOrDefault();
        var best = ranked is null ? default : Pick(ranked, place?.Key.SubGenre);
        if (place is null) return best;
        // 장르만 같고 서브 장르나 세부 장르를 모르는 결과로 지금의 자세한 장르를 버리지 않는다.
        if (best.Result is { Classification: var c } && !(c.Source == ClassificationSource.Automatic && c.Genre == place.Key.Genre && (c.SubGenre is null || IsWeakDetail(c.SubGenre)))) return best;
        return (place.First(), new StageResult(new Classification(place.Key.Genre, place.Key.SubGenre, ClassificationSource.Shelf, Confidence.High, "이미 정리된 위치")));

        // 같은 서브 장르 안에서 세부 장르만 바꾸는 것도 절반이 넘는 권의 근거가 같을 때만 한다.
        bool IsWeakDetail(string sub) => GenreCatalog.DetailOf(place.Key.SubGenre) is not null && sub != place.Key.SubGenre && GenreCatalog.ParentOf(sub) == GenreCatalog.ParentOf(place.Key.SubGenre!) &&
            (GenreCatalog.DetailOf(sub) is null || candidates.Count(x => x.Result!.Classification.Source == ClassificationSource.Automatic && x.Result.Classification.SubGenre == sub) * 2 <= group.Books.Count);

        bool IsSure(StageResult x) => x.Classification.Source is ClassificationSource.Manual or ClassificationSource.Rule ||
            isAllListed && x is { Conflict: null, IsRough: false, Classification: { Genre: not null, Confidence: >= Confidence.Medium } };
    }
}
