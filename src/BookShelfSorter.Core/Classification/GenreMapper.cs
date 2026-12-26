using System.Text.RegularExpressions;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Classification;

/// <param name="IsBroad">'Fiction'처럼 너무 포괄적이어서 다음 단계에서 다시 판별해야 하는 이름.</param>
public sealed record GenreMatch(string Genre, string? SubGenre, bool IsBroad, string Matched);

/// <summary>파일이나 외부 서비스의 장르명을 우리 장르로 바꾼다(R11).</summary>
public static partial class GenreMapper
{
    // "장르/서브 장르: 외부 이름들". 서브 장르가 없는 줄은 장르까지만 알 수 있는 이름이다.
    private const string Table = """
        소설|한국소설: 한국소설, 한국 장편소설, 한국 단편소설, 한국현대소설, 국내소설, korean fiction
        소설|외국소설: 외국소설, 영미소설, 일본소설, 중국소설, 프랑스소설, 독일소설, 러시아소설, 유럽소설, 해외소설, 세계의 소설, 북유럽소설, japanese fiction
        소설|고전: 고전, 고전소설, 고전문학, 세계문학, 세계문학전집, 세계고전, classics, classic, classic fiction, classic literature, literary classics
        소설|판타지: 판타지, 판타지소설, 환타지, 퓨전판타지, 현대판타지, 현판, 정통판타지, 게임판타지, 겜판, 퓨전, fantasy, epic fantasy, high fantasy, urban fantasy, epic, sword sorcery, magic, dragons, paranormal, sf fantasy, science fiction fantasy, litrpg
        소설|무협: 무협, 무협소설, 신무협, 구무협, 정통무협, 무협지, 선협, wuxia, martial arts fiction, xianxia
        소설|로맨스: 로맨스, 로맨스소설, 현대로맨스, 현로, 역사로맨스, 시대로맨스, 로설, 연애소설, romance, contemporary romance, historical romance, love stories, 할리퀸, bl, bl소설, gl, erotica
        소설|로맨스판타지: 로맨스판타지, 로판, 로맨스 판타지, romance fantasy, romantic fantasy, fantasy romance, paranormal romance
        소설|추리·스릴러: 추리, 스릴러, 추리소설, 미스터리, 미스테리, 추리 스릴러, 추리 미스터리, 추리 미스터리 스릴러, 미스터리 스릴러, 범죄소설, 탐정소설, mystery, mysteries, thriller, thrillers, suspense, crime, crime fiction, detective, mysteries thrillers, mystery detective, mystery thriller, thrillers suspense, mystery thriller suspense, espionage
        소설|SF: sf, sf소설, 과학소설, 공상과학, 공상과학소설, 에스에프, science fiction, sci fi, scifi, space opera, dystopian, cyberpunk
        소설|공포: 공포, 공포소설, 호러, 괴담, horror, ghost, ghost stories
        소설|역사소설: 역사소설, 대체역사, 대역, 역사 소설, 대하소설, historical, historical fiction, alternative history, alternate history
        소설|라이트노벨: 라이트노벨, 라노벨, 라이트 노벨, light novel, light novels, ln
        소설: ~소설, ~fiction, ~novel, ~novels, ~웹소설, ~장르소설, ~장편소설, ~단편소설, ~general fiction, ~fiction general, ~fiction literature, ~sci fi fantasy, ~literary, ~literary fiction, ~contemporary fiction, ~short stories, ~young adult fiction, ~소설 일반, ~novela, ~roman, ~action adventure, ~adventure, ~prose
        에세이·시|에세이: 에세이, 수필, 산문, 산문집, 한국에세이, 외국에세이, 에세이집, essay, essays, literary essays
        에세이·시|시: 시, 시집, 한국시, 외국시, 현대시, poetry, poems, poem
        에세이·시|희곡: 희곡, 시나리오, 대본, drama, plays, screenplays
        에세이·시: 에세이 시, 시 에세이
        인문|철학: 철학, 서양철학, 동양철학, 윤리학, 논리학, 미학, philosophy, ethics, logic
        인문|심리: 심리, 심리학, 정신분석, psychology, psychoanalysis, 교양심리
        인문|종교: 종교, 기독교, 개신교, 천주교, 가톨릭, 불교, 이슬람, 신학, 성경, religion, christianity, buddhism, bibles, theology, christian life, spirituality, body mind spirit, religion spirituality
        인문|언어·문학: 언어 문학, 언어학, 문학이론, 문학비평, 국어학, 글쓰기, literary criticism, linguistics, language arts disciplines, literary collections
        인문: 인문, 인문학, 인문교양, 인문 교양, humanities
        역사|한국사: 한국사, 한국역사, 조선사, 고려사, korean history
        역사|동양사: 동양사, 중국사, 일본사, 아시아사, asian history, chinese history
        역사|서양사: 서양사, 유럽사, 미국사, 로마사, european history, ancient rome, ancient greece
        역사|인물·전기: 인물, 전기, 평전, 자서전, 회고록, 위인전, 인물 전기, 자서전 평전, biography, autobiography, memoir, memoirs, biography autobiography, personal memoirs, biographies memoirs
        역사: 역사, 세계사, 역사 문화, history, world history, military history
        사회|정치: 정치, 정치학, 외교, 정치외교, politics, political science, international relations
        사회|법: 법, 법학, 법률, law
        사회|사회문제: 사회문제, 사회 문제, 사회학, 여성학, 페미니즘, 환경문제, sociology, social issues, feminism, true crime, current affairs
        사회|교육: 교육, 교육학, education, teaching
        사회: 사회, 사회과학, 정치 사회, 사회 정치, social science, social sciences, society
        경제·경영|경제: 경제, 경제학, 경제이론, 세계경제, economics, economy
        경제·경영|경영: 경영, 경영학, 경영전략, 리더십, 창업, management, leadership, entrepreneurship, business economics, business
        경제·경영|투자: 투자, 재테크, 주식, 부동산, 투자 재테크, 재테크 투자, 펀드, investing, investments, personal finance, stocks, real estate, finance
        경제·경영|마케팅: 마케팅, 광고, 브랜드, 마케팅 세일즈, marketing, advertising, sales selling
        경제·경영: 경제 경영, 경영 경제, 경제경영, business money, business finance, business personal finance
        자기계발|성공·습관: 성공, 습관, 성공 습관, 처세, 성공학, 시간관리, success, habits, motivational, time management, personal growth, personal success
        자기계발|인간관계: 인간관계, 대화법, 화술, 협상, relationships, communication, interpersonal relations
        자기계발|업무능력: 업무능력, 기획, 보고서, 프레젠테이션, 직장생활, careers, business communication, presentations
        자기계발: 자기계발, 자기 계발, 자기개발, self help, self improvement, personal development
        과학|수학: 수학, 통계학, 기하학, mathematics, math, statistics, algebra, calculus, geometry
        과학|물리: 물리, 물리학, 양자역학, physics, quantum physics
        과학|화학: 화학, chemistry
        과학|생명과학: 생명과학, 생물, 생물학, 유전학, 진화론, 뇌과학, biology, life sciences, evolution, genetics, neuroscience
        과학|천문·지구과학: 천문 지구과학, 천문, 천문학, 지구과학, 우주과학, 기상학, astronomy, earth sciences, cosmology, space science
        과학: 과학, 자연과학, 교양과학, 과학일반, science, nature, science nature, popular science
        IT|프로그래밍: 프로그래밍, 프로그래밍 언어, 컴퓨터 프로그래밍, 소프트웨어 개발, 웹개발, 코딩, programming, programming languages, software development, software engineering, web development, computer programming, python, javascript
        IT|AI·데이터: ai 데이터, ai, 인공지능, 데이터, 데이터 분석, 빅데이터, 머신러닝, 딥러닝, 데이터베이스, artificial intelligence, machine learning, data science, databases, data processing, intelligence ai semantics
        IT|네트워크·보안: 네트워크 보안, 네트워크, 보안, 정보보안, 해킹, networking, network, security, internet security, cybersecurity
        IT|디자인·그래픽: 디자인 그래픽, 그래픽, 웹디자인, 컴퓨터그래픽, 그래픽디자인, graphic design, computer graphics, web design
        IT: it, 컴퓨터, 컴퓨터 it, it 컴퓨터, 컴퓨터 모바일, it 모바일, 컴퓨터공학, computers, computer, computer science, internet, technology computers, computers technology, computers internet, software
        공학·의학|기계: 기계, 기계공학, mechanical engineering, mechanical
        공학·의학|전기·전자: 전기 전자, 전기, 전자, 전자공학, 전기공학, electronics, electrical, electrical engineering
        공학·의학|건축: 건축, 건축학, 토목, 건축 토목, architecture, civil engineering
        공학·의학|의학·약학: 의학 약학, 의학, 약학, 간호, 간호학, 한의학, 의약학, 의약학 간호학, medical, medicine, pharmacy, nursing
        공학·의학: 공학, 기술공학, 기술 공학, engineering, technology engineering, technology
        외국어·수험|영어: 영어, 토익, 토플, 영어회화, 영문법, english, english language, esl, toeic, toefl
        외국어·수험|일본어: 일본어, jlpt, japanese, japanese language
        외국어·수험|중국어: 중국어, hsk, chinese, chinese language
        외국어·수험|자격증: 자격증, 국가기술자격, 기술자격, 자격시험, certification
        외국어·수험|수험서: 수험서, 수험, 고시, 공무원, 수능, 문제집, 수험서 자격증, study aids, test preparation
        외국어·수험: 외국어, 어학, 언어학습, 국어 외국어, foreign language study, language learning
        취미·실용|요리: 요리, 음식, 요리 음식, 베이킹, 와인, 커피, cooking, cookbooks, food, cookbooks food wine, food wine
        취미·실용|건강: 건강, 다이어트, 건강 다이어트, 요가, 필라테스, 명상, health, fitness, health fitness, diet, health wellness, health mind body, yoga
        취미·실용|여행: 여행, 여행에세이, 국내여행, 해외여행, 여행가이드, travel, guidebooks
        취미·실용|육아: 육아, 임신 출산, 임신 육아, 임신 출산 육아, 자녀교육, parenting, family relationships, pregnancy
        취미·실용|예술·음악: 예술 음악, 예술, 음악, 미술, 사진, 영화, 예술 대중문화, art, arts, music, photography, performing arts, film, painting, arts entertainment
        취미·실용|스포츠: 스포츠, 운동, 골프, 낚시, 등산, 축구, 야구, sports, sports recreation, outdoors
        취미·실용: 취미, 실용, 취미 실용, 가정 살림, 가정, 생활, 취미 레저, 반려동물, crafts hobbies, house home, hobbies, games, pets, gardening
        만화: 만화, 코믹, 코믹스, 웹툰, 만화책, 그래픽노블, 순정만화, 소년만화, comics, comic, manga, manhwa, webtoon, graphic novel, graphic novels, comics graphic novels, comic books
        어린이|동화: 동화, 그림책, 창작동화, 전래동화, 동시, 동화책, picture books, fairy tales, bedtime stories
        어린이|학습: 어린이 학습, 학습만화, 초등학습, 초등참고서, 유아학습, juvenile nonfiction
        어린이: 어린이, 유아, 아동, 어린이 유아, 유아 어린이, 아동도서, 아동문학, children, childrens books, childrens, juvenile fiction, juvenile literature, kids, juvenile
        """;

