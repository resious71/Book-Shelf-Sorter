using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Online;

/// <param name="IsRough">소설의 종류를 몰라 나라로만 나눈 서브 장르.</param>
/// <param name="Conflict">번호만으로는 정할 수 없는 장르 후보.</param>
public sealed record KdcMatch(string Genre, string? SubGenre, bool IsRough = false, string? Conflict = null)
{
    /// <summary>같은 부가기호를 쓰기도 하는 다른 장르. 제목이 이 가운데 하나를 가리키면 제목을 따른다.</summary>
    public IReadOnlyList<string> Others { get; init; } = [];
}

/// <summary>한국십진분류(KDC 6판) 번호와 ISBN 부가기호를 우리 장르로 바꾼다(R11).</summary>
public static class KdcMapper
{
    // "번호: 장르|서브 장르". 더 긴 번호를 먼저 쓴다. 소수점은 뺀다(004.73 → 00473).
    private const string Table = """
        001: 인문
        003: 과학
        004: IT
        00461: IT|네트워크·보안
        00473: IT|AI·데이터
        005: IT|프로그래밍
        00575: IT|AI·데이터
        01: 인문
        02: 인문|출판·도서관
        029: 인문|언어·문학
        04: 에세이·시|에세이
        07: 사회|언론·미디어
        1: 인문|철학
        18: 인문|심리
        188: 취미·실용|운세·점술
        1991: 자기계발|성공·습관
        2: 인문|종교
        219: 인문|신화·민속
        3: 사회
        32: 경제·경영|경제
        324: 경제·경영|경영
        325: 경제·경영|경영
        326: 경제·경영
        327: 경제·경영|투자
        328: 경제·경영
        33: 사회|사회문제
        331: 사회|사회학
        337: 사회|사회문제\여성·젠더
        338: 사회|사회문제\노동·복지
        38: 인문|신화·민속\민속·전설
        39: 사회|국방·군사
        34: 사회|정치
        35: 사회|행정·정책
        36: 사회|법
        37: 사회|교육
        4: 과학
        41: 과학|수학
        42: 과학|물리
        43: 과학|화학
        44: 과학|천문·지구과학
        45: 과학|천문·지구과학
        46: 과학|천문·지구과학
        47: 과학|생명과학
        5: 공학·의학
        51: 공학·의학|의학·약학
        517: 취미·실용|건강
        52: 공학·의학|농림·수산
        525: 취미·실용|반려동물·원예\식물·원예
        539: 공학·의학|에너지·환경\환경공학
        54: 공학·의학|건축
        55: 공학·의학|기계
        56: 공학·의학|전기·전자
        57: 공학·의학|화학공학·재료
        59: 취미·실용
        592: 취미·실용|패션·뷰티
        595: 취미·실용|생활·살림
        594: 취미·실용|요리
        597: 취미·실용|건강
        598: 취미·실용|육아
        6: 취미·실용|예술·음악
        63: 취미·실용|공예·DIY
        657: 만화
        69: 취미·실용|스포츠
        691: 취미·실용|게임·퍼즐
        7: 외국어·수험
        70: 인문|언어·문학
        71: 인문|언어·문학
        72: 외국어·수험|중국어
        73: 외국어·수험|일본어
        74: 외국어·수험|영어
        75: 외국어·수험|유럽어\독일어
        76: 외국어·수험|유럽어\프랑스어
        77: 외국어·수험|유럽어\스페인어
        78: 외국어·수험|유럽어\이탈리아어
        79: 외국어·수험|기타 외국어
        8: 인문|언어·문학
        8083: 소설|고전
        9: 역사
        911: 역사|한국사
        90: 역사|세계사
        91: 역사|동양사
        93: 역사|기타 지역사\아프리카사
        94: 역사|서양사\미국사
        95: 역사|기타 지역사\중남미·오세아니아사
        96: 역사|기타 지역사\중남미·오세아니아사
        98: 취미·실용|여행
        99: 역사|인물·전기
        15: 인문|철학\동양철학
        16: 인문|철학\서양철학
        17: 인문|철학\윤리·논리
        19: 인문|철학\윤리·논리
        22: 인문|종교\불교
        23: 인문|종교\기독교
        27: 인문|종교\세계종교
        28: 인문|종교\세계종교
        412: 과학|수학\대수·해석
        413: 과학|수학\확률·통계
        414: 과학|수학\대수·해석
        415: 과학|수학\기하
        48: 과학|생명과학\동식물
        49: 과학|생명과학\동식물
        511: 공학·의학|의학·약학\기초의학
        512: 공학·의학|의학·약학\임상·간호
        518: 공학·의학|의학·약학\약학
        519: 공학·의학|의학·약학\한의학
        66: 취미·실용|예술·음악\미술·사진
        67: 취미·실용|예술·음악\음악
        912: 역사|동양사\중국사
        913: 역사|동양사\일본사
        92: 역사|서양사\유럽사
        921: 역사|서양사\고대 그리스·로마
        922: 역사|서양사\고대 그리스·로마
        9811: 취미·실용|여행\국내여행
        """;

