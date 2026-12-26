using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Classification;

/// <param name="SubGenres">서브 장르와, 그 아래의 세부 장르. 세부 장르는 '서브 장르\세부 장르'로 적는다(R76).</param>
public sealed record GenreDefinition(string Name, IReadOnlyList<string> SubGenres)
{
    /// <summary>세부 장르를 뺀 서브 장르.</summary>
    [JsonIgnore] public IReadOnlyList<string> Parents => [.. SubGenres.Where(x => GenreCatalog.DetailOf(x) is null)];
    /// <summary>서브 장르 하나의 세부 장르 이름.</summary>
    public IReadOnlyList<string> DetailsOf(string? parent) => [.. SubGenres.Where(x => GenreCatalog.IsDetailOf(x, parent)).Select(x => GenreCatalog.DetailOf(x)!)];

    /// <summary>바꾸기 전의 이름. 기본 장르의 이름을 바꿔도 자동 분류가 계속 찾을 수 있게 한다.</summary>
    public IReadOnlyList<string> FormerNames { get; init; } = [];
    /// <summary>서브 장르와 세부 장르의 바꾸기 전 이름 → 지금 이름. 세부 장르의 앞부분은 서브 장르의 지금 이름이다.</summary>
    public IReadOnlyDictionary<string, string> FormerSubGenres { get; init; } = new Dictionary<string, string>();
}

/// <summary>사용자의 장르 목록(R13). 모든 장르에는 목록에 적지 않아도 '기타'가 있다.</summary>
public sealed class GenreCatalog
{
    public const string Unclassified = "미분류";
    public const string Duplicates = "중복";
    public const string Other = "기타";
    /// <summary>서브 장르와 세부 장르를 나누는 글자. 폴더 이름에 쓸 수 없어 이름과 섞이지 않는다.</summary>
    public const char Separator = '\\';
    private const int MaxNameLength = 50;

