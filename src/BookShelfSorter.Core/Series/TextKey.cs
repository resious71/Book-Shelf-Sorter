using System.Text;
using System.Text.RegularExpressions;

namespace BookShelfSorter.Core.Series;

/// <summary>띄어쓰기, 대소문자, 문장 부호의 차이를 무시하고 비교하기 위한 값을 만든다.</summary>
public static partial class TextKey
{
    /// <summary>제목 비교용. C, C++, C#을 구분하도록 +와 #은 남긴다.</summary>
    public static string ForTitle(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var key = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormKC))
            if (char.IsLetterOrDigit(c) || c is '+' or '#') key.Append(char.ToLowerInvariant(c));
        return key.ToString();
    }

    /// <summary>저자 비교용. "Orwell, George"와 "George Orwell"을 같게 본다.</summary>
    public static string ForAuthor(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = AuthorRole().Replace(value.Normalize(NormalizationForm.FormKC), "");
        if (!text.Any(char.IsAsciiLetter)) return ForTitle(text);
        var words = Word().Matches(text.ToLowerInvariant()).Select(x => x.Value).Order(StringComparer.Ordinal);
        return string.Concat(words);
    }

    [GeneratedRegex(@"\s*[(\[]?(?<=[\s(\[])(지음|지은이|저|글|씀|저자|원작|作|著)[)\]]?\s*$")]
    private static partial Regex AuthorRole();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