    private static readonly Dictionary<string, GenreMatch> Known = Load();

    // 책의 형태나 대상 독자를 나타내므로, 함께 적힌 주제보다 먼저 본다.
    private static readonly string[] Dominant = ["만화", "어린이", "소설"];

    private static Dictionary<string, GenreMatch> Load()
    {
        var result = new Dictionary<string, GenreMatch>();
        // 세부 장르까지 알 수 있는 이름을 먼저 쓴다.
        foreach (var entry in GenreDetails.All)
            foreach (var name in entry.Names) result.TryAdd(TextKey.ForTitle(name), new GenreMatch(entry.Genre, entry.SubGenre, false, name));
        foreach (var line in Table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = line.IndexOf(':');
            var target = line[..colon].Split('|');
            foreach (var raw in line[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries))
            {
                var broad = raw[0] == '~';
                var name = broad ? raw[1..] : raw;
                result.TryAdd(TextKey.ForTitle(name), new GenreMatch(target[0], target.Length > 1 ? target[1] : null, broad, name));
            }
        }
        return result;
    }

    public static bool IsKnownName(string name) => Known.ContainsKey(TextKey.ForTitle(name));

    /// <summary>표에 있는 우리 장르. 테스트에서 기본 장르 목록과 맞는지 확인한다.</summary>
    public static IEnumerable<GenreMatch> Targets => Known.Values;

