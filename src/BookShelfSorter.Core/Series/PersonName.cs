using System.Text.RegularExpressions;

namespace BookShelfSorter.Core.Series;

public enum NameLikelihood
{
    None,
    /// <summary>이름일 수도, 부제목일 수도 있다. 시리즈를 나누는 근거로 쓰지 않는다.</summary>
    Possible,
    Likely,
}

/// <summary>파일명의 한 부분이 사람 이름처럼 보이는지 판단한다.</summary>
public static partial class PersonName
{
    private const string Surnames =
        "김이박최정강조윤장임한오서신권황안송류전홍고문양손배백허유남심노하곽성차주우구민진지엄채원천방공현함변염여추도석선설마길연위표명기반왕금옥육인맹제모탁국어은편용";

    private static readonly HashSet<string> DoubleSurnames = ["남궁", "황보", "제갈", "사공", "선우", "서문", "독고", "동방"];

    // 성씨로 시작하지만 책 제목이나 꼬리표로 더 자주 쓰이는 말.
    private static readonly HashSet<string> NotNames =
    [
        "마법사", "이방인", "정글북", "연재본", "전자책", "이야기", "신세계", "여행기", "인문학", "심리학", "경제학", "경영학", "천문학", "유전학",
        "공무원", "한국어", "한국사", "세계사", "영어", "정치학", "안내서", "입문서", "전래동화", "고전", "장편", "전집", "전권", "정발", "정식",
        "한글", "한국", "국내", "외국", "성인", "신간", "최신", "공유", "연재", "하권", "상권", "중권", "전편", "후편", "서문", "소설", "장편소설",
        "지식인", "전쟁", "인간", "사랑", "조선", "고려", "하루", "우주", "인생", "기억", "주식", "성장", "여행", "방법", "공부", "문학", "위인전",
        "마지막", "하늘", "지구", "도시", "전설", "용사", "기사", "황제", "공주", "왕자", "여왕", "제국", "마왕", "모험", "한정판", "이벤트", "정리본",
        "고급편", "기초편", "기본편", "심화편", "실전편", "활용편", "이론편", "문제집", "해설집", "정답지", "수정본", "원본", "편집본", "최종본", "교정본",
    ];

    public static NameLikelihood Judge(string text)
    {
        var name = text.Trim();
        if (name.Length is < 2 or > 40 || name.Any(char.IsDigit) || NotNames.Contains(name)) return NameLikelihood.None;
        if (LastFirst().IsMatch(name)) return NameLikelihood.Possible;
        // 공저는 모두 이름이어야 한다.
        if (Separators().IsMatch(name))
        {
            var parts = Separators().Split(name).Where(x => x.Length > 0).Select(Judge).ToList();
            return parts.Count == 0 ? NameLikelihood.None : parts.Min();
        }
        if (Hangul().IsMatch(name))
        {
            if (name.Length == 3 && Surnames.Contains(name[0])) return NameLikelihood.Likely;
            if (name.Length is 3 or 4 && DoubleSurnames.Contains(name[..2])) return NameLikelihood.Likely;
            return name.Length == 2 && Surnames.Contains(name[0]) ? NameLikelihood.Possible : NameLikelihood.None;
        }
        if (Initials().IsMatch(name)) return NameLikelihood.Likely;
        if (LatinName().IsMatch(name)) return NameLikelihood.Possible;
        // 외국 이름의 한글 표기: 조지 오웰, 무라카미 하루키
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (Sentence().IsMatch(name)) return NameLikelihood.None;
        return words.Length is 2 or 3 && words.All(x => x.Length is >= 1 and <= 6 && Hangul().IsMatch(x) && !Particle().IsMatch(x))
            ? NameLikelihood.Possible
            : NameLikelihood.None;
    }

    public static IReadOnlyList<string> Split(string text) => LastFirst().Match(text.Trim()) is { Success: true } one
        ? [$"{one.Groups["first"].Value} {one.Groups["last"].Value}"]
        : [.. Separators().Split(text).Select(x => x.Trim()).Where(x => x.Length > 0)];

    [GeneratedRegex(@"\s*[,&;·]\s*(?=\S)")]
    private static partial Regex Separators();

    // Orwell, George
    [GeneratedRegex(@"^(?<last>\p{Lu}[\p{L}'-]+),\s(?<first>\p{Lu}[\p{L}'-]+)$")]
    private static partial Regex LastFirst();

    [GeneratedRegex(@"^[가-힣]+$")]
    private static partial Regex Hangul();

    // J.K. 롤링, 조지 R.R. 마틴, George R. R. Martin
    [GeneratedRegex(@"^(?:[A-Z]\.\s?){1,3}\s?[\p{L}'-]+$|^[\p{L}'-]+\s(?:[A-Z]\.\s?){1,3}[\p{L}'-]+$")]
    private static partial Regex Initials();

    [GeneratedRegex(@"^\p{Lu}[\p{L}'-]+(?:\s(?:de|van|von|der|la|le|\p{Lu}[\p{L}'-]+)){1,3}$")]
    private static partial Regex LatinName();

    // "소년이 온다"
    [GeneratedRegex(@"^..+[이가]\s|[가-힣]다$")]
    private static partial Regex Sentence();

    [GeneratedRegex(@".의$|..+(을|를|은|는|과|와|에|에서|으로|하는|있는|없는)$")]
    private static partial Regex Particle();
}
