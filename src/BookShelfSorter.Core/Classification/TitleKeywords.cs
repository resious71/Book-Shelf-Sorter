using System.Text.RegularExpressions;

namespace BookShelfSorter.Core.Classification;

/// <summary>제목에 있는 말로 장르를 추정한다. 소설 제목에도 쓰일 만한 말은 넣지 않거나 신뢰도를 낮춘다.</summary>
public static class TitleKeywords
{
    private sealed record Entry(string Genre, string? SubGenre, bool IsStrong, Regex Pattern);

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static Entry Strong(string genre, string? sub, string pattern) => new(genre, sub, true, new Regex(pattern, Options));
    private static Entry Weak(string genre, string? sub, string pattern) => new(genre, sub, false, new Regex(pattern, Options));

    private static readonly Entry[] Entries =
    [
        Strong("외국어·수험", "자격증", @"정보처리\s*(산업)?기사|(산업기사|기능사|기사)\s*(필기|실기)|공인중개사|한국사\s*능력\s*검정|컴퓨터\s*활용\s*능력|컴활\s*[12]급"),
        Strong("외국어·수험", "수험서", @"수능\s*(특강|완성|기출|대비)|기출\s*문제|모의\s*고사|(공무원|임용|고시).*(기출|문제집|기본서|필기)"),
        Strong("외국어·수험", "영어", @"토익|토플|텝스|오픽|영문법|영단어|영어\s*(회화|공부|문법|단어)|(?<![a-z])(toeic|toefl|ielts)(?![a-z])"),
        Strong("외국어·수험", "일본어", @"일본어\s*(회화|문법|단어|공부|첫걸음|능력시험)|(?<![a-z])jlpt(?![a-z])"),
        Strong("외국어·수험", "중국어", @"중국어\s*(회화|문법|단어|공부|첫걸음)|(?<![a-z])hsk(?![a-z])"),
        Strong("IT", "프로그래밍", @"(?<![가-힣])(파이썬|자바스크립트|타입스크립트|코틀린|스프링\s*부트|리액트)|(?<![가-힣])자바(의\s*정석|\s*(프로그래밍|웹|완벽|입문|기초))|프로그래밍|코딩\s*(테스트|입문|기초)|(?<![a-z])(python|javascript|typescript|kotlin|java|node\.js|django|programming)(?![a-z])|(?<![a-z])c(\+\+|\#)"),
        Strong("IT", "AI·데이터", @"머신\s*러닝|딥\s*러닝|빅데이터|데이터\s*(분석|과학|사이언스)|텐서플로|파이토치|챗\s*gpt|(?<![a-z])(machine\s*learning|deep\s*learning|data\s*science|sql|chatgpt)(?![a-z])"),
        Strong("IT", "네트워크·보안", @"정보\s*보안|네트워크\s*(보안|관리|입문)|모의\s*해킹"),
        Strong("IT", "디자인·그래픽", @"(?<![가-힣])(포토샵|일러스트레이터|피그마)|(?<![a-z])(photoshop|illustrator|figma)(?![a-z])"),
        Strong("과학", "수학", @"미적분|선형\s*대수|(?<![a-z])(calculus|linear\s*algebra)(?![a-z])"),
        Strong("과학", "물리", @"물리학|양자\s*역학"),
        Strong("과학", "화학", @"(유기|무기|일반|분석)\s*화학"),
        Strong("과학", "생명과학", @"생물학|유전학|생명\s*과학"),
        Strong("과학", "천문·지구과학", @"천문학|지구\s*과학"),
        Strong("공학·의학", "의학·약학", @"해부학|약리학|간호학|병리학|생리학"),
        Strong("공학·의학", "기계", @"기계\s*공학|(재료|유체|열)\s*역학"),
        Strong("공학·의학", "전기·전자", @"(전자|전기)\s*공학|회로\s*이론"),
        Strong("경제·경영", "투자", @"재테크|(주식|부동산|가치|배당|etf)\s*투자"),
        Strong("경제·경영", "마케팅", @"마케팅"),
        Strong("경제·경영", "경제", @"경제학"),
        Strong("경제·경영", "경영", @"경영학|경영\s*전략"),
        Strong("인문", "심리", @"심리학"),
        Strong("역사", "한국사", @"조선\s*왕조\s*실록|(?<![가-힣])한국사(?!\s*능력)"),
        Strong("역사", "세계사", @"(?<![가-힣])세계사"),
        Strong("역사", "인물·전기", @"평전|자서전"),
        Strong("취미·실용", "요리", @"레시피|요리책"),
        Strong("취미·실용", "육아", @"이유식|육아"),
        Strong("취미·실용", "여행", @"여행\s*가이드|가이드북"),
        Strong("에세이·시", "에세이", @"에세이|산문집|수필집"),
        Strong("에세이·시", "시", @"(?<![가-힣])시집(?![가-힣])|시선집"),
        Strong("에세이·시", "희곡", @"희곡집|희곡선"),
        Strong("소설", "라이트노벨", @"라이트\s*노벨"),
        Strong("소설", "추리·스릴러", @"추리\s*소설"),
        Strong("소설", "역사소설", @"역사\s*소설|대하\s*소설"),
        Strong("어린이", "동화", @"전래\s*동화|동화집|그림책"),
        Weak("소설", null, @"장편\s*소설|단편\s*소설|단편집"),
        Weak("IT", "오피스·활용", @"(?<![가-힣])엑셀|(?<![a-z])excel(?![a-z])"),
        Weak("IT", "운영체제·클라우드", @"(?<![가-힣])(리눅스|쿠버네티스|도커)|(?<![a-z])(linux|kubernetes|docker)(?![a-z])"),
        Weak("IT", null, @"(?<![가-힣])(알고리즘|인공지능)|(?<![a-z])algorithms?(?![a-z])"),
        Weak("인문", "철학", @"철학"),
        Weak("과학", null, @"(?<![가-힣])과학"),
        Weak("과학", "수학", @"(?<![가-힣])수학(?!여행)"),
        Weak("외국어·수험", "영어", @"(?<![가-힣])영어"),
        Weak("외국어·수험", "일본어", @"(?<![가-힣])일본어"),
        Weak("외국어·수험", "중국어", @"(?<![가-힣])중국어"),
        Weak("취미·실용", "건강", @"다이어트|건강법"),
        Weak("자기계발", null, @"자기\s*계발"),
    ];

    /// <param name="conflict">다른 장르의 말도 함께 있으면 그 내용.</param>
    public static (GenreMatch Match, bool IsStrong)? Find(string title, GenreCatalog catalog, out string? conflict)
    {
        conflict = null;
        var found = new List<(GenreMatch Match, bool IsStrong)>();
        foreach (var entry in Entries)
            if (entry.Pattern.Match(title) is { Success: true } hit && catalog.TryResolve(entry.Genre, entry.SubGenre, out var genre, out var sub))
                found.Add((new GenreMatch(genre, sub, false, hit.Value), entry.IsStrong));
        if (found.Any(x => x.IsStrong)) found.RemoveAll(x => !x.IsStrong);
        if (found.Count == 0) return null;
        var first = found[0];
        if (found.Any(x => x.Match.Genre != first.Match.Genre))
        {
            conflict = string.Join(", ", found.Select(x => x.Match.Genre).Distinct());
            return first;
        }
        // 장르는 같고 서브 장르만 엇갈리면 장르까지만 정한다.
        return found.Any(x => x.Match.SubGenre != first.Match.SubGenre) ? (first.Match with { SubGenre = null }, first.IsStrong) : first;
    }
}