    /// <summary>장르명 여러 개를 하나로 정한다.</summary>
    /// <param name="conflict">후보가 엇갈리면 그 내용.</param>
    public static GenreMatch? Map(IEnumerable<string> subjects, GenreCatalog catalog, out string? conflict)
    {
        conflict = null;
        var matches = subjects.Select(x => MapOne(x, catalog)).OfType<GenreMatch>().ToList();
        if (matches.Count == 0) return null;
        var genre = Dominant.FirstOrDefault(x => matches.Any(m => m.Genre == x))
            ?? (matches.FirstOrDefault(x => x.SubGenre is not null) ?? matches[0]).Genre;
        var same = matches.Where(x => x.Genre == genre).ToList();
        var subs = same.Where(x => x.SubGenre is not null).DistinctBy(x => x.SubGenre).ToList();
        // 같은 서브 장르 안에서는 엇갈린 것으로 보지 않고, 세부 장르를 아는 이름을 쓴다.
        subs = [.. subs.GroupBy(x => GenreCatalog.ParentOf(x.SubGenre!)).Select(x => x.FirstOrDefault(y => GenreCatalog.DetailOf(y.SubGenre) is not null) ?? x.First())];

        // 소설, 만화, 어린이에 함께 적힌 다른 장르는 책의 소재로 본다.
        var others = Dominant.Contains(genre) ? [] : matches.Where(x => x.Genre != genre).Select(x => x.Genre).Distinct().ToList();
        if (subs.Count > 1 || others.Count > 0)
            conflict = string.Join(", ", subs.Select(x => $"{x.Genre}\\{x.SubGenre}").DefaultIfEmpty(genre).Concat(others));
        return subs.FirstOrDefault() ?? same[0];
    }

