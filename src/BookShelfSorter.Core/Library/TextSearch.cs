using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Library;

/// <summary>모든 낱말이 들어 있는 책을 찾는다. 띄어쓰기와 대소문자가 달라도 찾는다(R28, R68).</summary>
public sealed class TextSearch(params IEnumerable<string?> fields)
{
    private readonly string _text = string.Join('\n', fields);
    private string? _key;

    public bool Matches(string search) => Matches(new Query(search));

    public bool Matches(Query query)
    {
        if (query.Words.Length == 0 || query.Words.All(x => _text.Contains(x, StringComparison.OrdinalIgnoreCase))) return true;
        if (query.Key.Length == 0) return false;
        _key ??= string.Join('\n', _text.Split('\n').Select(TextKey.ForTitle));
        return _key.Contains(query.Key, StringComparison.Ordinal);
    }

    /// <summary>검색어를 한 번만 나눠 여러 책에 쓴다.</summary>
    public sealed class Query(string search)
    {
        public string[] Words { get; } = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        public string Key { get; } = TextKey.ForTitle(search);
    }
}
