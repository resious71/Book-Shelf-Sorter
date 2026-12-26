using System.Runtime.CompilerServices;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BookShelfSorter.Core.Ocr;

/// <summary>Windows에 들어 있는 PDF 그리기와 OCR을 쓴다.</summary>
public sealed class WindowsOcr : IOcrEngine
{
    private const double LongSide = 2000;
    private readonly Lazy<bool> _isAvailable = new(() => Create() is not null);

    public bool IsAvailable => _isAvailable.Value;

    private static OcrEngine? Create() => OcrEngine.TryCreateFromLanguage(new Language("ko"));

    public async IAsyncEnumerable<IReadOnlyList<OcrLine>> ReadPagesAsync(string path, int maxPages, [EnumeratorCancellation] CancellationToken ct)
    {
        // OcrEngine 하나는 한 번에 한 쪽만 읽을 수 있으므로, 동시에 읽는 책마다 따로 만든다.
        if (Create() is not { } engine) yield break;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var source = file.AsRandomAccessStream();
        var document = await PdfDocument.LoadFromStreamAsync(source).AsTask(ct).ConfigureAwait(false);
        for (uint i = 0; i < Math.Min(document.PageCount, (uint)maxPages); i++)
        {
            using var page = document.GetPage(i);
            using var image = new InMemoryRandomAccessStream();
            var scale = Math.Min(LongSide, OcrEngine.MaxImageDimension) / Math.Max(page.Size.Width, page.Size.Height);
            await page.RenderToStreamAsync(image, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale), DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale),
            }).AsTask(ct).ConfigureAwait(false);
            var decoder = await BitmapDecoder.CreateAsync(image).AsTask(ct).ConfigureAwait(false);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false);
            var result = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
            yield return [.. result.Lines.Where(x => x.Words.Count > 0).Select(x => new OcrLine(
                string.Join(' ', x.Words.Select(w => w.Text)), x.Words.Min(w => w.BoundingRect.Top), x.Words.Max(w => w.BoundingRect.Height)))];
        }
    }
}
