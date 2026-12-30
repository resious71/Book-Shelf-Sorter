using System.Globalization;
using System.Net;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Outline;
using Windows.Data.Pdf;
using Windows.Storage.Streams;
using PdfDocument = Windows.Data.Pdf.PdfDocument;
using TextDocument = UglyToad.PdfPig.PdfDocument;

namespace BookShelfSorter.Core.Reading;

/// <summary>PDF. 쪽은 Windows가 그리고, 고르고 찾을 글자는 PdfPig로 읽어 그 위에 보이지 않게 겹친다.</summary>
public sealed class PdfContent : BookContent
{
    private const int MaxWidth = 4000, KeepPages = 6;
    private readonly Stream _stream;
    private readonly PdfDocument _document;
    private readonly SemaphoreSlim _drawing = new(1), _reading = new(1);
    private readonly LinkedList<(string Key, byte[] Data)> _drawn = [];
    private readonly Lazy<TextDocument?> _text;
    private FileStream? _textFile;
    private bool _isDisposed;

    private PdfContent(Stream stream, PdfDocument document)
    {
        (_stream, _document) = (stream, document);
        // 그리기와 겹치지 않도록 글자는 파일을 따로 열어 읽는다.
        var path = ((FileStream)stream).Name;
        _text = new Lazy<TextDocument?>(() =>
        {
            try
            {
                _textFile = Metadata.MetadataService.OpenShared(path);
                return TextDocument.Open(_textFile, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            }
            catch (Exception e) when (e is not OutOfMemoryException) // 글자를 읽지 못해도 쪽은 볼 수 있다.
            {
                return null;
            }
        });
        Kind = ReadKind.Fixed;
        Chapters = [.. Enumerable.Range(0, (int)document.PageCount).Select(x => new ReadChapter($"p/{x}.html", 1))];
    }

    internal static async Task<PdfContent> OpenAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            var document = await PdfDocument.LoadFromStreamAsync(stream.AsRandomAccessStream()).AsTask(ct).ConfigureAwait(false);
            return new PdfContent(stream, document);
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            const int wrongPassword = unchecked((int)0x8007052B);
            throw new UnreadableBookException(e.HResult == wrongPassword ? "암호가 있는 PDF는 독서대에서 읽을 수 없습니다." : "손상되었거나 Windows가 그릴 수 없는 PDF입니다.", e);
        }
    }

    public override Task<IReadOnlyList<ReadHeading>> GetHeadingsAsync(CancellationToken ct) => ReadAsync<IReadOnlyList<ReadHeading>>(x =>
        x.TryGetBookmarks(out var marks) ? [.. marks.GetNodes().OfType<DocumentBookmarkNode>().Where(y => y.PageNumber >= 1 && y.PageNumber <= Chapters.Count && !string.IsNullOrWhiteSpace(y.Title))
            .Select(y => new ReadHeading(y.Title.Trim(), y.Level, $"p/{y.PageNumber - 1}.html", ""))] : [], [], ct);

    public override async Task<ReadResource?> GetAsync(string path, int width, CancellationToken ct)
    {
        if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out var number) || number < 0 || number >= Chapters.Count) return null;
        switch (path[0])
        {
            case 'p':
                var size = await SizeAsync(number, ct).ConfigureAwait(false);
                return ReadResource.Page($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width={Text(size.Width)},height={Text(size.Height)}\"></head>" +
                    $"<body data-text=\"../t/{number}\"><img data-src=\"../i/{number}\" width=\"{Text(size.Width)}\" height=\"{Text(size.Height)}\"></body></html>");
            case 'i': return new ReadResource(await DrawAsync(number, Math.Clamp(width, 100, MaxWidth), ct).ConfigureAwait(false), "image/png");
            case 't':
                var page = await SizeAsync(number, ct).ConfigureAwait(false);
                return ReadResource.Page(await ReadAsync(x => WordsOf(x.GetPage(number + 1), page.Width, page.Height), "", ct).ConfigureAwait(false));
            default: return null;
        }
    }

    private async Task<Windows.Foundation.Size> SizeAsync(int number, CancellationToken ct)
    {
        await _drawing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var page = _document.GetPage((uint)number);
            return page.Size;
        }
        finally { _drawing.Release(); }
    }

    private async Task<byte[]> DrawAsync(int number, int width, CancellationToken ct)
    {
        var key = $"{number}/{width}";
        await _drawing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_drawn.FirstOrDefault(x => x.Key == key) is { Data: { } known }) return known;
            using var page = _document.GetPage((uint)number);
            using var output = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(output, new PdfPageRenderOptions { DestinationWidth = (uint)width }).AsTask(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            output.Seek(0);
            await output.AsStreamForRead().CopyToAsync(buffer, ct).ConfigureAwait(false);
            _drawn.AddFirst((key, buffer.ToArray()));
            if (_drawn.Count > KeepPages) _drawn.RemoveLast();
            return _drawn.First!.Value.Data;
        }
        finally { _drawing.Release(); }
    }

    private async Task<T> ReadAsync<T>(Func<TextDocument, T> read, T empty, CancellationToken ct)
    {
        await _reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                try { return !_isDisposed && _text.Value is { } document ? read(document) : empty; }
                catch (Exception e) when (e is not OutOfMemoryException) { return empty; } // 해석하지 못한 쪽은 글자 없이 보여준다.
            }, ct).ConfigureAwait(false);
        }
        finally { _reading.Release(); }
    }

    /// <summary>낱말마다 자리를 적은 글. 화면에서 너비를 맞춘다.</summary>
    private static string WordsOf(UglyToad.PdfPig.Content.Page page, double width, double height)
    {
        var html = new StringBuilder();
        var (sx, sy) = (width / page.Width, height / page.Height);
        foreach (var word in page.GetWords())
        {
            var box = word.BoundingBox;
            var (left, right) = (Math.Min(box.Left, box.Right), Math.Max(box.Left, box.Right));
            var (bottom, top) = (Math.Min(box.Bottom, box.Top), Math.Max(box.Bottom, box.Top));
            if (right - left <= 0 || string.IsNullOrWhiteSpace(word.Text)) continue;
            var size = Math.Max(top - bottom, 4) * sy;
            html.Append($"<span class=\"w\" style=\"left:{Text(left * sx)}px;top:{Text(height - top * sy - size * 0.1)}px;font-size:{Text(size * 1.2)}px\" data-w=\"{Text((right - left) * sx)}\">{WebUtility.HtmlEncode(word.Text)}</span> ");
        }
        return html.ToString();
    }

    private static string Text(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public override void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        // 그리거나 읽는 중이면 끝난 뒤에 파일을 닫는다.
        _ = Task.Run(async () =>
        {
            await _reading.WaitAsync().ConfigureAwait(false);
            if (_text.IsValueCreated) _text.Value?.Dispose();
            _textFile?.Dispose();
            await _drawing.WaitAsync().ConfigureAwait(false);
            await _stream.DisposeAsync().ConfigureAwait(false);
        });
    }
}
