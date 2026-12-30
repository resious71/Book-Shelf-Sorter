using System.Text;
using BookShelfSorter.Core.Metadata;

namespace BookShelfSorter.Core.Reading;

/// <summary>독서대에서 읽을 수 없는 책. 메시지는 사용자에게 보여준다.</summary>
public sealed class UnreadableBookException(string message, Exception? inner = null) : Exception(message, inner);

public enum ReadKind
{
    /// <summary>화면 크기와 글자 크기에 맞춰 쪽을 나누는 책.</summary>
    Flow,
    /// <summary>쪽의 모양이 정해진 책. 장 하나가 한 쪽이다.</summary>
    Fixed,
}

/// <param name="Path">책 안의 주소.</param>
/// <param name="Weight">진행률을 셈할 때 쓰는 분량.</param>
public sealed record ReadChapter(string Path, long Weight);

/// <param name="Path">가리키는 장의 주소.</param>
/// <param name="Fragment">장 안의 위치. 장의 처음이면 비어 있다.</param>
public sealed record ReadHeading(string Title, int Level, string Path, string Fragment);

public sealed record ReadResource(byte[] Data, string Type)
{
    public const string Html = "text/html; charset=utf-8";
    internal static ReadResource Page(string html) => new(Encoding.UTF8.GetBytes(html), Html);
}

/// <summary>독서대에 펼친 책(R98). 파일은 읽기만 한다. 여러 곳에서 동시에 불러도 된다.</summary>
public abstract class BookContent : IDisposable
{
    private static readonly HashSet<string> Readable = [".epub", ".pdf", ".cbz", ".cbr", ".cb7", ".txt", ".fb2"];

    public ReadKind Kind { get; protected init; }
    public IReadOnlyList<ReadChapter> Chapters { get; protected init; } = [];
    /// <summary>책에 적힌 넘기는 방향이 오른쪽에서 왼쪽인지 여부.</summary>
    public bool IsRightToLeft { get; protected init; }

    public static bool CanRead(string path) => Readable.Contains(Path.GetExtension(path).ToLowerInvariant());

    public abstract Task<IReadOnlyList<ReadHeading>> GetHeadingsAsync(CancellationToken ct);

    /// <summary>책 안의 글이나 그림. 없으면 null.</summary>
    /// <param name="width">그려야 하는 쪽의 너비(점). 그대로 내주는 자료에는 쓰지 않는다.</param>
    public abstract Task<ReadResource?> GetAsync(string path, int width, CancellationToken ct);

    /// <exception cref="UnreadableBookException">형식이 다르거나, 손상되었거나, 암호나 DRM이 있을 때.</exception>
    public static async Task<BookContent> OpenAsync(string path, CancellationToken ct)
    {
        var stream = await Task.Run(() => MetadataService.OpenShared(path), ct).ConfigureAwait(false);
        try
        {
            BookContent book = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".epub" => await Task.Run(() => new EpubContent(stream), ct).ConfigureAwait(false),
                ".pdf" => await PdfContent.OpenAsync(stream, ct).ConfigureAwait(false),
                ".cbz" or ".cbr" or ".cb7" => await Task.Run(() => new ComicContent(stream), ct).ConfigureAwait(false),
                ".txt" => await Task.Run(() => new TextContent(stream), ct).ConfigureAwait(false),
                ".fb2" => await Task.Run(() => new Fb2Content(stream), ct).ConfigureAwait(false),
                _ => throw new UnreadableBookException("독서대에서 읽을 수 없는 형식입니다."),
            };
            if (book.Chapters.Count > 0) return book;
            book.Dispose();
            throw new UnreadableBookException("읽을 내용이 없는 책입니다.");
        }
        catch (Exception e)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            // 손상된 파일은 라이브러리마다 다른 예외를 낸다.
            if (e is UnreadableBookException or OperationCanceledException or OutOfMemoryException || MetadataService.IsAccessError(e)) throw;
            throw new UnreadableBookException(e is DamagedBookException ? $"책을 열 수 없습니다. {e.Message}" : "손상되었거나 형식이 맞지 않아 열 수 없는 책입니다.", e);
        }
    }

    public abstract void Dispose();

    /// <summary>그림의 형식은 이름이 아니라 내용으로 정한다.</summary>
    internal static string ImageType(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? "image/jpeg" : data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P']) ? "image/png"
        : data.StartsWith("GIF8"u8) ? "image/gif" : data.StartsWith("BM"u8) ? "image/bmp" : data.StartsWith("RIFF"u8) ? "image/webp"
        : data.Length > 12 && data[4..].StartsWith("ftypavi"u8) ? "image/avif" : "application/octet-stream";
}

/// <summary>미리 장으로 나눠 둔 글. TXT와 FB2가 쓴다.</summary>
public abstract class PreparedContent : BookContent
{
    private protected readonly List<string> Pages = [];
    private protected readonly List<ReadHeading> Headings = [];
    private protected readonly Dictionary<string, byte[]> Images = new(StringComparer.Ordinal);

    private protected static string PathOf(int page) => $"p/{page}.html";

    public override Task<IReadOnlyList<ReadHeading>> GetHeadingsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ReadHeading>>(Headings);

    public override Task<ReadResource?> GetAsync(string path, int width, CancellationToken ct)
    {
        ReadResource? found = null;
        if (path.StartsWith("p/", StringComparison.Ordinal) && int.TryParse(Path.GetFileNameWithoutExtension(path), out var page) && page >= 0 && page < Pages.Count)
            found = ReadResource.Page($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>{Style}</style></head><body>{Pages[page]}</body></html>");
        else if (path.StartsWith("i/", StringComparison.Ordinal) && Images.TryGetValue(path[2..], out var image)) found = new ReadResource(image, ImageType(image));
        return Task.FromResult(found);
    }

    private protected virtual string Style => "";

    public override void Dispose() { }
}