    private readonly Dictionary<string, GenreDefinition> _byName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>직접 고친 설정 파일처럼 쓸 수 없는 이름이 섞여 있으면 그 이름만 뺀다.</summary>
    public GenreCatalog(IEnumerable<GenreDefinition> genres)
    {
        foreach (var genre in genres)
        {
            if (genre?.Name is null || CheckGenreName(genre.Name, _byName.Keys) is not null) continue;
            var subs = new List<string>();
            var details = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in genre.SubGenres ?? [])
            {
                if (path is null) continue;
                var parent = CleanName(ParentOf(path));
                if (CheckSubGenreName(parent, details.Keys) is null) details.Add(parent, []);
                if (DetailOf(path) is { } detail && details.TryGetValue(parent, out var list) && CheckSubGenreName(detail, list) is null) list.Add(CleanName(detail));
            }
            foreach (var (parent, list) in details) subs.AddRange([parent, .. list.Select(x => parent + Separator + x)]);
            var name = CleanName(genre.Name);
            _byName.Add(name, new GenreDefinition(name, subs) { FormerNames = genre.FormerNames ?? [], FormerSubGenres = genre.FormerSubGenres ?? new Dictionary<string, string>() });
        }
        Genres = [.. _byName.Values];
        foreach (var genre in Genres)
        {
            GenreKeys.TryAdd(TextKey.ForTitle(genre.Name), genre.Name);
            foreach (var sub in genre.Parents) SubGenreKeys.TryAdd(TextKey.ForTitle(sub), (genre.Name, sub));
        }
        foreach (var genre in Genres)
            foreach (var sub in genre.SubGenres.Where(x => DetailOf(x) is not null)) SubGenreKeys.TryAdd(TextKey.ForTitle(DetailOf(sub)!), (genre.Name, sub));
    }

    internal Dictionary<string, string> GenreKeys { get; } = [];
    internal Dictionary<string, (string Genre, string SubGenre)> SubGenreKeys { get; } = [];

    public IReadOnlyList<GenreDefinition> Genres { get; }

    /// <summary>docs/GENRES.md와 같은 초기값.</summary>
    public static IReadOnlyList<GenreDefinition> Default { get; } = GenreDetails.AddTo(
    [
        new("소설", ["한국소설", "외국소설", "고전", "판타지", "무협", "로맨스", "로맨스판타지", "추리·스릴러", "SF", "공포", "역사소설", "라이트노벨", "스포츠소설", "모험·밀리터리"]),
        new("에세이·시", ["에세이", "시", "희곡", "일기·편지", "명언·유머"]),
        new("인문", ["철학", "심리", "종교", "언어·문학", "교양인문", "신화·민속", "문화·인류학", "출판·도서관"]),
        new("역사", ["한국사", "동양사", "서양사", "인물·전기", "세계사", "기타 지역사", "역사학·고고학"]),
        new("사회", ["정치", "법", "사회문제", "교육", "사회학", "언론·미디어", "행정·정책", "국방·군사"]),
        new("경제·경영", ["경제", "경영", "투자", "마케팅", "금융·화폐", "무역·산업", "인사·조직", "트렌드·미래전망"]),
        new("자기계발", ["성공·습관", "인간관계", "업무능력", "마음가짐·동기부여", "학습·독서법", "커리어·취업"]),
        new("과학", ["수학", "물리", "화학", "생명과학", "천문·지구과학", "교양과학", "과학사·과학철학"]),
        new("IT", ["프로그래밍", "AI·데이터", "네트워크·보안", "디자인·그래픽", "모바일·게임 개발", "운영체제·클라우드", "컴퓨터공학·이론", "오피스·활용", "신기술·블록체인"]),
        new("공학·의학", ["기계", "전기·전자", "건축", "의학·약학", "화학공학·재료", "산업·안전", "에너지·환경", "농림·수산", "항공·선박·철도"]),
        new("외국어·수험", ["영어", "일본어", "중국어", "자격증", "수험서", "한국어·한자", "유럽어", "기타 외국어", "취업·대학원시험"]),
        new("취미·실용", ["요리", "건강", "여행", "육아", "예술·음악", "스포츠", "반려동물·원예", "공예·DIY", "게임·퍼즐", "생활·살림", "패션·뷰티", "운세·점술"]),
        new("만화", ["소년·액션", "순정·로맨스", "판타지·SF", "일상·드라마", "스포츠만화", "추리·공포만화", "교양·역사만화", "웹툰", "그래픽노블"]),
        new("어린이", ["동화", "학습", "지식·교양", "청소년"]),
    ]);

    public static string ParentOf(string subGenre) => subGenre.Split(Separator)[0];
    /// <summary>세부 장르의 이름. 서브 장르까지만 있으면 null.</summary>
    public static string? DetailOf(string? subGenre) => subGenre?.IndexOf(Separator) is >= 0 and var at ? subGenre[(at + 1)..] : null;
    public static bool IsDetailOf(string? subGenre, string? parent) => subGenre is not null && parent is not null && subGenre.StartsWith(parent + Separator, StringComparison.OrdinalIgnoreCase);
    /// <summary>화면과 CSV에 보여줄 이름.</summary>
    public static string Show(string? subGenre) => subGenre?.Replace(Separator.ToString(), " › ") ?? Other;

    /// <summary>목록에 있는 장르로 맞춘다. 장르가 없으면 false, 서브 장르가 없으면 null(기타), 세부 장르만 없으면 서브 장르로 바꾼다.</summary>
    public bool TryResolve(string? genre, string? subGenre, [NotNullWhen(true)] out string? foundGenre, out string? foundSub)
    {
        foundGenre = foundSub = null;
        if (genre is null) return false;
        if (!_byName.TryGetValue(genre, out var definition)) definition = Genres.FirstOrDefault(x => x.FormerNames.Contains(genre));
        if (definition is null) return false;
        foundGenre = definition.Name;
        if (subGenre is null) return true;
        var parent = foundSub = Find(definition, ParentOf(subGenre));
        if (parent is not null && DetailOf(subGenre) is { } detail) foundSub = Find(definition, parent + Separator + detail) ?? parent;
        return true;

        static string? Find(GenreDefinition definition, string name) =>
            definition.SubGenres.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)) ??
            (definition.FormerSubGenres.TryGetValue(name, out var renamed) ? definition.SubGenres.FirstOrDefault(x => x == renamed) : null);
    }

    public bool HasSubGenres(string genre) => _byName.TryGetValue(genre, out var found) && found.SubGenres.Count > 0;

    public static string CleanName(string name) => name.Normalize(NormalizationForm.FormC).Trim();

    /// <summary>쓸 수 있으면 null, 없으면 사용자에게 보여줄 이유.</summary>
    public static string? CheckGenreName(string name, IEnumerable<string> others)
    {
        var clean = CleanName(name);
        if (clean is Unclassified or Duplicates) return $"'{clean}'은(는) 특수 폴더 이름이라 장르로 쓸 수 없습니다.";
        return CheckName(clean, others);
    }

    public static string? CheckSubGenreName(string name, IEnumerable<string> others) =>
        CleanName(name) == Other ? "'기타'는 모든 장르에 자동으로 있으므로 추가하지 않아도 됩니다." : CheckName(CleanName(name), others);

    private static string? CheckName(string name, IEnumerable<string> others)
    {
        if (name.Length == 0) return "이름을 입력해 주세요.";
        if (name.Length > MaxNameLength) return $"이름은 {MaxNameLength}자까지 쓸 수 있습니다.";
        if (!ShelfPath.IsValidFolderName(name)) return "폴더 이름으로 쓸 수 없는 이름입니다. \\ / : * ? \" < > | 문자와 끝의 마침표는 쓸 수 없습니다.";
        return others.Contains(name, StringComparer.OrdinalIgnoreCase) ? $"'{name}'은(는) 이미 있습니다." : null;
    }
}
