using System.Text.RegularExpressions;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Scanning;

/// <summary>
/// 이북이 아닌 것으로 의심되는 PDF와 TXT를 찾는다(R3).
/// 실제 책을 놓치지 않도록, ISBN이 있거나 분량이 많은 파일은 이름만 보고 제외하지 않는다.
/// </summary>
public static partial class NotBookDetector
{
    private const int SmallTextBytes = 3 * 1024;
    private const int LargeTextBytes = 100 * 1024;

    public static string? FindReason(string path, long size, BookMetadata metadata)
    {
        if (metadata.Isbn is not null) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".txt" => CheckText(name, size),
            ".pdf" => CheckPdf(name, metadata.PageCount),
            _ => null,
        };
    }

    private static string? CheckText(string name, long size)
    {
        if (size >= LargeTextBytes) return null;
        if (TextNoteName().IsMatch(name)) return "안내 파일로 보이는 이름";
        return size < SmallTextBytes ? "내용이 매우 짧은 텍스트" : null;
    }

    private static string? CheckPdf(string name, int? pages)
    {
        if (pages is <= 4) return $"{pages}쪽짜리 짧은 PDF";
        if (pages is null or <= 30 && DocumentName().IsMatch(name)) return "업무·개인 문서로 보이는 이름";
        if (pages is null or <= 100 && ManualName().IsMatch(name)) return "제품 설명서로 보이는 이름";
        return null;
    }

    [GeneratedRegex(@"^(read[\s_-]*me|license|licence|changelog|change[\s_-]*log|install|notes?|읽어\s*보세요|읽어\s*주세요|설치\s*방법|사용\s*방법|안내|공지)([\s_.\-(].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TextNoteName();

    [GeneratedRegex(@"영수증|청구서|견적서|계약서|고지서|명세서|증명서|확인서|신청서|이력서|세금계산서|통장\s*사본|거래\s*내역|(?<![a-z])(invoice|receipt|statement|resume|ticket)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentName();

    [GeneratedRegex(@"설명서|매뉴얼|퀵\s*가이드|(?<![a-z])(manual|user'?s?[\s_-]*guide|quick[\s_-]*(start|guide)|datasheet)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex ManualName();
}
