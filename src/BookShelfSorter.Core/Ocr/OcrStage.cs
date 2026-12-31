using System.Runtime.InteropServices;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Online;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Core.Ocr;

/// <summary>글자가 없는 스캔 PDF의 앞쪽을 PC 안에서 읽고, 제목이나 ISBN을 찾으면 온라인에서 다시 찾는다(R7).</summary>
public sealed class OcrStage(IOcrEngine engine, OnlineStage online, OcrStore store, CancellationToken stop = default, bool savedOnly = false) : IAutoStage
{
    public const int MaxPages = 5;
    private const int TitlePages = 2;
    private bool _isMissing;
    private int _failed;

    public string Name => savedOnly ? "저장된 스캔 PDF 정보 확인하는 중" : "스캔 PDF의 표지를 읽는 중";
    /// <summary>찾은 제목을 묻고 있는 서비스(R106).</summary>
    public Action<string>? DetailChanged { get => online.DetailChanged; set => online.DetailChanged = value; }
    public bool OnlyUnknown => true;
    public bool Accepts(BookItem book) => book.Book is { Extension: ".pdf", Status: BookStatus.Ready } && book.Shelf is null;

    public string Report => _isMissing
        ? "Windows의 한국어 OCR이 없어 스캔 PDF를 읽지 못했습니다. Windows 설정의 [시간 및 언어 > 언어 및 지역]에서 한국어를 추가하면 쓸 수 있습니다."
        : _failed > 0 ? $"표지를 읽지 못한 스캔 PDF가 {_failed:N0}권 있습니다." : "";

    public Task RunAsync(IReadOnlyList<BookItem> books, GenreCatalog catalog, Action<BookItem, StageResult?> done, CancellationToken ct) =>
        Parallel.ForEachAsync(books, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (book, token) =>
        {
            StageResult? result = null;
            if (!stop.IsCancellationRequested && await ReadAsync(book.Book, token).ConfigureAwait(false) is { IsEmpty: false } found)
            {
                var target = new OnlineTarget(OnlineMatcher.MainTitle(found.Title), null, new HashSet<string>(), found.AuthorKeys.Concat(book.RuleAuthorKeys).Where(x => x.Length > 0).ToHashSet());
                result = await online.LookUpAsync(book, target, found.Isbn, catalog, token).ConfigureAwait(false);
                if (result is not null) result = result with { Classification = result.Classification with { Basis = $"OCR로 표지를 읽음, {result.Classification.Basis}", Method = ClassificationMethod.Ocr } };
            }
            done(book, result);
        });

    private async Task<OcrFinding?> ReadAsync(ScannedBook book, CancellationToken ct)
    {
        if (store.Find(book) is { } saved) return saved;
        if (savedOnly) return null;
        try
        {
            if (!PdfReader.LooksScanned(book.FullPath, MaxPages)) return OcrFinding.None;
            if (!engine.IsAvailable)
            {
                _isMissing = true;
                return null;
            }
            var found = OcrFinding.None;
            var number = 0;
            await foreach (var page in engine.ReadPagesAsync(book.FullPath, MaxPages, ct).ConfigureAwait(false))
            {
                // 제목은 표지와 속표지에서만 찾는다. 그 뒤의 큰 글자는 본문일 수 있다.
                var (title, authors) = ++number <= TitlePages ? CoverText.ReadCover(page) : ("", []);
                found = new OcrFinding(CoverText.FindIsbn(page), title, authors);
                if (!found.IsEmpty) break;
            }
            store.Save(book, found);
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            Interlocked.Increment(ref _failed); // 그리지 못하는 PDF는 건너뛴다.
            return null;
        }
    }
}