    private static GenreMatch? MapOne(string subject, GenreCatalog catalog)
    {
        // 'Fiction / Fantasy / Epic'이나 '국내도서>소설>한국소설'은 앞쪽이 큰 분류다.
        GenreMatch? result = null;
        foreach (var level in Levels().Split(subject))
        {
            var match = Lookup(level, catalog);
            if (match is null) continue;
            if (result is null || match.Genre == result.Genre && match.SubGenre is not null && !GenreCatalog.IsDetailOf(result.SubGenre, match.SubGenre)) result = match;
        }
        return result;
    }

    private static GenreMatch? Lookup(string name, GenreCatalog catalog)
    {
        var key = TextKey.ForTitle(name);
        if (key.Length == 0) return null;
        // 사용자가 만든 장르 이름이 그대로 적혀 있으면 표보다 먼저 쓴다.
        if (catalog.SubGenreKeys.TryGetValue(key, out var mine)) return new GenreMatch(mine.Genre, mine.SubGenre, false, name.Trim());
        if (Known.TryGetValue(key, out var known) && catalog.TryResolve(known.Genre, known.SubGenre, out var g, out var s))
            return new GenreMatch(g, s, known.IsBroad, name.Trim());
        return catalog.GenreKeys.TryGetValue(key, out var own) ? new GenreMatch(own, null, false, name.Trim()) : null;
    }

    [GeneratedRegex(@"\s*(?:>|\s/\s|\s--\s|;|\|)\s*")]
    private static partial Regex Levels();
}
