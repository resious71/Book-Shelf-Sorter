using System.Xml;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Metadata;

/// <summary>calibre가 책 옆에 저장하는 metadata.opf를 읽는다.</summary>
internal static class CalibreSidecar
{
    /// <summary>폴더에 책이 한 종류일 때만 쓴다. 여러 책이 섞인 폴더에서는 어느 책의 정보인지 알 수 없다.</summary>
    public static BookMetadata? Find(string bookPath)
    {
        var folder = Path.GetDirectoryName(bookPath)!;
        var opf = new FileInfo(Path.Combine(folder, "metadata.opf"));
        try
        {
            if (!opf.Exists || Scanning.BookScanner.IsCloudOnly(opf.Attributes)) return null;
            var stem = Path.GetFileNameWithoutExtension(bookPath);
            var single = Directory.EnumerateFiles(folder).Where(BookFormats.IsSupported)
                .All(x => Path.GetFileNameWithoutExtension(x).Equals(stem, StringComparison.OrdinalIgnoreCase));
            if (!single) return null;
            using var stream = MetadataService.OpenShared(opf.FullName);
            return OpfParser.Parse(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or DamagedBookException)
        {
            return null; // 참고용 파일의 문제로 책을 손상된 것으로 보지 않는다.
        }
    }
}