    private static readonly Dictionary<string, (string Genre, string? SubGenre)> Known = Table
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split(": "))
        .ToDictionary(x => x[0], x => x[1].Split('|') is [var genre, var sub] ? (genre, (string?)sub) : (x[1], null));

    /// <summary>표에 있는 우리 장르. 테스트에서 기본 장르 목록과 맞는지 확인한다.</summary>
    public static IEnumerable<(string Genre, string? SubGenre)> Targets => Known.Values;

    /// <summary>부가기호는 독자층과 형태를 알려 주므로 주제보다 먼저 본다. KDC가 없으면 부가기호의 내용 분류를 쓴다.</summary>
    public static KdcMatch? Map(string? kdc, string? addCode)
    {
        var add = Digits(addCode) is { Length: 5 } five ? five : null;
        var number = Digits(kdc);
        if (number.Length < 3) number = "";

        if (add is not null && add[1] == '7' && add[0] != '7' || number.StartsWith("657", StringComparison.Ordinal)) return new KdcMatch("만화", null);
        if (IsFairyTale(number)) return new KdcMatch("어린이", "동화");
        switch (add?[0])
        {
            case '7': return new KdcMatch("어린이", add[1] == '7' || (number.Length > 0 ? number : add[2..])[0] == '8' ? "동화" : null);
            case '6': return new KdcMatch("어린이", "학습");
            case '5': return new KdcMatch("외국어·수험", "수험서");
        }
        if (number.Length > 0) return ByNumber(number, isPrecise: true);
        return add is null ? null : ByAddCode(add);
    }

    /// <summary>부가기호의 내용 분류는 두 자리까지만 뜻이 있어 KDC보다 넓다. 여러 서브 장르가 섞인 번호는 장르까지만 정한다.</summary>
    private static KdcMatch? ByAddCode(string add)
    {
        var isPractical = add[0] == '1';
        return add[2..4] switch
        {
            "00" when add[0] is '1' or '9' => new KdcMatch("IT", null, Conflict: "IT, 인문") { Others = ["인문", "과학"] }, // 총류와 컴퓨터 과학이 함께 쓴다.
            "18" => new KdcMatch("인문", "심리") { Others = ["자기계발", "취미·실용"] },
            "19" => new KdcMatch("자기계발", null, Conflict: "자기계발, 인문") { Others = ["인문"] }, // 윤리학과 자기계발
            "32" => new KdcMatch("경제·경영", null) { Others = ["자기계발"] },
            "33" => new KdcMatch("사회", null) { Others = ["자기계발"] },
            "37" => new KdcMatch("사회", "교육") { Others = ["취미·실용", "외국어·수험", "자기계발"] },
            "50" => new KdcMatch("공학·의학", null) { Others = ["과학", "IT"] },
            "51" => isPractical || add[0] == '0' ? new KdcMatch("취미·실용", "건강") { Others = ["공학·의학"] } : new KdcMatch("공학·의학", "의학·약학"),
            "52" => new KdcMatch("공학·의학", "농림·수산") { Others = ["취미·실용"] },
            "53" => new KdcMatch("공학·의학", null) { Others = ["IT"] },
            "56" => new KdcMatch("공학·의학", "전기·전자") { Others = ["IT"] },
            "57" => new KdcMatch("공학·의학", "화학공학·재료") { Others = ["취미·실용"] },
            "59" => new KdcMatch("취미·실용", null),
            "60" or "65" => new KdcMatch("취미·실용", "예술·음악") { Others = ["IT"] },
            "69" => new KdcMatch("취미·실용", null),
            "91" => new KdcMatch("역사", null), // 아시아에는 한국도 들어간다.
            "98" => new KdcMatch("취미·실용", "여행") { Others = ["에세이·시"] },
            _ => ByNumber(add[2..], isPrecise: false) is { } match ? match with { Others = match.Genre == "소설" ? ["에세이·시", "인문"] : [] } : null,
        };
    }

    private static KdcMatch? ByNumber(string number, bool isPrecise)
    {
        // 810~889는 가운데 숫자가 언어, 끝 숫자가 문학의 형식이다. 890~899는 언어만 알 수 있다.
        if (number[0] == '8' && number[1] != '0')
        {
            var country = number[1] switch
            {
                '1' => "한국소설", '2' => @"외국소설\중국소설", '3' => @"외국소설\일본소설", '4' => @"외국소설\영미소설",
                '5' => @"외국소설\독일소설", '6' => @"외국소설\프랑스소설", '7' => @"외국소설\스페인·중남미소설", '8' => @"외국소설\유럽소설", _ => "외국소설",
            };
            var form = number[1] == '9' ? '?' : number[2];
            switch (form)
            {
                case '1': return new KdcMatch("에세이·시", "시");
                case '2': return new KdcMatch("에세이·시", "희곡");
                case '3' when number.StartsWith("8135", StringComparison.Ordinal): return new KdcMatch("소설", "고전");
                case '3': return new KdcMatch("소설", country, IsRough: true);
                case '4' or '5' or '6' or '7' or '8': return new KdcMatch("에세이·시", "에세이");
            }
            // 부가기호의 810은 소설, 시, 수필에 모두 쓰인다.
            if (!isPrecise || form == '?') return new KdcMatch("소설", country, IsRough: true, Conflict: "소설, 에세이·시");
        }
        for (var length = Math.Min(number.Length, 6); length > 0; length--)
            if (Known.TryGetValue(number[..length], out var found)) return new KdcMatch(found.Genre, found.SubGenre);
        return null; // 000, 030, 050, 080처럼 주제를 알 수 없는 번호
    }

    // 813.8 한국 동화, 833.8 일본 동화
    private static bool IsFairyTale(string number) => number.Length >= 4 && number[0] == '8' && number[1] is >= '1' and <= '8' && number[2] == '3' && number[3] == '8';

    /// <summary>"813.7", "K813.7", "813.7-25"에서 번호만 남긴다.</summary>
    private static string Digits(string? value)
    {
        if (value is null) return "";
        var start = 0;
        while (start < value.Length && !char.IsAsciiDigit(value[start])) start++;
        return string.Concat(value[start..].TakeWhile(x => char.IsAsciiDigit(x) || x == '.').Where(char.IsAsciiDigit));
    }
}
