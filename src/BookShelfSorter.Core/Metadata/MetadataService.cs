using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

/// <summary>파일이 열리지 않거나 형식이 맞지 않는다. 메시지는 사용자에게 보여준다.</summary>
public sealed class DamagedBookException(string message, Exception? inner = null) : Exception(message, inner);

/// <param name="Protection">암호나 DRM이 있으면 그 이유. 없으면 null.</param>
public sealed record ReadResult(BookMetadata Metadata, string? Protection = null);

/// <summary>형식에 맞는 방법으로 책 정보를 읽는다. 파일은 읽기 전용으로만 연다.</summary>
public sealed class MetadataService
{
    public ReadResult Read(string path)
    {
        ReadResult result;
        using (var stream = OpenShared(path))
        {
            try
            {
                result = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".epub" => EpubReader.Read(stream),
                    ".fb2" => Fb2Reader.Read(stream),
                    ".mobi" or ".azw" or ".azw3" or ".pdb" => PalmReader.Read(stream),
                    ".pdf" => PdfReader.Read(stream),
                    ".cbz" or ".cbr" or ".cb7" => ComicReader.Read(stream),
                    ".txt" => PlainTextReader.Read(stream),
                    ".kfx" => SignatureReader.ReadKfx(stream),
                    ".lit" => SignatureReader.ReadLit(stream),
                    ".djvu" => SignatureReader.ReadDjvu(stream),
                    var other => throw new ArgumentException($"지원하지 않는 형식: {other}", nameof(path)),
                };
            }
            catch (Exception e) when (e is not (DamagedBookException or ArgumentException { ParamName: "path" }) && !IsAccessError(e))
            {
                // 손상된 파일은 라이브러리마다 다른 예외를 내므로 여기서 하나로 모은다.
                throw new DamagedBookException("열 수 없는 손상된 파일", e);
            }
        }
        var metadata = CalibreSidecar.Find(path) is { } sidecar ? sidecar.FillFrom(result.Metadata) : result.Metadata;
        // 책 안에 ISBN이 없을 때만 파일명에 적힌 것을 쓴다.
        if (metadata.Isbn is null && BookNumber.InFileName(Path.GetFileNameWithoutExtension(path)) is { } named) metadata = metadata with { Isbn = named };
        return result with { Metadata = metadata };
    }

    /// <summary>다른 프로그램이 쓰거나 옮기는 것을 막지 않도록 공유 모드로 연다.</summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

    /// <summary>파일 내용이 아니라 저장 장치나 권한에서 생긴 오류인지 구분한다.</summary>
    internal static bool IsAccessError(Exception e) =>
        e is UnauthorizedAccessException ||
        e is IOException and not EndOfStreamException && (e.HResult & 0xFFFF0000) == 0x80070000;
}
