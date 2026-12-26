using System.Security.Cryptography;
using System.Text;
using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Ai;

/// <summary>우리 장르 목록을 AI가 고를 수 있는 항목으로 바꾼다. 목록에 없는 답은 되돌릴 수 없으므로 버려진다.</summary>
public sealed class GenreLabels
{
    private readonly Dictionary<string, (string Genre, string? SubGenre)> _byLabel = new(StringComparer.Ordinal);

    public GenreLabels(GenreCatalog catalog)
    {
        foreach (var genre in catalog.Genres)
        {
            foreach (var sub in genre.SubGenres) _byLabel.TryAdd($"{genre.Name} > {sub.Replace(GenreCatalog.Separator.ToString(), " > ")}", (genre.Name, sub));
            _byLabel.TryAdd(genre.SubGenres.Count == 0 ? genre.Name : $"{genre.Name} > {GenreCatalog.Other}", (genre.Name, null));
        }
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', _byLabel.Keys))))[..16];
        // 같은 앞부분을 되풀이하지 않아 보내는 글이 짧아진다. 한 줄은 '장르 > 서브 장르: 세부 장르 | 세부 장르'다.
        Outline = string.Join('\n', catalog.Genres.SelectMany(genre => genre.Parents
            .Select(x => genre.DetailsOf(x) is { Count: > 0 } details ? $"{genre.Name} > {x}: {string.Join(" | ", details)}" : $"{genre.Name} > {x}")
            .Append(genre.SubGenres.Count == 0 ? genre.Name : $"{genre.Name} > {GenreCatalog.Other}")));
    }

    /// <summary>AI에 보내는 장르 목록.</summary>
    public string Outline { get; }

    public IReadOnlyCollection<string> All => _byLabel.Keys;
    /// <summary>장르 목록이 바뀌었는지 알아보는 값.</summary>
    public string Fingerprint { get; }
    public (string Genre, string? SubGenre)? Find(string? label) => label is not null && _byLabel.TryGetValue(label, out var found) ? found : null;

    /// <summary>AI가 옮겨 적은 항목을 목록의 항목으로 맞춘다. 마지막 단계만 목록에 없으면 윗단계를 쓰고, 그것도 없으면 null.</summary>
    public string? Match(string? label)
    {
        var parts = (label ?? "").Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(" > ", parts);
        if (_byLabel.ContainsKey(name)) return name;
        var parent = string.Join(" > ", parts.SkipLast(1));
        return parts.Length > 2 && _byLabel.ContainsKey(parent) ? parent : null;
    }
}
