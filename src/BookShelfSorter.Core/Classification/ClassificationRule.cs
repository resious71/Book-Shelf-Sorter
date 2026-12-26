using System.Text;
using System.Text.RegularExpressions;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Classification;

public enum RuleKind
{
    Author,
    Keyword,
}

/// <summary>"저자가 김용이면 소설\무협" 같은 사용자 규칙(R13).</summary>
public sealed record ClassificationRule(RuleKind Kind, string Text, string Genre, string? SubGenre)
{
    public string Describe() => Kind == RuleKind.Author ? $"저자 '{Text}'" : $"키워드 '{Text}'";
}

/// <summary>규칙을 책과 비교하기 좋은 형태로 미리 준비한다.</summary>
public sealed class RuleMatcher(ClassificationRule rule)
{
    private readonly string _key = rule.Kind == RuleKind.Author ? TextKey.ForAuthor(rule.Text) : TextKey.ForTitle(rule.Text);

    // 'AI'가 'again'에 맞지 않도록, 영문 키워드는 단어 전체가 같을 때만 맞는 것으로 본다.
    private readonly Regex? _word = rule.Kind == RuleKind.Keyword && rule.Text.Any(char.IsAsciiLetter) && rule.Text.All(char.IsAscii)
        ? new Regex($"(?<![a-z0-9]){Regex.Escape(rule.Text.Trim())}(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        : null;

    public ClassificationRule Rule => rule;

    public bool Matches(BookItem book)
    {
        if (_key.Length == 0) return false;
        if (rule.Kind == RuleKind.Author) return book.RuleAuthorKeys.Contains(_key);
        return _word?.IsMatch(book.SearchText.Normalize(NormalizationForm.FormKC)) ?? book.SearchKey.Contains(_key, StringComparison.Ordinal);
    }
}
