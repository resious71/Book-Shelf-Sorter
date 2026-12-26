using System.Text.RegularExpressions;
using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Core.Classification;

/// <summary>기본 세부 장르(R76). 외부 장르명과, 서브 장르를 안 뒤에 제목에서 찾을 말을 함께 둔다.</summary>
public static class GenreDetails
{
    /// <param name="SubGenre">서브 장르\세부 장르. 서브 장르만 적힌 줄은 장르만 아는 책의 서브 장르를 찾을 때 쓴다.</param>
    /// <param name="Names">세부 장르로 바꿀 외부 장르명.</param>
    public sealed record Entry(string Genre, string SubGenre, IReadOnlyList<string> Names, Regex? Pattern)
    {
        /// <summary>장르를 더 잘게 나누면서 더한 항목(R80).</summary>
        public bool IsNew { get; init; }
    }

    // "장르|서브 장르\세부 장르: 외부 이름들 :: 제목에서 찾을 말". 제목의 말은 서브 장르가 이미 정해진 책에만 쓴다.
    // 같은 서브 장르 안에서는 위에 있는 줄을 먼저 본다. +는 R80에서 더한 항목이다.
    private const string Table = """
        +소설|한국소설\문학상·수상작품집: 문학상 수상작품집, 수상작품집 :: 문학상|수상\s*작품집|신춘문예|젊은작가상
        +소설|한국소설\청소년소설: 청소년소설, 청소년 문학 :: 청소년
        소설|한국소설\현대소설: 한국현대소설, 한국 장편소설
        소설|한국소설\근대소설: 한국근대소설 :: 이광수|김유정|이효석|현진건|채만식|이상\s*전집
        소설|한국소설\단편집: 한국 단편소설, 한국단편소설 :: 단편|소설집
        +소설|한국소설\가족·성장소설: 성장소설, 가족소설 :: 가족\s*소설|성장\s*소설
        +소설|외국소설\독일소설: 독일소설, 독일문학, german fiction
        +소설|외국소설\프랑스소설: 프랑스소설, 프랑스문학, french fiction
        +소설|외국소설\러시아소설: 러시아소설, 러시아문학, russian fiction
        +소설|외국소설\북유럽소설: 북유럽소설, scandinavian fiction
        +소설|외국소설\스페인·중남미소설: 스페인소설, 중남미소설, 라틴아메리카소설, spanish fiction, latin american fiction
        소설|외국소설\영미소설: 영미소설, 미국소설, 영국소설, american fiction, english fiction, british fiction
        소설|외국소설\일본소설: 일본소설, japanese fiction
        소설|외국소설\중국소설: 중국소설, chinese fiction
        소설|외국소설\유럽소설: 유럽소설
        +소설|외국소설\아시아·기타소설: 아시아소설, 인도소설, 동남아소설, 아프리카소설, 중동소설
        소설|고전\한국고전: 한국고전, 한국고전소설, 한국고전문학 :: 홍길동|춘향|심청|흥부|구운몽|박씨전|금오신화|열하일기
        소설|고전\동양고전: 동양고전, 중국고전, 일본고전 :: 삼국지|수호지|수호전|서유기|홍루몽|금병매|열국지|초한지|겐지
        소설|고전\서양고전: 서양고전, 영미고전 :: 셰익스피어|톨스토이|도스토예?프스키|헤밍웨이|일리아스|오디세이아|파우스트|돈키호테|레미제라블
        +소설|판타지\아카데미물: 아카데미물 :: 아카데미
        +소설|판타지\헌터·레이드물: 헌터물, 레이드물, 이능력물 :: 헌터|레이드|각성자|게이트
        +소설|판타지\연예계물: 연예계물 :: 아이돌|연예계|매니저|톱스타|배우
        +소설|판타지\전문가물: 전문가물, 직업물 :: 의사|닥터|변호사|검사|요리사|셰프|작가님|감독님
        +소설|판타지\재벌·경영물: 재벌물, 경영물, 기업물 :: 재벌|회장님|대기업|투자의
        +소설|판타지\영지·전쟁물: 영지물, 전쟁물 :: 영지|영주|공국
        소설|판타지\정통 판타지: 정통판타지, 서사판타지, epic fantasy, high fantasy, epic, sword sorcery :: 드래곤|용의|왕좌|반지의\s*제왕|엘프
        소설|판타지\현대 판타지: 현대판타지, 현판, urban fantasy, contemporary fantasy :: 헌터|각성|재벌|회귀|아이돌
        소설|판타지\퓨전 판타지: 퓨전판타지, 퓨전, 차원이동 :: 이세계|차원|환생|빙의
        소설|판타지\게임 판타지: 게임판타지, 겜판, 가상현실, litrpg, gamelit :: 게임|레벨|랭커|던전|플레이어|온라인
        소설|무협\전통무협: 정통무협, 구무협, 전통무협 :: 김용|고룡|양우생|영웅문|사조|신조|의천도룡|소오강호|천룡팔부|녹정기
        소설|무협\신무협: 신무협, 퓨전무협 :: 회귀|환생|천마|귀환
        소설|무협\선협: 선협, 수선, xianxia, cultivation :: 수선|신선|비승|선협
        +소설|무협\세가·문파물: 문파물, 세가물 :: 세가|화산|무당|소림|당가|남궁|개방|문파|종남|아미
        +소설|무협\마교·사파물: 마교물, 사파물 :: 마교|혈교|사파|마인|마존
        +소설|로맨스\캠퍼스·청춘 로맨스: 캠퍼스 로맨스, 청춘 로맨스, college romance :: 캠퍼스|첫사랑|선배|동창|소꿉친구
        +소설|로맨스\계약·결혼물: 계약연애, 정략결혼, 결혼물 :: 계약\s*(결혼|연애)|정략|이혼|맞선|신혼
        +소설|로맨스\로맨틱 코미디: 로맨틱 코미디, 로코, romantic comedy :: 로맨틱\s*코미디|로코
        소설|로맨스\현대 로맨스: 현대로맨스, 현로, contemporary romance, 할리퀸 :: 사내|비서|본부장|대표님|재벌
        소설|로맨스\역사 로맨스: 역사로맨스, 시대로맨스, historical romance, regency romance :: 세자|궁녀|왕세자|후궁|사극
        소설|로맨스\BL·GL: bl, bl소설, gl, gl소설, 백합, 퀴어로맨스 :: (?<![a-z])(bl|gl)(?![a-z])
        +소설|로맨스판타지\육아물: 육아물 :: 육아|아기|막내딸|아빠
        +소설|로맨스판타지\계약·시한부물: 시한부물 :: 계약\s*(결혼|연애)|시한부|정략
        소설|로맨스판타지\빙의·회귀: 빙의물, 회귀물 :: 빙의|회귀|환생|악녀|악역|엑스트라
        소설|로맨스판타지\궁중·귀족: 궁중로맨스, 귀족물 :: 황제|황후|황녀|공작|공녀|대공|왕비|영애
        +소설|추리·스릴러\경찰·하드보일드: 하드보일드, 경찰소설, police procedural, hard boiled :: 형사|경찰|하드보일드|강력반
        +소설|추리·스릴러\법정·의학 스릴러: 법정스릴러, 의학스릴러, legal thriller, medical thriller :: 법정|변호사|검사|배심
        +소설|추리·스릴러\사회파·일상 미스터리: 사회파 미스터리, 사회파 추리, 일상 미스터리 :: 사회파|일상\s*미스터리
        +소설|추리·스릴러\심리 스릴러: 심리스릴러, psychological thriller :: 심리\s*스릴러
        소설|추리·스릴러\본격추리: 본격추리, 탐정소설, detective, mystery detective, cozy mystery :: 탐정|홈즈|포와로|밀실|살인사건|코난\s*도일|애거서|엘러리\s*퀸|김전일
        소설|추리·스릴러\범죄·스릴러: 범죄소설, 스릴러, crime, crime fiction, thriller, thrillers, suspense, thrillers suspense :: 스릴러|연쇄|범죄|살인자
        소설|추리·스릴러\첩보·스파이: 첩보소설, 스파이소설, espionage, spy stories :: 스파이|첩보|(?<![a-z])cia(?![a-z])|간첩
        +소설|SF\시간여행: 시간여행, time travel :: 시간\s*여행|타임\s*(머신|슬립|루프)|time\s*travel
        +소설|SF\외계·퍼스트콘택트: 외계인, first contact, alien contact :: 외계|화성|삼체|alien
        +소설|SF\하드 SF: 하드 sf, hard science fiction
        소설|SF\스페이스오페라: 스페이스오페라, space opera :: 은하|우주\s*함대|스타워즈|함대
        소설|SF\디스토피아: 디스토피아, 포스트아포칼립스, dystopian, dystopia, post apocalyptic, apocalyptic :: 멸망|아포칼립스|좀비|1984|멋진\s*신세계
        소설|SF\사이버펑크: 사이버펑크, cyberpunk :: 안드로이드|사이버|로봇
        +소설|공포\좀비·크리처: 좀비, zombies, monsters :: 좀비|괴물|크리처|zombie
        +소설|공포\코즈믹 호러: 코즈믹 호러, cosmic horror :: 러브크래프트|크툴루|코스믹|코즈믹
        소설|공포\괴담: 괴담, ghost, ghost stories :: 괴담|귀신|무서운\s*이야기
        소설|공포\오컬트: 오컬트, occult, occult supernatural :: 퇴마|악마|저주|흡혈귀|드라큘라|뱀파이어
        +소설|역사소설\전쟁·영웅소설: 전쟁소설, 군담소설, war fiction :: 전쟁|전투|장군|이순신|영웅
        소설|역사소설\대하소설: 대하소설 :: 대하|토지|태백산맥|장길산|객주|아리랑
        소설|역사소설\대체역사: 대체역사, 대역, alternative history, alternate history :: 대체\s*역사|조선에서|되었다|회귀
        +소설|역사소설\궁중·인물소설: 궁중소설, 역사인물소설 :: 왕비|황후|황제|왕조|대왕|공주
        +소설|라이트노벨\러브코미디: 러브코미디, 러브코메디 :: 러브\s*코미디|그녀|여친|히로인|여동생
        소설|라이트노벨\이세계물: 이세계물 :: 이세계|전생|용사|마왕|소환
        소설|라이트노벨\학원물: 학원물 :: 학원|학교|고교|동아리|청춘
        +소설|라이트노벨\배틀·이능력물: 이능력, 배틀물 :: 마술|마법|이능|검사|전기
        +소설|스포츠소설: 스포츠소설, 스포츠물, sports fiction, baseball fiction :: 스포츠\s*소설|홈런|마운드|강속구|그라운드|스트라이커
        +소설|스포츠소설\야구소설: 야구소설 :: 야구|투수|타자|홈런|마운드|메이저리그|강속구
        +소설|스포츠소설\축구소설: 축구소설 :: 축구|스트라이커|미드필더|프리미어리그|월드컵
        +소설|스포츠소설\기타 스포츠소설: 농구소설, 격투기소설, 골프소설 :: 농구|골프|테니스|복싱|격투|배구
        +소설|모험·밀리터리: 모험소설, 밀리터리, 밀리터리소설, war military, sea stories, westerns
        +소설|모험·밀리터리\모험소설: 모험소설, 해양소설, sea stories, westerns :: 모험|탐험|보물|해적
        +소설|모험·밀리터리\밀리터리: 밀리터리, 밀리터리소설, war military :: 특수부대|잠수함|함대|전차|전투기
        +에세이·시|에세이\독서·글쓰기 에세이: 독서에세이, 글쓰기 에세이 :: 책방|서점|독서|책\s*읽|글쓰기|도서관
        +에세이·시|에세이\직업·일 에세이: 직업에세이 :: 의사|간호사|교사|기자|편집자|소방관|경찰관|변호사|승무원|퇴사|출근|직장
        +에세이·시|에세이\음식 에세이: 음식에세이, 요리에세이 :: 음식|밥상|식탁|커피|부엌
        +에세이·시|에세이\자연·반려 에세이: 자연에세이, 반려동물 에세이 :: 숲|정원|텃밭|고양이|강아지|바다|산책|나무
        +에세이·시|에세이\가족·사랑 에세이: 가족에세이, 사랑에세이 :: 엄마|아빠|아버지|어머니|사랑|이별|결혼|아이
        +에세이·시|에세이\위로·공감 에세이: 감성에세이, 힐링에세이 :: 위로|괜찮|마음|행복|하루
        에세이·시|에세이\한국에세이: 한국에세이, 한국수필
        에세이·시|에세이\외국에세이: 외국에세이, 해외에세이, 영미에세이, 일본에세이
        +에세이·시|시\시조·한시: 시조, 한시, 고전시가 :: 시조|한시|당시|향가
        에세이·시|시\한국시: 한국시, 한국현대시 :: 윤동주|김소월|백석|한용운|정지용|김수영
        에세이·시|시\외국시: 외국시, 영미시, american poetry, english poetry :: 릴케|보들레르|네루다|휘트먼
        에세이·시|희곡\희곡집: 희곡집, plays :: 희곡집|희곡선|햄릿|맥베스|리어왕|오셀로
        에세이·시|희곡\시나리오: 시나리오, 대본, screenplays, film scripts :: 시나리오|대본|각본
        +에세이·시|희곡\오페라·뮤지컬 대본: 오페라 대본, 뮤지컬 대본, libretto :: 오페라|뮤지컬|리브레토
        +에세이·시|일기·편지: 일기, 편지, 서간집, letters, diaries, diaries journals :: (?<![가-힣])(일기장?|편지들?|서간집)(?![가-힣])
        +에세이·시|일기·편지\일기: 일기, diaries, diaries journals :: 일기
        +에세이·시|일기·편지\편지·서간: 편지, 서간집, 서한집, letters :: 편지|서간|서한
        +에세이·시|명언·유머: 명언, 잠언집, 유머, 어록, quotations, humor, humour :: 명언|어록|유머집|잠언집
        +에세이·시|명언·유머\명언·잠언: 명언, 잠언집, 어록, quotations :: 명언|잠언|어록|한\s*줄
        +에세이·시|명언·유머\유머·풍자: 유머, 풍자, humor, humour, satire :: 유머|개그|풍자|농담
        +인문|철학\한국철학: 한국철학, 한국사상, 성리학 :: 퇴계|율곡|다산|정약용|성리학|동학|원효
        +인문|철학\현대철학: 현대철학, 포스트모더니즘, postmodernism, existentialism, phenomenology :: 푸코|들뢰즈|데리다|사르트르|하이데거|비트겐슈타인|한나\s*아렌트|현대\s*철학|실존주의|현상학|구조주의
        +인문|철학\정치·사회철학: 정치철학, 사회철학, political philosophy :: 정치\s*철학|사회\s*철학|자유론|사회\s*계약|공리주의|정의론
        +인문|철학\미학·예술철학: 미학, 예술철학, aesthetics :: 미학|예술\s*철학|아름다움
        인문|철학\동양철학: 동양철학, 중국철학, 유학, eastern philosophy, chinese philosophy :: 논어|맹자|공자|노자|장자|도덕경|대학.?중용|주역|순자|한비자
        인문|철학\서양철학: 서양철학, western philosophy :: 니체|칸트|플라톤|소크라테스|아리스토텔레스|헤겔|하이데거|쇼펜하우어|비트겐슈타인|스피노자
        인문|철학\윤리·논리: 윤리학, 논리학, ethics, logic :: 윤리|논리|정의란
        +인문|철학\철학 입문·철학사: 철학사, 철학입문, 교양철학, philosophy history :: 철학사|철학\s*(입문|이야기|수업|카페|산책|콘서트)
        +인문|심리\발달·아동심리: 발달심리, 발달심리학, 아동심리, 아동심리학, developmental psychology, child psychology :: 발달\s*심리|아동\s*심리|아이의\s*(마음|심리)|애착|사춘기
        +인문|심리\사회심리·행동: 사회심리, 사회심리학, 행동심리, social psychology :: 사회\s*심리|군중|행동\s*심리|편향|넛지
        +인문|심리\성격·유형: 성격심리, 성격심리학, mbti :: mbti|에니어그램|성격|내향|외향|기질
        +인문|심리\범죄심리: 범죄심리, 범죄심리학, forensic psychology :: 범죄\s*심리|프로파일|사이코패스|소시오패스
        +인문|심리\인지·학습심리: 인지심리, 인지심리학, 학습심리, cognitive psychology :: 인지|기억|학습\s*심리|직관
        인문|심리\교양심리: 교양심리, 심리학일반, applied psychology :: 심리\s*(법칙|실험)|설득
        인문|심리\정신분석: 정신분석, psychoanalysis :: 프로이트|(?<![가-힣])융(?![가-힣])|라캉|아들러|무의식|꿈의\s*해석
        인문|심리\상담·치료: 심리치료, 상담심리, psychotherapy, counseling :: 상담|치료|치유|우울|트라우마|불안
        +인문|종교\영성·묵상: 영성, 묵상, 기도, spirituality, prayer, devotional :: 영성|묵상|기도|큐티
        +인문|종교\유교·도교·무속: 유교, 도교, 무속, 샤머니즘, taoism, confucianism, shamanism :: 유교|도교|무속|무당|샤머니즘
        +인문|종교\종교학·종교사: 종교학, 종교사, 종교철학, religious studies :: 종교학|종교사|종교의|신은|무신론
        인문|종교\기독교: 기독교, 개신교, 성경, 신학, christianity, bibles, theology, christian life :: 성경|예수|하나님|기독교|목사|교회|복음
        인문|종교\천주교: 천주교, 가톨릭, catholic, catholicism :: 천주교|가톨릭|교황|미사|성인전
        인문|종교\불교: 불교, buddhism, zen :: 불교|부처|붓다|스님|반야심경|금강경|법구경|화두
        인문|종교\세계종교: 이슬람, 힌두교, 비교종교, islam, hinduism, comparative religion :: 이슬람|코란|꾸란|힌두|세계\s*종교|신화
        +인문|언어·문학\국어·맞춤법: 국어문법, 맞춤법, 우리말 :: 맞춤법|띄어쓰기|우리말|국어\s*문법|표준어|사투리
        +인문|언어·문학\번역·통역: 번역, 통역, translating interpreting :: 번역|통역
        +인문|언어·문학\독서·서평: 독서, 서평, books reading :: 독서|서평|책\s*읽기|고전\s*읽기
        인문|언어·문학\언어학: 언어학, 국어학, linguistics :: 언어학|국어학|한글|어원|맞춤법
        인문|언어·문학\문학비평: 문학이론, 문학비평, literary criticism :: 비평|평론|문학론|문학사
        인문|언어·문학\글쓰기: 글쓰기, 작문, 창작, writing, creative writing :: 글쓰기|작문|문장|쓰는\s*법
        +인문|언어·문학\고전문학·한문학: 고전문학연구, 한문학 :: 한문학|고전\s*문학|구비\s*문학
        +인문|교양인문: 인문교양, 교양인문, 교양인문학, 인문학 일반 :: 인문학
        +인문|교양인문\인문학 입문: 인문교양, 교양인문학, 인문학 일반 :: 인문학
        +인문|교양인문\고전 해설: 고전해설 :: 고전
        +인문|교양인문\지식·상식: 상식, 일반상식, 교양상식, trivia :: 상식|지식|잡학|지적\s*대화
        +인문|신화·민속: 신화, 민속, 민속학, mythology, folklore, folklore mythology :: 신화(?!\s*창조)|민속|설화
        +인문|신화·민속\그리스·로마 신화: 그리스로마신화, greek mythology, greek roman :: 그리스|로마|제우스|올림포스|헤라클레스
        +인문|신화·민속\동양·세계신화: 신화, 북유럽신화, 한국신화, mythology :: 신화|북유럽|토르|오딘|길가메시|산해경
        +인문|신화·민속\민속·전설: 민속, 민속학, 전설, 설화, folklore :: 민속|전설|설화|민담|요괴|도깨비
        +인문|문화·인류학: 문화인류학, 인류학, 문화연구, 고고인류학, anthropology, cultural anthropology, popular culture :: 인류학|문화\s*(연구|이론)
        +인문|문화·인류학\인류학: 인류학, 문화인류학, anthropology, cultural anthropology :: 인류|슬픈\s*열대|원시|부족
        +인문|문화·인류학\문화·대중문화 연구: 문화연구, 문화이론, 대중문화론, popular culture, cultural studies :: 문화|대중|팬덤|k\s*-?\s*pop|한류
        +인문|출판·도서관: 문헌정보학, 도서관학, 출판, 편집, library information science, publishing :: 도서관학|문헌\s*정보|서지학
        +인문|출판·도서관\출판·편집: 출판, 편집, 서점, publishing :: 출판|편집|책\s*만들|서점
        +인문|출판·도서관\도서관·기록: 문헌정보학, 도서관학, 기록학, library information science, library science :: 도서관|사서|문헌\s*정보|기록|서지
        +역사|한국사\독립운동사: 독립운동사, 독립운동 :: 독립\s*운동|독립군|의열단|안중근|윤봉길|유관순|임시\s*정부|백범|김구|신흥무관
        +역사|한국사\한국전쟁·분단사: 한국전쟁, 분단사, korean war :: 한국\s*전쟁|6\.25|분단|휴전
        +역사|한국사\생활·문화사: 한국문화사, 생활사, 풍속사 :: 풍속|생활사|문화사|음식사|복식|기생|노비
        +역사|한국사\한국사 통사: 한국통사 :: 통사|한\s*권으로|한국사\s*(편지|이야기|콘서트)
        역사|한국사\고대·고려사: 고려사, 한국고대사, 삼국시대 :: 고조선|고구려|백제|신라|가야|발해|고려|삼국사기|삼국유사
        역사|한국사\조선사: 조선사, 조선시대 :: 조선|난중일기|이순신|세종|정조|임진왜란|징비록
        역사|한국사\근현대사: 한국근현대사, 근현대사 :: 대한제국|독립운동|일제|강점기|광복|한국전쟁|6\.25|근현대|백범|현대사
        +역사|동양사\인도·동남아사: 인도사, 동남아시아사, 베트남사, southeast asia, india south asia :: 인도|동남아|베트남|태국|미얀마|인도네시아
        +역사|동양사\중앙아시아·몽골사: 몽골사, 중앙아시아사, 유목민사, central asia :: 몽골|칭기즈|실크\s*로드|유목|흉노|돌궐
        역사|동양사\중국사: 중국사, chinese history :: 중국|사기|한나라|당나라|명나라|청나라|삼국시대
        역사|동양사\일본사: 일본사, japanese history :: 일본|막부|메이지|에도
        +역사|서양사\세계대전·현대사: 세계대전사, 세계대전, world war ii, world war i, holocaust, modern 20th century :: 세계\s*대전|나치|히틀러|홀로코스트|냉전|스탈린
        +역사|서양사\중세·르네상스사: 중세사, 르네상스사, 서양중세사, medieval, renaissance :: 중세|십자군|르네상스|메디치|비잔틴
        +역사|서양사\혁명·근대사: 프랑스혁명, 산업혁명, 서양근대사 :: 혁명|나폴레옹|제국주의|대항해
        +역사|서양사\러시아·동유럽사: 러시아사, 동유럽사, russian history, eastern europe :: 러시아|소련|로마노프|폴란드|발칸|우크라이나
        역사|서양사\고대 그리스·로마: 로마사, 그리스사, ancient rome, ancient greece, ancient history :: 로마|그리스|카이사르|스파르타|아테네
        역사|서양사\유럽사: 유럽사, european history :: 유럽|중세|십자군|르네상스|프랑스|영국|독일|러시아
        역사|서양사\미국사: 미국사, american history :: 미국|남북전쟁|링컨|아메리카
        +역사|인물·전기\정치가·군인: 정치인 전기, 군인 전기, presidents heads of state :: 대통령|총리|장군|제독|이순신|처칠|링컨|나폴레옹|만델라|간디
        +역사|인물·전기\기업가: 기업인 전기, 기업가 전기 :: 잡스|머스크|정주영|이병철|이건희|베이조스|빌\s*게이츠|버핏|창업자|회장
        +역사|인물·전기\과학자·발명가: 과학자 전기 :: 아인슈타인|퀴리|뉴턴|다윈|에디슨|테슬라|튜링|파인만|오펜하이머|장영실
        +역사|인물·전기\예술가·작가: 예술가 전기, 작가 전기, artists architects photographers :: 고흐|피카소|베토벤|모차르트|미켈란젤로|다빈치|화가|작가|이중섭|헤밍웨이
        역사|인물·전기\평전: 평전, 전기문, biography, biographies :: 평전
        역사|인물·전기\자서전·회고록: 자서전, 회고록, autobiography, memoir, memoirs, personal memoirs :: 자서전|회고록|나의\s*(삶|인생|이야기)|일지
        +역사|세계사: 세계사, 전쟁사, 문명사, world history, military history :: 세계사|전쟁사|문명사|인류의\s*역사
        +역사|세계사\전쟁사: 전쟁사, 군사사, military history, wars conflicts :: 전쟁|전투|무기|군사
        +역사|세계사\문명·문화사: 문명사, 문화사, civilization, social history :: 문명|문화|총.?\s*균|미시사|음식|향신료|전염병
        +역사|세계사\세계사 통사: 세계통사, world history :: 세계사|인류|한\s*권|연표
        +역사|기타 지역사: 중동사, 이슬람사, 아프리카사, 중남미사, middle eastern history, african history, latin american history :: 중동의\s*역사|이슬람의\s*역사|아프리카의\s*역사
        +역사|기타 지역사\중동·이슬람사: 중동사, 이슬람사, 이스라엘사, 터키사, middle east, middle eastern history :: 중동|이슬람|오스만|페르시아|이스라엘|팔레스타인|아랍|튀르크|이집트
        +역사|기타 지역사\아프리카사: 아프리카사, african history :: 아프리카
        +역사|기타 지역사\중남미·오세아니아사: 중남미사, 라틴아메리카사, 호주사, latin american history, latin america :: 중남미|라틴|잉카|마야|아즈텍|멕시코|쿠바|호주|브라질
        +역사|역사학·고고학: 역사학, 고고학, 문화유산, 문화재, 답사기, archaeology, historiography :: 역사학|고고학|문화\s*유산|답사기|문화재
        +역사|역사학·고고학\역사이론: 역사학, 역사이론, 사학사, historiography :: 역사란|역사학|사관
        +역사|역사학·고고학\고고학: 고고학, archaeology :: 고고|유물|발굴|피라미드
        +역사|역사학·고고학\문화유산·답사: 문화유산, 문화재, 답사기, 역사기행 :: 유산|답사|문화재|박물관|궁궐|사찰|기행
        +사회|정치\북한·통일: 북한, 통일, 북한학 :: 북한|통일|평양|김정은|탈북|남북
        +사회|정치\선거·정당: 선거, 정당, elections, political parties, political process :: 선거|정당|투표|여론\s*조사|캠페인
        +사회|정치\정치사상·이념: 정치사상, 이데올로기, political ideologies :: 군주론|국가론|보수|진보|이념|자유주의|사회주의|공산|파시즘|포퓰리즘|아나키
        +사회|정치\한국정치: 한국정치 :: 한국\s*정치|대통령|국회|청와대|탄핵
        사회|정치\정치학: 정치학, political science :: 정치학|민주주의|선거|군주론|국가론
        사회|정치\외교·국제: 외교, 정치외교, international relations, geopolitics :: 외교|국제|지정학|북한|통일
        +사회|법\상법·기업법: 상법, 회사법, 기업법, commercial law, corporate law :: 상법|회사법|공정\s*거래|기업\s*법
        +사회|법\노동법·세법: 노동법, 세법, labor employment law, tax law :: 노동법|근로\s*기준|세법|조세법
        +사회|법\지식재산·IT법: 지식재산권법, 저작권, 특허, intellectual property :: 저작권|특허|지식\s*재산|상표|개인\s*정보
        +사회|법\생활법률: 생활법률, 법률상식 :: 생활\s*법률|법률\s*상식|내용\s*증명|상속|이혼\s*소송|전세
        사회|법\헌법·행정법: 헌법, 행정법, constitutional law :: 헌법|행정법
        사회|법\민법·형법: 민법, 형법, civil law, criminal law :: 민법|형법|상법|소송
        +사회|법\법학 입문·판례: 법학개론, 법철학, 판례, jurisprudence :: 법학\s*(개론|입문)|판례|판사|재판|법의
        +사회|사회문제\인권·차별: 인권, 차별, 소수자, human rights, discrimination race relations :: 인권|차별|혐오|장애인|난민|소수자|이주
        +사회|사회문제\세대·인구: 저출산, 고령화, 세대론, demography :: 저출산|출산율|고령화|초고령|인구|세대|mz|청년
        +사회|사회문제\범죄·안전: 범죄학, 재난안전, true crime, criminology :: 범죄|마약|재난|참사|사기|세월호
        +사회|사회문제\도시·주거: 도시문제, 주거문제, urban, sociology urban :: 도시|주거|지방\s*소멸|젠트리피케이션|아파트
        사회|사회문제\여성·젠더: 여성학, 페미니즘, feminism, gender studies, women's studies :: 여성|페미니즘|젠더|성평등
        사회|사회문제\환경·기후: 환경문제, 기후변화, climate change, environmentalism :: 환경|기후|탄소|생태
        사회|사회문제\노동·복지: 노동, 복지, 사회복지, social work :: 노동|복지|빈곤|불평등
        +사회|교육\유아·특수교육: 유아교육, 특수교육, preschool kindergarten, special education, early childhood :: 유아\s*교육|특수\s*교육|유치원|어린이집|보육
        +사회|교육\진로·입시: 진로, 입시, 진학, college entrance :: 진로|입시|진학|학종|자소서|대입
        +사회|교육\교육정책·대안교육: 교육정책, 대안교육, 교육개혁, educational policy reform :: 교육\s*(정책|개혁|혁명)|대안\s*(학교|교육)|혁신\s*학교|홈스쿨
        사회|교육\교육학: 교육학, 교육이론, educational theory :: 교육학|교육과정
        사회|교육\교수법: 교수법, 수업, teaching, teaching methods :: 교수법|수업|교사|교실
        +사회|사회학: 사회학, 사회이론, sociology, social theory :: 사회학
        +사회|사회학\사회이론: 사회학, 사회이론, sociology, social theory :: 베버|뒤르켐|부르디외|마르크스|이론
        +사회|사회학\사회조사·통계: 사회조사방법론, 연구방법론 :: 조사\s*방법|연구\s*방법|통계|질적\s*연구
        +사회|사회학\현대사회 비평: 사회비평, 문명비평 :: 피로사회|위험\s*사회|비평|자본주의|소비\s*사회
        +사회|언론·미디어: 언론, 저널리즘, 미디어, 신문방송, journalism, media studies :: 저널리즘|미디어\s*(이론|연구|비평)|언론학
        +사회|언론·미디어\언론·저널리즘: 언론, 저널리즘, 신문방송, journalism :: 언론|저널리즘|기자|신문|뉴스|보도
        +사회|언론·미디어\미디어·콘텐츠: 미디어, 콘텐츠산업, media studies :: 미디어|콘텐츠|유튜브|방송|플랫폼|ott
        +사회|행정·정책: 행정학, 행정, 정책학, 경찰행정, public policy, public administration :: 행정학|정책학
        +사회|행정·정책\행정학: 행정학, 행정, public administration, public affairs administration :: 행정|관료|공공
        +사회|행정·정책\정책·지방자치: 정책학, 지방자치, public policy :: 정책|지방|자치|예산
        +사회|국방·군사: 국방, 군사, 군사학, 안보, military science, national security :: 군사학|국방|안보
        +사회|국방·군사\군사전략·안보: 국방, 군사학, 안보, 군사전략, military science, national security :: 손자병법|전략|안보|국방|전술|정보기관
        +사회|국방·군사\무기·장비: 무기, weapons :: 무기|전차|전투기|군함|총기|미사일|핵무기
        +경제·경영|경제\경제사·경제사상: 경제사, 경제사상, economic history :: 경제사|경제학자|자본주의|대공황|국부론|자본론
        +경제·경영|경제\행동경제학: 행동경제학, behavioral economics :: 행동\s*경제|넛지|비합리
        +경제·경영|경제\한국경제: 한국경제 :: 한국\s*경제|한국의\s*경제|한국\s*자본주의
        +경제·경영|경제\경제상식: 경제상식, 교양경제 :: 경제\s*(상식|기사|신문|지식|교실|공부|수업|읽)|처음\s*경제
        경제·경영|경제\경제이론: 경제학, 경제이론, economics, economic theory :: 경제학|국부론|자본론|미시|거시
        경제·경영|경제\세계경제: 세계경제, 국제경제, international economics :: 세계\s*경제|글로벌|금융\s*위기|환율|달러
        +경제·경영|경영\프로젝트·품질관리: 프로젝트관리, 품질관리, project management, quality control :: 프로젝트\s*관리|품질|식스\s*시그마|애자일|pmp
        +경제·경영|경영\생산·물류: 생산관리, 물류, 유통, scm, operations management, production operations management :: 생산\s*관리|물류|유통|공급망|scm|재고
        +경제·경영|경영\혁신·디지털 전환: 혁신, 디지털전환, 신사업, innovation :: 혁신|디지털\s*(전환|트랜스포메이션)|파괴적|디자인\s*씽킹|신사업
        +경제·경영|경영\기업사례·경영자: 기업사례, 경영자, corporate business history, case studies :: 구글|애플|아마존|삼성|넷플릭스|테슬라|토요타|스타벅스|경영자|ceo
        경제·경영|경영\경영전략: 경영전략, 경영학, strategic planning :: 전략|경영학|혁신
        경제·경영|경영\리더십: 리더십, leadership :: 리더|팀장|조직
        경제·경영|경영\창업: 창업, 스타트업, entrepreneurship, startups, small business :: 창업|스타트업|사업|린\s*스타트업
        경제·경영|경영\회계·재무: 회계, 재무, 세무, accounting, corporate finance :: 회계|재무|세무|세금|원가
        +경제·경영|투자\가상자산: 가상자산, 암호화폐, 비트코인, cryptocurrency, bitcoin :: 비트코인|이더리움|암호\s*화폐|가상\s*(자산|화폐)|코인|nft
        +경제·경영|투자\선물·옵션·채권: 파생상품, 선물옵션, 채권, bonds :: 선물|옵션|파생|채권
        +경제·경영|투자\ETF·해외주식: etf, 해외주식, 미국주식, mutual funds :: etf|미국\s*(주식|배당)|해외\s*주식|인덱스|s&p|나스닥
        +경제·경영|투자\차트·단기매매: 기술적분석, 단타, 차트, day trading, technical analysis :: 차트|기술적\s*분석|단타|스캘핑|매매|데이\s*트레이딩|스윙
        +경제·경영|투자\가치투자·기업분석: 가치투자, 기업분석, value investing :: 가치\s*투자|기업\s*분석|버핏|그레이엄|피터\s*린치|재무제표
        +경제·경영|투자\부동산 경매: 경매, 부동산경매, 공매 :: 경매|공매
        +경제·경영|투자\은퇴·연금: 연금, 은퇴설계, retirement planning :: 연금|은퇴|노후|irp
        경제·경영|투자\주식·펀드: 주식, 펀드, stocks, stock market :: 주식|펀드|etf|차트|배당|가치\s*투자|선물|옵션
        경제·경영|투자\부동산: 부동산, real estate :: 부동산|경매|아파트|갭\s*투자|토지
        경제·경영|투자\재테크: 재테크, 자산관리, personal finance :: 재테크|부자|월급|저축|연금|가계부
        +경제·경영|마케팅\디지털·SNS 마케팅: 디지털마케팅, sns 마케팅, 온라인마케팅, internet marketing, web marketing, social media :: 디지털|sns|온라인|블로그|유튜브|인스타|검색\s*광고|퍼포먼스|그로스
        +경제·경영|마케팅\소비자·시장조사: 소비자행동, 시장조사, consumer behavior, market research :: 소비자|시장\s*조사|고객\s*경험|소비\s*심리
        +경제·경영|마케팅\카피·콘텐츠: 카피라이팅, 콘텐츠마케팅, copywriting :: 카피|콘텐츠|스토리텔링|한\s*줄
        경제·경영|마케팅\브랜드·광고: 브랜드, 광고, 브랜딩, advertising, branding :: 브랜드|브랜딩|광고|카피
        경제·경영|마케팅\영업·세일즈: 영업, 세일즈, sales selling, sales :: 영업|세일즈|판매|고객
        +경제·경영|금융·화폐: 금융, 화폐, 은행, 보험, 금융공학, banks banking, money monetary policy, insurance :: 금융\s*(공학|시장|이론)|화폐|보험
        +경제·경영|금융·화폐\은행·금융시장: 금융, 은행, 금융시장, 금융공학, banks banking, financial engineering :: 은행|금융|월가|헤지\s*펀드
        +경제·경영|금융·화폐\화폐·통화정책: 화폐, 통화정책, money monetary policy :: 화폐|통화|금리|인플레이션|연준|돈의\s*역사
        +경제·경영|금융·화폐\보험: 보험, insurance :: 보험
        +경제·경영|무역·산업: 무역, 통상, 산업분석, exports imports, industries, international business :: 무역|통상
        +경제·경영|무역·산업\무역·통상: 무역, 통상, exports imports, international business, international trade :: 무역|통상|수출|수입|관세|fta
        +경제·경영|무역·산업\산업·기술 동향: 산업분석, industries :: 산업|반도체|배터리|바이오|자동차|에너지
        +경제·경영|인사·조직: 인사관리, 인적자원관리, 노무, human resources, organizational behavior, organizational development :: 인사\s*관리|조직\s*(문화|행동|관리)|채용
        +경제·경영|인사·조직\인사·노무: 인사관리, 노무, 인적자원관리, human resources, human resources personnel management :: 인사|노무|채용|평가|급여|okr
        +경제·경영|인사·조직\조직문화·팀워크: 조직문화, 조직행동, organizational behavior, organizational development :: 조직|팀|문화|협업
        +경제·경영|트렌드·미래전망: 트렌드, 경제전망, 미래예측, 미래학, forecasting, future studies :: 트렌드\s*(코리아|20\d\d)?|경제\s*전망|미래\s*(예측|전망|보고서)|대전망
        +경제·경영|트렌드·미래전망\소비 트렌드: 트렌드 :: 트렌드|소비|라이프
        +경제·경영|트렌드·미래전망\경제전망·미래예측: 경제전망, 미래예측, 미래학, forecasting, future studies :: 전망|미래|예측|20[2-9]\d
        +자기계발|성공·습관\집중·몰입: 집중력, 몰입, concentration :: 집중|몰입|딥\s*워크|도파민
        +자기계발|성공·습관\목표·실행: 목표달성, 실행력, goal setting :: 목표|실행|끈기|그릿|계획|미루
        +자기계발|성공·습관\정리·미니멀리즘: 미니멀리즘, 정리정돈, minimalism :: 미니멀|정리|단순하게|버리
        자기계발|성공·습관\성공학: 성공학, 처세, personal success, motivational :: 성공|부의|꿈|목표
        자기계발|성공·습관\시간관리·습관: 시간관리, 습관, habits, time management :: 습관|시간|아침|미라클|루틴|집중
        +자기계발|인간관계\직장 인간관계: 직장 인간관계 :: 직장|상사|동료|후배|회사
        +자기계발|인간관계\연애·결혼: 연애, 연애심리, 결혼, love romance, dating, marriage :: 연애|결혼|남자|여자|이별|부부
        +자기계발|인간관계\감정조절: 감정조절, 분노조절, anger management :: 감정|분노|화를|화내|상처
        자기계발|인간관계\대화·화술: 대화법, 화술, communication :: 대화|말하기|말투|화술|스피치
        자기계발|인간관계\협상·설득: 협상, 설득, negotiation, negotiating :: 협상|설득|거절
        +자기계발|업무능력\문제해결·사고법: 문제해결, 논리적사고, 생각정리, 창의력, problem solving, creative ability, critical thinking, decision making problem solving :: 문제\s*해결|로지컬|논리적|생각\s*정리|사고(법|력)|창의|아이디어|맥킨지|의사\s*결정
        +자기계발|업무능력\생산성 도구: 노션, 생산성, 업무자동화, 제텔카스텐 :: 노션|에버노트|옵시디언|메모|제텔카스텐|자동화|다이어리
        자기계발|업무능력\기획·보고서: 기획, 보고서, 문서작성 :: 기획|보고서|문서|엑셀
        자기계발|업무능력\프레젠테이션: 프레젠테이션, 발표, presentations :: 프레젠테이션|발표|파워포인트|(?<![a-z])ppt
        +자기계발|업무능력\회의·보고·소통: 회의, 비즈니스 커뮤니케이션, business communication :: 회의|보고|소통|이메일|피드백
        +자기계발|마음가짐·동기부여: 동기부여, 마인드셋, 자존감, 긍정, 감사, motivational inspirational, self esteem :: 자존감|마인드\s*셋|긍정의|동기\s*부여|회복\s*탄력
        +자기계발|마음가짐·동기부여\자존감·자기이해: 자존감, 자기이해, self esteem :: 자존감|나를|나답|자신감|열등감
        +자기계발|마음가짐·동기부여\긍정·감사: 긍정, 감사, happiness :: 긍정|감사|행복|웃음
        +자기계발|마음가짐·동기부여\마인드셋·동기부여: 마인드셋, 동기부여, motivational inspirational, inspiration personal growth :: 마인드|동기|열정|용기|회복|멘탈
        +자기계발|학습·독서법: 공부법, 독서법, 기억술, 학습법, study skills, memory improvement, speed reading :: 공부법|독서법|학습법|기억력|속독|암기법
        +자기계발|학습·독서법\공부법: 공부법, 학습법, study skills :: 공부|학습|시험|합격
        +자기계발|학습·독서법\독서법: 독서법, 속독, speed reading :: 독서|속독|읽기|책을
        +자기계발|학습·독서법\기억력·두뇌: 기억술, 두뇌개발, memory improvement :: 기억|두뇌|암기|아이큐
        +자기계발|커리어·취업: 취업, 면접, 이직, 커리어, careers, job hunting, resumes, interviewing :: 취업|면접|이직|커리어|자기소개서
        +자기계발|커리어·취업\취업·면접: 취업, 면접, 자기소개서, job hunting, resumes, interviewing :: 취업|면접|자기소개서|스펙|인턴
        +자기계발|커리어·취업\이직·커리어: 이직, 커리어, 직업, careers :: 이직|커리어|퇴사|직업|프리랜서|부업|n잡
        +자기계발|커리어·취업\은퇴·인생이모작: 은퇴, 인생이모작, retirement :: 은퇴|퇴직|이모작|오십|노후
        +과학|수학\수학 교양: 수학교양, 수학사, mathematics history philosophy :: 수학자|수학의\s*(역사|쓸모|즐거움)|수학\s*(이야기|콘서트|귀신)|재미있는
        +과학|수학\선형대수: 선형대수학, linear algebra, algebra linear :: 선형\s*대수|행렬|벡터|linear\s*algebra
        +과학|수학\이산·정수론: 이산수학, 정수론, 수리논리, number theory, discrete mathematics, combinatorics :: 이산\s*수학|정수론|소수|조합론|집합론|페르마|리만
        +과학|수학\공업·응용수학: 공업수학, 응용수학, 수치해석, applied mathematics, differential equations, numerical analysis :: 공업\s*수학|응용\s*수학|수치\s*해석|미분\s*방정식|게임\s*이론
        과학|수학\대수·해석: 대수학, 해석학, 미적분, algebra, calculus, mathematical analysis :: 대수|미적분|해석학|미분|calculus|algebra
        과학|수학\기하: 기하학, 위상수학, geometry, topology :: 기하|위상|도형
        과학|수학\확률·통계: 통계학, 확률론, statistics, probability, probability statistics :: 확률|통계|statistic|probability
        +과학|물리\입자·핵물리: 입자물리학, 핵물리학, particle physics :: 입자|핵물리|힉스|쿼크|원자|nuclear|particle
        +과학|물리\전자기·광학: 전자기학, 광학, electromagnetism, optics :: 전자기|광학|빛의|파동|레이저
        +과학|물리\열·통계물리: 열역학, 통계역학, thermodynamics, statistical physics :: 열역학|통계\s*(역학|물리)|엔트로피
        +과학|물리\물리 교양: 교양물리, 일반물리학, general physics :: 일반\s*물리|물리(학)?\s*(이야기|강의|수업|산책)|파인만
        과학|물리\역학: 고전역학, mechanics :: 역학|운동\s*법칙
        과학|물리\양자·현대물리: 양자역학, 상대성이론, quantum physics, quantum theory, relativity :: 양자|상대성|끈\s*이론|입자|quantum
        +과학|화학\생화학: 생화학, biochemistry :: 생화학|biochem
        +과학|화학\물리화학: 물리화학, physical theoretical, physical chemistry :: 물리\s*화학|physical\s*chem
        +과학|화학\고분자·재료화학: 고분자화학, 재료화학, polymer chemistry :: 고분자|재료\s*화학|플라스틱|나노
        과학|화학\유기화학: 유기화학, organic chemistry :: 유기\s*화학|organic
        과학|화학\무기·분석화학: 무기화학, 분석화학, inorganic chemistry, analytic chemistry :: 무기|분석\s*화학
        +과학|화학\일반화학·화학 교양: 일반화학, 교양화학, general chemistry :: 일반\s*화학|화학\s*(이야기|교과서|콘서트)|원소|주기율
        +과학|생명과학\분자·세포생물학: 분자생물학, 세포생물학, molecular biology, cell biology :: 분자|세포|단백질|크리스퍼|줄기\s*세포
        +과학|생명과학\미생물·바이러스: 미생물학, 바이러스, microbiology, virology :: 미생물|바이러스|세균|곰팡이|박테리아
        +과학|생명과학\인체·생리: 인체, 인체생리학, human anatomy physiology :: 인체|몸의|심장|호르몬|생리
        +과학|생명과학\생태·환경생물: 생태학, 생물다양성, ecology, ecosystems habitats :: 생태|멸종|서식|다양성
        +과학|생명과학\동물행동·곤충: 동물행동학, 곤충학, 조류학, animals, birds, insects spiders, entomology :: 동물의|곤충|개미|꿀벌|나비|새의|고래|공룡
        과학|생명과학\유전·진화: 유전학, 진화론, evolution, genetics, genetics genomics :: 유전|진화|종의\s*기원|dna|게놈
        과학|생명과학\뇌과학: 뇌과학, 신경과학, neuroscience :: 뇌|신경
        과학|생명과학\동식물: 동물학, 식물학, zoology, botany :: 동물|식물|곤충|새\s*도감|도감|나무
        +과학|생명과학\생물학 입문: 일반생물학, 생물학개론 :: 생물학\s*(개론|입문|이야기)|생명이란|생명의
        +과학|천문·지구과학\우주탐사: 우주탐사, 항공우주, space exploration :: 탐사|로켓|화성|달\s*착륙|nasa|스페이스\s*x|우주인|우주선
        +과학|천문·지구과학\별자리·관측: 별자리, 천체관측, star observation :: 별자리|관측|망원경|별밤|별을
        +과학|천문·지구과학\해양·기상: 해양학, 기상학, oceanography, meteorology climatology, meteorology :: 해양|바다|기상|날씨|태풍|구름
        +과학|천문·지구과학\지질·화석: 지질학, 고생물학, 화석, geology, paleontology, fossils :: 지질|화석|공룡|암석|광물|화산|지진
        과학|천문·지구과학\천문·우주: 천문학, 우주과학, astronomy, cosmology, space science :: 우주|천문|별자리|블랙홀|코스모스|행성|cosmos
        과학|천문·지구과학\지구·환경: 지구과학, earth sciences :: 지구|기상|지질|화산|해양|날씨
        +과학|교양과학: 교양과학, 과학에세이, 과학상식, 과학일반, popular science, essays science :: 과학\s*(콘서트|이야기|상식|에세이|수업|카페)|이기적\s*유전자
        +과학|교양과학\과학 에세이: 과학에세이 :: 에세이|산책|콘서트|카페|이야기
        +과학|교양과학\과학 상식: 과학상식, 교양과학, popular science :: 상식|궁금|왜|질문|교과서
        +과학|교양과학\융합·미래과학: 융합과학, 미래과학 :: 미래|융합|기술|인공지능
        +과학|과학사·과학철학: 과학사, 과학철학, philosophy social aspects, history of science :: 과학사|과학\s*(철학|혁명의\s*구조)
        +과학|과학사·과학철학\과학사: 과학사, history of science :: 과학사|역사|과학자
        +과학|과학사·과학철학\과학철학: 과학철학, philosophy social aspects :: 철학|혁명의\s*구조|토머스\s*쿤|포퍼|반증
        +IT|프로그래밍\코딩테스트: 코딩테스트, 기술면접 :: 코딩\s*(테스트|인터뷰)|기술\s*면접|백준|leetcode
        +IT|프로그래밍\클린코드·설계: 소프트웨어 설계, 디자인패턴, 객체지향, 리팩터링, object oriented, design patterns :: 클린|리팩(터|토)링|디자인\s*패턴|아키텍처|객체\s*지향|도메인\s*주도|refactoring|clean\s*code|tdd
        +IT|프로그래밍\프론트엔드: 프론트엔드, 리액트, 타입스크립트, typescript, react :: 프론트\s*엔드|리액트|타입스크립트|뷰\s*js|(?<![a-z])(typescript|react|vue|next\.?js|svelte|angular)
        +IT|프로그래밍\C#·닷넷: c sharp, 닷넷, microsoft programming :: (?<![a-z])c\s*\#|씨샵|닷넷|\.net|유니티
        +IT|프로그래밍\Go·Rust: go 언어, 고랭, 러스트, golang, rust :: (?<![a-z])(golang|go\s*언어|rust)|러스트|고랭|go\s*프로그래밍
        +IT|프로그래밍\함수형·기타 언어: 함수형, 스칼라, 하스켈, 루비, php, scala, haskell, ruby, perl :: 함수형|스칼라|하스켈|엘릭서|클로저|루비|(?<![a-z])(php|perl|ruby|scala|haskell|lua)(?![a-z])
        IT|프로그래밍\파이썬: 파이썬, python :: 파이썬|python|장고|django
        IT|프로그래밍\자바·코틀린: 자바, 코틀린, java, kotlin :: (?<![가-힣])자바(?!스크립트)|코틀린|스프링|(?<![a-z])java(?![a-z])|kotlin|spring|안드로이드
        IT|프로그래밍\웹개발: 웹개발, 자바스크립트, 웹프로그래밍, javascript, web development, web programming, html, css :: 자바스크립트|타입스크립트|리액트|(?<![a-z])(javascript|typescript|react|vue|html|css|php|node)|웹
        IT|프로그래밍\C·C++: c언어, c programming, c plus plus :: (?<![a-z])c(\+\+|\#|\s*언어|\s*프로그래밍)
        IT|프로그래밍\알고리즘: 알고리즘, 자료구조, algorithms, data structures :: 알고리즘|자료\s*구조|코딩\s*테스트|algorithm
        +IT|프로그래밍\코딩 입문·교육: 코딩입문, 코딩교육, 스크래치, 엔트리 :: 스크래치|엔트리|코딩\s*(입문|기초|교육)|왕초보|처음\s*코딩
        +IT|AI·데이터\생성형 AI·챗GPT: 생성형 ai, 챗gpt, chatgpt, 프롬프트 엔지니어링, generative ai :: 챗\s*gpt|gpt|생성형|프롬프트|llm|미드저니|클로드|제미나이|랭체인
        +IT|AI·데이터\머신러닝·딥러닝: 머신러닝, 딥러닝, 기계학습, machine learning, deep learning, neural networks :: 머신\s*러닝|딥\s*러닝|기계\s*학습|강화\s*학습|텐서플로|파이토치|신경망|(?<![a-z])(machine\s*learning|deep\s*learning|tensorflow|pytorch)
        +IT|AI·데이터\자연어처리·컴퓨터 비전: 자연어처리, 컴퓨터비전, natural language processing, computer vision, computer vision pattern recognition :: 자연어|컴퓨터\s*비전|opencv|트랜스포머|영상\s*처리|(?<![a-z])nlp
        +IT|AI·데이터\데이터 시각화·통계: 데이터시각화, r 프로그래밍, 통계프로그램, data visualization, mathematical statistical software :: 시각화|태블로|파워\s*bi|(?<![a-z])(r|spss|sas)\s*(을|를|로|프로그래밍|통계)|통계
        +IT|AI·데이터\데이터 엔지니어링: 데이터엔지니어링, 하둡, 스파크, data warehousing, hadoop :: 하둡|스파크|카프카|데이터\s*(엔지니어|파이프|웨어|레이크)|kafka|airflow|에어플로
        IT|AI·데이터\인공지능: 인공지능, ai, artificial intelligence, intelligence ai semantics :: 인공지능|머신\s*러닝|딥\s*러닝|gpt|(?<![a-z])(ai|machine\s*learning|deep\s*learning)(?![a-z])|텐서플로|파이토치
        IT|AI·데이터\데이터 분석: 데이터 분석, 빅데이터, 데이터 과학, data science, data analysis, data processing, big data :: 데이터\s*(분석|과학|사이언스)|빅데이터|data\s*(science|analysis)
        IT|AI·데이터\데이터베이스: 데이터베이스, databases, sql :: 데이터베이스|sql|오라클|몽고
        +IT|네트워크·보안\해킹·침투테스트: 해킹, 모의해킹, 리버싱, hacking, penetration testing :: 해킹|해커|침투|리버싱|취약점|버그\s*바운티
        +IT|네트워크·보안\암호·인증: 암호학, 암호기술, cryptography :: 암호|cryptograph
        IT|네트워크·보안\네트워크: 네트워크, networking, network, computer networks :: 네트워크|tcp|라우팅|시스코
        IT|네트워크·보안\정보보안: 보안, 정보보안, security, internet security, cybersecurity :: 보안|해킹|암호|악성\s*코드
        +IT|디자인·그래픽\3D·모션그래픽: 3d 모델링, 모션그래픽, 블렌더, computer animation, 3d graphics :: 3d|블렌더|마야|시네마\s*4d|모션|스케치업|라이노
        +IT|디자인·그래픽\영상편집: 영상편집, 프리미어, 애프터이펙트, digital video :: 프리미어|애프터\s*이펙트|다빈치\s*리졸브|파이널\s*컷|영상\s*편집|캡컷
        +IT|디자인·그래픽\편집·타이포그래피: 편집디자인, 타이포그래피, 인디자인, typography, desktop publishing :: 인디자인|타이포|폰트|글꼴|편집\s*디자인|레이아웃
        IT|디자인·그래픽\그래픽 도구: 그래픽, 컴퓨터그래픽, 그래픽디자인, graphic design, computer graphics :: 포토샵|일러스트레이터|photoshop|illustrator|블렌더|프리미어|3d
        IT|디자인·그래픽\웹·UI 디자인: 웹디자인, ui 디자인, web design, user interfaces :: 피그마|figma|(?<![a-z])(ui|ux)(?![a-z])|웹\s*디자인
        +IT|모바일·게임 개발: 모바일개발, 앱개발, 게임개발, 안드로이드, ios, mobile development, game programming design, mobile devices :: 안드로이드\s*(앱|프로그래밍|스튜디오)|아이폰\s*앱|ios\s*(앱|프로그래밍|개발)|게임\s*(개발|프로그래밍|엔진)|유니티|언리얼|플러터|스위프트
        +IT|모바일·게임 개발\안드로이드·크로스플랫폼: 안드로이드, 플러터, android, flutter :: 안드로이드|플러터|리액트\s*네이티브|flutter|android
        +IT|모바일·게임 개발\iOS·스위프트: ios, 스위프트, swift, apple development :: ios|스위프트|swift|아이폰
        +IT|모바일·게임 개발\게임개발: 게임개발, 유니티, 언리얼, game programming design, unity :: 게임|유니티|언리얼|unity|unreal
        +IT|운영체제·클라우드: 운영체제, 리눅스, 클라우드, 데브옵스, 서버, operating systems, linux, cloud computing, devops, system administration :: 리눅스|운영\s*체제|쿠버네티스|도커|데브옵스|(?<![a-z])(aws|linux|docker|kubernetes|azure|unix)(?![a-z])
        +IT|운영체제·클라우드\리눅스·서버: 리눅스, 유닉스, 서버, linux, unix, system administration :: 리눅스|유닉스|서버|우분투|linux|unix|쉘|셸
        +IT|운영체제·클라우드\클라우드·데브옵스: 클라우드, 데브옵스, 도커, 쿠버네티스, cloud computing, devops :: 클라우드|데브옵스|도커|쿠버네티스|aws|docker|kubernetes|azure|테라폼|sre
        +IT|운영체제·클라우드\윈도우·맥: 윈도우, 맥os, windows, macos, microsoft windows :: 윈도우|맥북|맥\s*os|windows|파워셸
        +IT|컴퓨터공학·이론: 컴퓨터구조, 소프트웨어공학, 전산학, 컴퓨터과학, computer engineering, systems architecture, software engineering :: 컴퓨터\s*(구조|과학|공학)|소프트웨어\s*공학|컴파일러|전산학
        +IT|컴퓨터공학·이론\컴퓨터구조·운영원리: 컴퓨터구조, 컴퓨터공학, computer engineering, systems architecture, computer architecture :: 구조|컴파일러|운영|cpu|논리
        +IT|컴퓨터공학·이론\소프트웨어공학·관리: 소프트웨어공학, software engineering, project management it :: 소프트웨어|애자일|테스트|요구\s*사항|스크럼
        +IT|컴퓨터공학·이론\컴퓨터과학 교양: 컴퓨터과학, computer science history :: 컴퓨터\s*과학|이야기|튜링|개발자
        +IT|오피스·활용: 오피스, 엑셀, 파워포인트, 컴퓨터활용, 스마트폰활용, spreadsheets, desktop applications, microsoft office, excel :: 엑셀|파워포인트|한컴|구글\s*(스프레드|워크)|(?<![a-z])(excel|powerpoint)(?![a-z])
        +IT|오피스·활용\엑셀·스프레드시트: 엑셀, spreadsheets, excel :: 엑셀|excel|스프레드|vba|피벗
        +IT|오피스·활용\문서·프레젠테이션 도구: 파워포인트, 워드프로세서, word processing, presentation software :: 파워포인트|워드|한글|한컴|powerpoint|구글
        +IT|오피스·활용\컴퓨터·스마트폰 활용: 컴퓨터활용, 스마트폰활용, 컴퓨터입문 :: 스마트폰|컴퓨터\s*기초|아이패드|갤럭시|인터넷|블로그|유튜브
        +IT|신기술·블록체인: 블록체인, 사물인터넷, 메타버스, 가상현실, 양자컴퓨팅, blockchain, internet of things, virtual reality :: 블록체인|사물\s*인터넷|메타버스|양자\s*컴퓨(터|팅)|(?<![a-z])(iot|blockchain)(?![a-z])
        +IT|신기술·블록체인\블록체인: 블록체인, blockchain :: 블록체인|이더리움|스마트\s*계약|blockchain
        +IT|신기술·블록체인\사물인터넷·로봇: 사물인터넷, internet of things :: 사물|iot|로봇|아두이노|라즈베리
        +IT|신기술·블록체인\메타버스·VR: 메타버스, 증강현실, virtual reality, augmented reality :: 메타버스|(?<![a-z])(vr|ar)(?![a-z])|가상\s*현실|증강
        +IT|신기술·블록체인\양자컴퓨팅: 양자컴퓨팅, 양자컴퓨터, quantum computing :: 양자|quantum
        +공학·의학|기계\설계·CAD: 기계설계, 캐드, cad cam, cad :: cad|캐드|솔리드웍스|카티아|인벤터|도면
        +공학·의학|기계\로봇·제어: 로봇공학, 자동제어, robotics, automation :: 로봇|제어|메카트로닉스|자동화
        +공학·의학|기계\열·유체: 열전달, 유체역학, hydraulics, fluid mechanics, heat transfer :: 열역학|유체|열전달|냉동|공조|보일러
        +공학·의학|기계\가공·용접: 용접, 기계가공, 금형, welding, machinery :: 용접|금형|선반|cnc|공작|가공
        공학·의학|기계\기계공학: 기계공학, mechanical engineering, mechanical :: 기계|재료|유체|열역학|cad
        공학·의학|기계\자동차: 자동차, automotive :: 자동차|엔진|정비
        +공학·의학|전기·전자\반도체: 반도체, 반도체공학, semiconductors :: 반도체|semiconductor
        +공학·의학|전기·전자\임베디드·아두이노: 임베디드, 아두이노, 마이크로컨트롤러, microprocessors, embedded computer systems :: 아두이노|라즈베리|임베디드|마이크로|arduino|stm32
        +공학·의학|전기·전자\통신·신호처리: 통신공학, 신호처리, telecommunications, signals signal processing, mobile wireless communications :: 통신|신호|안테나|5g|무선
        +공학·의학|전기·전자\자동제어·PLC: plc, 제어공학 :: plc|제어|시퀀스
        공학·의학|전기·전자\전기공학: 전기공학, electrical, electrical engineering :: 전기|전력
        공학·의학|전기·전자\전자·회로: 전자공학, electronics :: 전자|회로|반도체|아두이노|라즈베리
        +공학·의학|건축\인테리어·공간: 인테리어, 실내건축, interior design :: 인테리어|실내|공간
        +공학·의학|건축\도시·조경: 도시계획, 조경, urban land use planning, landscape :: 도시|조경|정원
        +공학·의학|건축\건축사·건축가: 건축사, 건축가, 건축이론, architects, individual architects firms :: 건축가|건축사|건축의\s*역사|르\s*코르뷔지에|가우디|안도\s*다다오|한옥|건축\s*(이야기|기행)
        +공학·의학|건축\시공·구조·설비: 건축시공, 건축구조, 건축설비, construction, methods materials :: 시공|구조|설비|bim|적산|집\s*짓
        공학·의학|건축\건축설계: 건축설계, 건축학, architecture, architectural design :: 건축|설계|인테리어
        공학·의학|건축\토목: 토목, 토목공학, civil engineering :: 토목|측량|콘크리트
        +공학·의학|의학·약학\정신의학: 정신의학, 정신건강의학, psychiatry :: 정신\s*의학|정신과|조현병|dsm
        +공학·의학|의학·약학\치의학: 치의학, 치과, dentistry :: 치의학|치과|구강|교정
        +공학·의학|의학·약학\재활·물리치료: 재활의학, 물리치료, physical medicine rehabilitation, physical therapy :: 재활|물리\s*치료|작업\s*치료|도수|근막
        +공학·의학|의학·약학\영양학: 영양학, nutrition :: 영양학|임상\s*영양|식품\s*영양
        +공학·의학|의학·약학\공중보건·역학: 공중보건, 예방의학, 보건학, public health, epidemiology :: 보건|예방\s*의학|감염병|팬데믹|백신
        +공학·의학|의학·약학\의학사·의료 교양: 의학사, 의료인문학, medical history :: 의학사|의학의\s*역사|의학\s*이야기|의료|의사
        공학·의학|의학·약학\기초의학: 기초의학, 해부학, 생리학, anatomy, physiology :: 해부|생리|병리|면역
        공학·의학|의학·약학\임상·간호: 간호, 간호학, 임상의학, nursing, clinical medicine :: 간호|임상|내과|외과|응급|수술
        공학·의학|의학·약학\약학: 약학, 약리학, pharmacy, pharmacology :: 약리|약학|약물|(?<![가-힣])약의
        공학·의학|의학·약학\한의학: 한의학, 한방, oriental medicine :: 한의|한방|동의보감|침구|본초|경혈
        +공학·의학|화학공학·재료: 화학공학, 재료공학, 금속공학, 식품공학, chemical biochemical, chemical engineering, materials science, metallurgy :: 화학\s*공학|(재료|금속|신소재)\s*공학|식품\s*공학|화공
        +공학·의학|화학공학·재료\화학공학: 화학공학, chemical biochemical, chemical engineering :: 화학|화공|공정
        +공학·의학|화학공학·재료\재료·금속: 재료공학, 금속공학, 신소재, materials science, metallurgy :: 재료|금속|소재|세라믹|철강
        +공학·의학|화학공학·재료\식품공학: 식품공학, 식품과학, food science :: 식품|발효|양조
        +공학·의학|산업·안전: 산업공학, 안전공학, 산업안전, 소방, industrial engineering, industrial health safety, fire science :: 산업\s*(공학|안전)|안전\s*관리|소방\s*(시설|학)
        +공학·의학|산업·안전\산업공학: 산업공학, 인간공학, industrial engineering :: 산업\s*공학|인간\s*공학|최적화|경영\s*과학
        +공학·의학|산업·안전\안전·소방: 안전공학, 산업안전, 소방, industrial health safety, fire science :: 안전|소방|위험물|재해
        +공학·의학|에너지·환경: 에너지공학, 환경공학, 원자력, 신재생에너지, power resources, environmental engineering :: 환경\s*공학|원자력|신\s*재생|태양광|수소\s*에너지
        +공학·의학|에너지·환경\에너지·원자력: 에너지공학, 원자력, 신재생에너지, power resources, renewable :: 에너지|원자력|태양광|수소|풍력|배터리|이차\s*전지
        +공학·의학|에너지·환경\환경공학: 환경공학, environmental engineering :: 환경|수질|대기|폐기물|상하수도
        +공학·의학|농림·수산: 농업, 농학, 축산, 임업, 수산, 귀농, 수의학, agriculture, forestry, fisheries aquaculture, veterinary medicine :: 농업|농사|귀농|축산|임업|수산업|수의학|스마트팜
        +공학·의학|농림·수산\농업·재배: 농업, 농학, 귀농, agriculture, agronomy :: 농업|농사|귀농|재배|텃밭|작물|스마트팜|버섯
        +공학·의학|농림·수산\축산·수의: 축산, 수의학, animal husbandry, veterinary medicine :: 축산|수의|가축|한우|양계|양봉
        +공학·의학|농림·수산\임업·수산: 임업, 수산, forestry, fisheries aquaculture :: 임업|산림|수산|양식|어업
        +공학·의학|항공·선박·철도: 항공, 항공우주공학, 조선공학, 철도, 해양공학, aeronautics astronautics, aviation, marine naval, railroads :: 항공\s*(공학|우주|정비|기)|조선\s*(공학|해양)|철도|드론
        +공학·의학|항공·선박·철도\항공·드론: 항공, 항공우주공학, 드론, aeronautics astronautics, aviation, drones :: 항공|드론|비행|조종
        +공학·의학|항공·선박·철도\조선·해양: 조선공학, 해양공학, marine naval, ships shipbuilding :: 조선|선박|해양|항해|배의
        +공학·의학|항공·선박·철도\철도·교통: 철도, 교통공학, railroads, transportation :: 철도|기차|교통|지하철
        +외국어·수험|영어\비즈니스 영어: 비즈니스영어, business english :: 비즈니스|이메일|business
        +외국어·수험|영어\영어듣기·발음: 영어듣기, 영어발음, pronunciation, listening :: 듣기|발음|리스닝|섀도잉|쉐도잉|listening
        +외국어·수험|영어\영어독해·원서: 영어독해, 원서읽기, readers :: 독해|원서|리딩|구문|영어로\s*읽는|reading
        +외국어·수험|영어\영작문: 영작, 영작문, 영어글쓰기, english composition :: 영작|라이팅|writing|영어\s*(일기|글쓰기)
        외국어·수험|영어\영어회화: 영어회화, english conversation :: 회화|말하기|스피킹|패턴
        외국어·수험|영어\영문법·어휘: 영문법, 영단어, english grammar, vocabulary :: 문법|단어|어휘|grammar|vocabulary|voca
        외국어·수험|영어\토익·토플: 토익, 토플, 텝스, toeic, toefl, ielts :: 토익|토플|텝스|오픽|toeic|toefl|ielts|teps
        +외국어·수험|영어\영어학습법: 영어공부법 :: 공부법|학습법|영어\s*공부|영어는|영어가|엄마표
        +외국어·수험|일본어\일본어 한자·어휘: 일본어한자, 일본어단어 :: 한자|상용|어휘
        +외국어·수험|일본어\일본어 독해·원서: 일본어독해 :: 독해|원서|읽는\s*일본어|명작
        외국어·수험|일본어\일본어 회화·문법: 일본어회화, 일본어문법 :: 회화|문법|단어|첫걸음
        외국어·수험|일본어\JLPT: jlpt, 일본어능력시험 :: jlpt|능력\s*시험|(?<![a-z])n[1-5](?!\d)
        +외국어·수험|중국어\중국어 한자·어휘: 중국어단어, 중국어한자 :: 한자|어휘|간체
        +외국어·수험|중국어\비즈니스 중국어: 비즈니스중국어 :: 비즈니스|무역|출장
        외국어·수험|중국어\중국어 회화·문법: 중국어회화, 중국어문법 :: 회화|문법|단어|첫걸음
        외국어·수험|중국어\HSK: hsk :: hsk
        +외국어·수험|자격증\부동산 자격증: 공인중개사, 감정평가사, 주택관리사 :: 공인\s*중개사|감정\s*평가사|주택\s*관리사
        +외국어·수험|자격증\금융·회계 자격증: 전산회계, 투자자산운용사, 회계자격증 :: 전산\s*(회계|세무)|투자\s*자산|펀드\s*투자|재경\s*관리|(?<![a-z])(afpk|cfp|cfa|cpa)(?![a-z])|회계사|세무사|신용\s*분석
        +외국어·수험|자격증\한국사능력검정: 한국사능력검정시험, 한국사능력검정 :: 한국사\s*능력
        +외국어·수험|자격증\조리·미용 자격증: 조리기능사, 제과제빵기능사, 미용사 :: 조리|제과|제빵|미용|네일|바리스타
        +외국어·수험|자격증\복지·상담 자격증: 사회복지사, 청소년상담사, 임상심리사, 직업상담사, 요양보호사 :: 사회\s*복지사|상담사|임상\s*심리사|요양\s*보호사|보육\s*교사
        +외국어·수험|자격증\의료·보건 자격증: 간호조무사, 위생사, 국가고시 :: 간호\s*조무사|위생사|간호사\s*국가|영양사|물리\s*치료사
        +외국어·수험|자격증\안전·소방 자격증: 산업안전기사, 소방설비기사, 위험물기능사 :: 산업\s*안전|소방\s*(설비|안전)|위험물|가스\s*(기사|기능사)
        외국어·수험|자격증\IT 자격증: it자격증, 정보처리기사, 컴퓨터활용능력 :: 정보\s*처리|컴퓨터\s*활용|컴활|정보\s*보안|리눅스\s*마스터|(?<![a-z])(sqld|adsp)
        외국어·수험|자격증\기술 자격증: 국가기술자격, 기술자격 :: 기사|기능사|산업기사
        외국어·수험|자격증\전문 자격증: 전문자격증 :: 공인\s*중개사|회계사|세무사|노무사|변호사|감정\s*평가사|한국사\s*능력
        +외국어·수험|수험서\경찰·소방·군무원: 경찰공무원, 소방공무원, 군무원 :: 경찰|소방|군무원|교정직
        +외국어·수험|수험서\교원임용: 임용고시, 교원임용 :: 임용|전공\s*체육|교육학\s*논술
        +외국어·수험|수험서\검정고시: 검정고시, ged :: 검정\s*고시
        +외국어·수험|수험서\대입논술·면접: 대입논술, 논술 :: 논술|구술\s*면접
        외국어·수험|수험서\수능·내신: 수능, 내신 :: 수능|내신|ebs|모의\s*고사|고등|중등
        외국어·수험|수험서\공무원·고시: 공무원, 고시 :: 공무원|고시|임용|경찰|소방|psat
        +외국어·수험|한국어·한자: 한국어, 한국어교육, 한자, 한문, korean language, korean :: 한국어\s*(교재|교육|능력|문법|첫걸음)|(?<![가-힣])topik|천자문|한자\s*(능력|급수|쓰기)
        +외국어·수험|한국어·한자\한국어 학습·교육: 한국어, 한국어교육, 토픽, korean language, korean :: 한국어|topik|토픽
        +외국어·수험|한국어·한자\한자·한문: 한자, 한문, 한자능력검정 :: 한자|한문|천자문|사자\s*성어|고사\s*성어
        +외국어·수험|유럽어: 프랑스어, 독일어, 스페인어, 러시아어, 이탈리아어, 포르투갈어, french, german, spanish, russian, italian :: (프랑스어|독일어|스페인어|러시아어|이탈리아어|포르투갈어)|(?<![a-z])(dele|delf)(?![a-z])
        +외국어·수험|유럽어\프랑스어: 프랑스어, 불어, french :: 프랑스어|불어|delf
        +외국어·수험|유럽어\독일어: 독일어, german :: 독일어|goethe
        +외국어·수험|유럽어\스페인어: 스페인어, spanish :: 스페인어|dele
        +외국어·수험|유럽어\러시아어: 러시아어, russian :: 러시아어
        +외국어·수험|유럽어\이탈리아어: 이탈리아어, italian :: 이탈리아어
        +외국어·수험|유럽어\포르투갈어·기타 유럽어: 포르투갈어, 그리스어, 네덜란드어, portuguese :: 포르투갈어|그리스어|네덜란드어|스웨덴어|폴란드어
        +외국어·수험|기타 외국어: 베트남어, 태국어, 인도네시아어, 아랍어, 라틴어, 몽골어, 에스페란토, vietnamese, arabic, latin, thai :: 베트남어|태국어|인도네시아어|아랍어|라틴어|힌디어|터키어|몽골어|에스페란토
        +외국어·수험|기타 외국어\베트남·동남아어: 베트남어, 태국어, 인도네시아어, vietnamese, thai :: 베트남|태국|인도네시아|말레이|미얀마|캄보디아
        +외국어·수험|기타 외국어\아랍·중동·중앙아시아어: 아랍어, 터키어, 몽골어, arabic, turkish :: 아랍|터키|튀르키예|페르시아|몽골|히브리|힌디
        +외국어·수험|기타 외국어\라틴어·고전어: 라틴어, 산스크리트어, latin :: 라틴|산스크리트|헬라
        +외국어·수험|취업·대학원시험: ncs, 인적성, gsat, 공기업, 편입, leet, 대학원입시, gre, gmat, lsat :: (?<![a-z])(ncs|gsat|leet|gre|gmat|meet|deet)(?![a-z])|인적성|직무\s*적성|편입|로스쿨\s*입시
        +외국어·수험|취업·대학원시험\NCS·인적성: ncs, 인적성, gsat, 공기업 :: ncs|gsat|인적성|직무|공기업|공사
        +외국어·수험|취업·대학원시험\편입: 편입, 편입영어, 편입수학 :: 편입
        +외국어·수험|취업·대학원시험\대학원·전문대학원: leet, 대학원입시, gre, gmat, lsat :: leet|gre|gmat|meet|deet|로스쿨|추리\s*논증
        +취미·실용|요리\이유식·아이요리: 이유식, 아이요리, baby food :: 이유식|유아식|아이\s*(밥|반찬|요리)
        +취미·실용|요리\채식·건강식: 채식, 비건, 건강요리, vegetarian, vegan, health healing cooking :: 채식|비건|샐러드|저염|키토|건강식|vegan
        +취미·실용|요리\일식·중식·아시아: 일식, 중식, 일본요리, 중국요리, japanese cooking, chinese cooking :: 일식|중식|초밥|라멘|중국\s*요리|일본\s*(요리|가정식)|태국|커리|카레
        +취미·실용|요리\간편·집밥요리: 집밥, 자취요리, 도시락, quick easy :: 집밥|자취|도시락|간단|10분|에어\s*프라이어|초간단|1인분|캠핑\s*요리|편의점
        취미·실용|요리\한식: 한식, 한국요리, korean cooking :: 한식|김치|밥상|반찬|찌개|국물
        취미·실용|요리\양식·베이킹: 베이킹, 제과제빵, 양식, baking, desserts :: 베이킹|빵|케이크|쿠키|파스타|디저트|이탈리아
        취미·실용|요리\술·커피·차: 와인, 커피, wine, coffee, beverages :: 와인|커피|맥주|위스키|칵테일|홍차|바리스타
        +취미·실용|요리\음식문화·미식: 음식문화, 미식, 식문화, gastronomy, food history :: 미식|맛집|음식의|식문화|식탁|미슐랭|맛의
        +취미·실용|건강\정신건강·수면: 정신건강, 수면, 스트레스, mental health, sleep, stress management :: 수면|불면|잠의|잠을|스트레스|우울|공황|번아웃|정신\s*건강
        +취미·실용|건강\영양·식이요법: 영양, 식이요법, 건강식품, vitamins, nutrition diet :: 영양|비타민|단식|탄수화물|저탄고지|식이|장내|식사법|당독소|혈당
        +취미·실용|건강\노화·장수: 노화, 장수, 안티에이징, aging, longevity :: 노화|장수|늙지|백세|100세|치매|저속\s*노화
        +취미·실용|건강\여성·남성 건강: 여성건강, 남성건강, women's health, men's health, sexuality :: 여성\s*건강|갱년기|생리통|자궁|전립선|성생활|난임
        +취미·실용|건강\한방·자연요법: 민간요법, 자연요법, 대체의학, alternative therapies, herbal medications, naturopathy :: 한방|자연\s*(요법|치유)|약초|지압|뜸|체질|민간\s*요법|아로마
        취미·실용|건강\다이어트·운동: 다이어트, 건강 다이어트, 필라테스, 헬스, diet, fitness, exercise :: 다이어트|운동|근육|스트레칭|헬스|필라테스
        취미·실용|건강\질병·치료: 질병, 건강정보, diseases, alternative medicine :: (?<![가-힣])암(?!기)|당뇨|혈압|질병|치료|통증|면역|건강법
        취미·실용|건강\명상·요가: 명상, 요가, yoga, meditation, mindfulness :: 명상|요가|호흡|마음\s*챙김
        +취미·실용|여행\여행에세이: 여행에세이, 여행기, essays travelogues, travelogues :: 여행\s*(에세이|기)(?![가-힣])|걷다|떠나|방랑|순례|산티아고
        +취미·실용|여행\캠핑·도보여행: 도보여행, 차박, 트레킹 :: 캠핑|차박|올레|둘레길|트레킹|걷기|백패킹
        +취미·실용|여행\일본여행: 일본여행, japan travel :: 일본|도쿄|오사카|교토|후쿠오카|홋카이도|오키나와
        +취미·실용|여행\중국·동남아여행: 중국여행, 동남아여행, 대만여행, asia travel :: 중국|상하이|홍콩|대만|타이베이|태국|방콕|베트남|다낭|하노이|싱가포르|발리|필리핀|동남아|라오스|몽골
        +취미·실용|여행\유럽여행: 유럽여행, europe travel :: 유럽|파리|런던|로마|이탈리아|스페인|프랑스|독일|스위스|체코|프라하|포르투갈|북유럽|튀르키예|바르셀로나
        +취미·실용|여행\미주·오세아니아여행: 미국여행, 호주여행, 하와이여행, united states travel :: 미국|뉴욕|하와이|캐나다|호주|시드니|뉴질랜드|남미|페루|괌
        취미·실용|여행\국내여행: 국내여행, 한국여행, korea travel :: 제주|서울|부산|강원|경주|전주|국내|한국|올레
        취미·실용|여행\해외여행: 해외여행 :: 유럽|일본|도쿄|오사카|파리|미국|동남아|태국|베트남|대만|세계|스페인|이탈리아
        +취미·실용|육아\영유아 놀이·발달: 영유아발달, 놀이육아, infants toddlers, infants toddlers general :: 놀이|발달|돌까지|신생아|아기|베이비|수면\s*교육|몬테소리
        +취미·실용|육아\훈육·대화법: 훈육, 부모대화법, discipline :: 훈육|부모의\s*말|엄마의\s*말|대화|떼쓰|화내지|자존감
        +취미·실용|육아\사춘기·성교육: 사춘기, 성교육, teenagers :: 사춘기|성교육|10대|십대|중학생|아들|딸
        +취미·실용|육아\학습·독서지도: 학습지도, 독서지도, 초등공부 :: 공부|독서|초등|책육아|학습|영어|수학
        취미·실용|육아\임신·출산: 임신 출산, 임신, pregnancy, pregnancy childbirth :: 임신|출산|태교|태아
        취미·실용|육아\자녀교육: 자녀교육, 부모교육, parenting :: 아이|자녀|부모|엄마|아빠|훈육
        +취미·실용|예술·음악\미술사·감상: 미술사, 미술감상, 예술사, art history, history of art, individual artists :: 미술사|미술관|명화|화가|인상주의|르네상스|고흐|모네|피카소|서양\s*미술|도슨트
        +취미·실용|예술·음악\드로잉·채색: 드로잉, 수채화, 일러스트, 컬러링북, drawing, coloring books :: 드로잉|스케치|수채화|색연필|컬러링|아이패드|일러스트|유화|데생|그리기
        +취미·실용|예술·음악\사진·촬영: 사진, 촬영, photography, photography techniques :: 사진|촬영|카메라|dslr|라이트룸
        +취미·실용|예술·음악\악기연주: 악기, 피아노, 기타연주, musical instruments, piano, guitar :: 피아노|기타|우쿨렐레|바이올린|드럼|악보|교본|연주|하모니카|칼림바
        +취미·실용|예술·음악\클래식·음악사: 클래식음악, 음악사, 음악이론, classical, opera, genres styles :: 클래식|교향곡|베토벤|모차르트|바흐|오페라|음악사|화성학|작곡
        +취미·실용|예술·음악\대중음악: 대중음악, 재즈, 힙합, 록, jazz, rock, pop music, popular music :: 재즈|힙합|(?<![가-힣])록(?![가-힣])|케이팝|k\s*-?\s*pop|비틀즈|bts|가요|팝송
        +취미·실용|예술·음악\서예·캘리그라피: 서예, 캘리그라피, 손글씨, calligraphy :: 서예|캘리|손글씨|붓
        +취미·실용|예술·음악\만화·웹툰 작법: 만화작법, 웹툰작법, 캐릭터디자인, comics cartooning, cartooning :: 웹툰|만화|캐릭터|콘티
        취미·실용|예술·음악\미술·사진: 미술, 회화, art, painting :: 미술|사진|그림|드로잉|화가|수채화|카메라
        취미·실용|예술·음악\음악: 음악, music :: 음악|피아노|기타\s*(교본|연주)|클래식|재즈|작곡|노래
        취미·실용|예술·음악\영화·공연: 영화, 공연, 연극, film, performing arts, film video, theater :: 영화|뮤지컬|연극|발레|감독
        +취미·실용|스포츠\골프: 골프, golf :: 골프|스윙|퍼팅|golf
        +취미·실용|스포츠\러닝·자전거: 러닝, 마라톤, 자전거, running, running jogging, cycling :: 러닝|달리기|마라톤|자전거|라이딩|트라이애슬론
        +취미·실용|스포츠\수영·수상스포츠: 수영, 서핑, 다이빙, swimming, water sports, swimming diving :: 수영|서핑|다이빙|프리다이빙|요트
        +취미·실용|스포츠\무술·격투기: 무술, 격투기, 태권도, 주짓수, martial arts self defense, martial arts, boxing :: 무술|격투|복싱|태권도|주짓수|유도|검도|합기도
        +취미·실용|스포츠\겨울스포츠: 스키, 스노보드, 겨울스포츠, winter sports, skiing :: 스키|스노보드|스케이트|컬링
        취미·실용|스포츠\구기 종목: 축구, 야구, 농구, 테니스, soccer, baseball, basketball, tennis :: 축구|야구|농구|골프|테니스|탁구|배드민턴
        취미·실용|스포츠\야외 활동: 낚시, 등산, 캠핑, outdoors, hiking, fishing, camping :: 등산|낚시|캠핑|자전거|백패킹|달리기|마라톤
        +취미·실용|반려동물·원예: 반려동물, 반려견, 반려묘, 원예, 가드닝, pets, gardening, dogs, cats :: 반려\s*(견|묘|동물|식물)|강아지|가드닝|다육|텃밭
        +취미·실용|반려동물·원예\반려견: 반려견, 강아지, dogs :: 반려견|강아지|개를|개는|퍼피|훈련사
        +취미·실용|반려동물·원예\반려묘: 반려묘, 고양이, cats :: 반려묘|고양이|냥
        +취미·실용|반려동물·원예\기타 반려동물: 관상어, 반려조, 파충류, fish aquariums, reptiles amphibians :: 관상어|물고기|앵무|햄스터|파충류|거북|수족관
        +취미·실용|반려동물·원예\식물·원예: 원예, 가드닝, 다육식물, gardening, houseplants, flowers :: 식물|원예|가드닝|다육|정원|텃밭|꽃|화분
        +취미·실용|공예·DIY: 공예, 뜨개질, 바느질, 목공, 종이접기, diy, crafts hobbies, crafts, needlework, woodwork, origami :: 뜨개|코바늘|바느질|자수|목공|종이\s*접기|(?<![a-z])diy(?![a-z])|가죽\s*공예|비누\s*만들
        +취미·실용|공예·DIY\뜨개·바느질: 뜨개질, 바느질, 자수, 퀼트, needlework, knitting, sewing, crocheting :: 뜨개|코바늘|대바늘|바느질|자수|재봉|미싱|퀼트|옷\s*만들
        +취미·실용|공예·DIY\목공·수리: 목공, 집수리, woodwork, do it yourself :: 목공|가구|수리|나무|공구
        +취미·실용|공예·DIY\종이·모형: 종이접기, 모형, 프라모델, origami, papercrafts :: 종이|모형|프라모델|미니어처|레고|건담
        +취미·실용|공예·DIY\생활공예: 비누공예, 가죽공예, 도예, 향초, pottery ceramics, jewelry :: 비누|캔들|가죽|도예|도자기|비즈|레진|향초|매듭
        +취미·실용|게임·퍼즐: 게임, 바둑, 장기, 체스, 보드게임, 퍼즐, games, games activities, puzzles, chess, sudoku :: 바둑|체스|보드\s*게임|스도쿠|퍼즐|(?<![가-힣])포커
        +취미·실용|게임·퍼즐\바둑·장기·체스: 바둑, 장기, 체스, chess :: 바둑|장기|체스|정석|사활
        +취미·실용|게임·퍼즐\퍼즐·스도쿠: 퍼즐, 스도쿠, 숨은그림찾기, puzzles, sudoku, logic brain teasers :: 퍼즐|스도쿠|숨은|미로|낱말|수수께끼
        +취미·실용|게임·퍼즐\보드·카드게임: 보드게임, 카드게임, 마술, board games, card games, magic tricks :: 보드|카드|포커|마술|화투|trpg
        +취미·실용|게임·퍼즐\비디오게임: 비디오게임, 게임공략집, video electronic, video games :: 공략|비디오\s*게임|설정집|콘솔|닌텐도|게임의
        +취미·실용|생활·살림: 살림, 정리수납, 집꾸미기, 가정살림, house home, cleaning caretaking organizing, home improvement :: 살림|정리\s*수납|집\s*꾸미|청소법
        +취미·실용|생활·살림\정리·수납·청소: 정리수납, 청소, cleaning caretaking organizing :: 정리|수납|청소|빨래|세탁
        +취미·실용|생활·살림\집꾸미기: 집꾸미기, 셀프인테리어, decorating, home improvement :: 인테리어|꾸미기|홈\s*스타일링|셀프
        +취미·실용|생활·살림\절약·생활지혜: 살림, 생활의지혜, 자취, household hints :: 살림|절약|자취|생활|지혜|혼자\s*사
        +취미·실용|패션·뷰티: 패션, 뷰티, 메이크업, 헤어, beauty grooming, fashion accessories, fashion, makeup :: 메이크업|패션|스타일링|피부\s*(관리|미인)|네일\s*아트|화장품
        +취미·실용|패션·뷰티\패션·스타일: 패션, 의류, fashion accessories, fashion, textile costume :: 패션|옷|스타일|명품|의복
        +취미·실용|패션·뷰티\뷰티·메이크업: 뷰티, 메이크업, 헤어, beauty grooming, makeup, skin care :: 뷰티|메이크업|화장|피부|헤어|네일|향수
        +취미·실용|운세·점술: 사주, 명리학, 타로, 풍수, 관상, 점성술, astrology, tarot, fortune telling, divination :: 사주|명리|타로|풍수|관상|점성술|손금|토정비결|꿈\s*해몽
        +취미·실용|운세·점술\사주·명리: 사주, 명리학, 주역점, 작명 :: 사주|명리|팔자|작명|토정비결|만세력
        +취미·실용|운세·점술\타로·점성술: 타로, 점성술, astrology, tarot, horoscopes, divination :: 타로|점성|별자리|수비학|해몽|꿈
        +취미·실용|운세·점술\풍수·관상: 풍수, 관상, 손금, feng shui, palmistry :: 풍수|관상|손금|명당
        +만화|소년·액션: 소년만화, 액션만화, 무협만화, shonen, shounen, action adventure manga, superheroes :: 원피스|나루토|드래곤볼|블리치|귀멸의|주술\s*회전|진격의|헌터\s*x\s*헌터|강철의\s*연금술사|열혈강호|소년\s*만화|shonen|shounen
        +만화|소년·액션\배틀·모험: 소년만화, 액션만화, shonen, shounen :: 원피스|나루토|드래곤볼|블리치|귀멸|주술|진격|헌터|연금술사|모험|배틀
        +만화|소년·액션\무협·격투: 무협만화, 격투만화 :: 열혈강호|용비불패|무협|격투|권법|파이터|바키
        +만화|소년·액션\학원·불량: 학원액션만화 :: 학원|고교|짱|불량|크로우즈
        +만화|순정·로맨스: 순정만화, 순정, 로맨스만화, 소녀만화, shojo, shoujo, josei :: 순정\s*만화|꽃보다\s*남자|후르츠\s*바스켓|shojo|shoujo
        +만화|순정·로맨스\학원 로맨스: 학원순정, shojo, shoujo :: 학원|고교|선배|꽃보다\s*남자|교복
        +만화|순정·로맨스\성인·오피스 로맨스: 로맨스만화, josei :: 오피스|회사|결혼|사내
        +만화|순정·로맨스\BL·GL 만화: bl만화, 백합만화, yaoi, yuri, boys love :: (?<![a-z])(bl|gl)(?![a-z])|백합|yaoi|yuri
        +만화|판타지·SF: 판타지만화, sf만화, fantasy manga, isekai :: 판타지|던전밥|장송의|fantasy|건담|에반게리온|공각기동대|아키라|전생했더니|sf\s*만화
        +만화|판타지·SF\판타지·이세계: 판타지만화, fantasy manga, isekai :: 판타지|이세계|전생|던전|마법|용사|fantasy|장송
        +만화|판타지·SF\SF·메카: sf만화, 로봇만화, mecha :: 건담|에반게리온|로봇|공각|아키라|우주|sf|mecha
        +만화|일상·드라마: 일상만화, 드라마만화, 요리만화, 개그만화, slice of life, seinen :: 짱구|심야\s*식당|미생|도라에몽|아따\s*맘마|신의\s*물방울|일상\s*만화|개그\s*만화
        +만화|일상·드라마\일상·힐링: 일상만화, 치유만화, slice of life :: 일상|힐링|리틀|고양이|요츠바|마을
        +만화|일상·드라마\개그·코미디: 개그만화, 코믹만화 :: 개그|코미디|짱구|도라에몽|맘마|이말년
        +만화|일상·드라마\직업·요리: 요리만화, 직업만화, cooking manga :: 요리|식당|미스터\s*초밥왕|맛의|물방울|의사|미생|셰프
        +만화|스포츠만화: 스포츠만화, sports manga :: 슬램\s*덩크|하이큐|다이아몬드\s*에이스|스포츠\s*만화|공포의\s*외인구단
        +만화|스포츠만화\구기: 농구만화, 야구만화, 축구만화 :: 슬램|농구|야구|축구|하이큐|배구|에이스|외인구단|블루\s*록|h2
        +만화|스포츠만화\격투·레이싱·기타: 권투만화, 레이싱만화 :: 더\s*파이팅|복싱|이니셜|레이싱|자전거|테니스|유도
        +만화|추리·공포만화: 추리만화, 공포만화, 스릴러만화, horror manga, mystery manga :: 명탐정\s*코난|김전일|데스\s*노트|이토\s*준지|기생수|추리\s*만화|공포\s*만화
        +만화|추리·공포만화\추리·스릴러만화: 추리만화, 스릴러만화, mystery manga :: 코난|김전일|데스\s*노트|몬스터|탐정|추리|스릴러
        +만화|추리·공포만화\공포만화: 공포만화, horror manga :: 이토\s*준지|기생수|공포|괴담|좀비|귀신
        +만화|교양·역사만화: 교양만화, 역사만화, 만화삼국지, nonfiction comics :: 먼나라\s*이웃나라|조선왕조실록|만화로\s*(보는|배우는|읽는|이해하는)|식객|교양\s*만화
        +만화|교양·역사만화\역사만화: 역사만화 :: 역사|삼국지|왕조|조선|이웃나라|킹덤|전쟁
        +만화|교양·역사만화\지식·교양만화: 교양만화, nonfiction comics :: 만화로|교양|과학|경제|철학|식객
        +만화|웹툰: 웹툰, webtoon, webtoons :: 웹툰|신과\s*함께|webtoon
        +만화|웹툰\액션·판타지 웹툰: 액션웹툰, 판타지웹툰 :: 나\s*혼자만|신의\s*탑|액션|판타지|레벨업|헌터
        +만화|웹툰\로맨스 웹툰: 로맨스웹툰, 로판웹툰 :: 로맨스|연애|황제|공작|결혼
        +만화|웹툰\일상·드라마 웹툰: 일상웹툰, 드라마웹툰 :: 일상|유미|마음의\s*소리|드라마|신과\s*함께
        +만화|그래픽노블: 그래픽노블, 그래픽 노블, 그래픽노벨, graphic novel, graphic novels, literary comics :: 그래픽\s*노블|배트맨|왓치맨|샌드맨|슈퍼맨|스파이더맨|마블|graphic\s*novel
        +만화|그래픽노블\슈퍼히어로: 슈퍼히어로, superheroes :: 배트맨|슈퍼맨|스파이더맨|마블|어벤져스|엑스맨|왓치맨|히어로
        +만화|그래픽노블\문학·작가주의: 그래픽노블, literary comics :: 페르세폴리스|샌드맨|그래픽\s*노블
        +어린이|동화\외국동화: 외국창작동화, 외국동화 :: 해리\s*포터|로알드\s*달|앨리스|삐삐|피터\s*팬|오즈의
        +어린이|동화\판타지·모험동화: 판타지동화, 모험동화, 추리동화 :: 마법|모험|탐정|비밀|용의|괴물|요괴|귀신
        +어린이|동화\생활·학교동화: 생활동화, 학교동화 :: 학교|교실|친구|선생님|반장|짝꿍|가족
        +어린이|동화\동시·동요: 동시, 동요, nursery rhymes, stories in verse :: 동시|동요|말놀이
        어린이|동화\창작동화: 창작동화, 국내창작동화
        어린이|동화\전래동화: 전래동화, 세계명작동화, fairy tales, folk tales :: 전래|옛날|명작|이솝|안데르센|그림\s*형제
        어린이|동화\그림책: 그림책, picture books :: 그림책
        +어린이|학습\한글·유아학습: 한글공부, 유아학습, 숫자공부, early learning :: 한글|숫자|유아|가나다|따라\s*쓰기|스티커|워크북
        +어린이|학습\영어학습: 어린이영어, 영어동화, 파닉스 :: 영어|파닉스|abc|알파벳
        +어린이|학습\수학·과학학습: 어린이수학, 초등수학, 초등과학 :: 수학|과학|연산|구구단|실험
        +어린이|학습\한자·어휘학습: 어린이한자, 초등어휘 :: 한자|어휘|속담|사자\s*성어|맞춤법|마법\s*천자문
        +어린이|학습\코딩·창의활동: 어린이코딩, 창의활동, 미술놀이 :: 코딩|엔트리|스크래치|만들기|그리기|종이\s*접기|놀이
        어린이|학습\학습만화: 학습만화 :: 만화|why|서바이벌|살아남기
        어린이|학습\교과학습: 초등학습, 초등참고서 :: 초등|교과|학년|받아쓰기|연산
        +어린이|지식·교양: 어린이교양, 어린이과학, 어린이역사, 어린이인문, juvenile nonfiction, childrens nonfiction :: 어린이\s*(과학|역사|경제|철학|인문|한국사|세계사|교양|백과)|백과
        +어린이|지식·교양\과학·자연: 어린이과학, 자연관찰 :: 과학|자연|공룡|동물|곤충|우주|인체|식물|지구|환경
        +어린이|지식·교양\역사·인물: 어린이역사, 위인전, 어린이위인 :: 역사|한국사|세계사|위인|인물|왕이|왕의|세종|(?<![a-z])who
        +어린이|지식·교양\사회·경제·인문: 어린이경제, 어린이철학, 어린이인문 :: 사회|경제|돈|철학|인권|정치|직업|세계|문화
        +어린이|지식·교양\백과·도감: 어린이백과, 도감, reference childrens :: 백과|도감|사전
        +어린이|청소년: 청소년, 청소년교양, 청소년인문, young adult nonfiction, teens :: 청소년|십대를\s*위한|10대를\s*위한
        +어린이|청소년\청소년 문학: 청소년문학 :: 소설|문학|이야기
        +어린이|청소년\청소년 인문·과학: 청소년교양, 청소년인문, 청소년과학, young adult nonfiction :: 인문|철학|과학|역사|경제|사회|교양|읽는
        +어린이|청소년\청소년 진로·생활: 청소년진로 :: 진로|직업|공부|고민|마음|사춘기
        """;

    public static IReadOnlyList<Entry> All { get; } = [.. Table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Read)];

    private static Entry Read(string line)
    {
        var isNew = line[0] == '+';
        line = line.TrimStart('+');
        var colon = line.IndexOf(':');
        var target = line[..colon].Split('|');
        var parts = line[(colon + 1)..].Split("::", 2, StringSplitOptions.TrimEntries);
        return new Entry(target[0], target[1], parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            parts.Length > 1 ? new Regex(parts[1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : null) { IsNew = isNew };
    }

    /// <summary>세부 장르가 하나도 없는 서브 장르에 기본 세부 장르를 더한다. 2단계로 만든 이전 설정을 3단계로 바꿀 때 쓴다.</summary>
    public static IReadOnlyList<GenreDefinition> AddTo(IReadOnlyList<GenreDefinition> genres)
    {
        var catalog = new GenreCatalog(genres);
        var added = new Dictionary<string, List<string>>();
        foreach (var group in All.Where(x => GenreCatalog.DetailOf(x.SubGenre) is not null).GroupBy(x => (x.Genre, Parent: GenreCatalog.ParentOf(x.SubGenre))))
        {
            if (!catalog.TryResolve(group.Key.Genre, group.Key.Parent, out var genre, out var sub) || sub is null) continue;
            if (catalog.Genres.First(x => x.Name == genre).DetailsOf(sub).Count > 0) continue;
            if (!added.TryGetValue(genre, out var list)) added[genre] = list = [];
            list.AddRange(group.Select(x => $"{sub}{GenreCatalog.Separator}{GenreCatalog.DetailOf(x.SubGenre)}"));
        }
        return new GenreCatalog(catalog.Genres.Select(x => added.TryGetValue(x.Name, out var more) ? x with { SubGenres = [.. x.SubGenres, .. more] } : x)).Genres;
    }

    /// <summary>
    /// 잘게 나누기 전에 저장한 장르 목록에 새 항목만 더한다(R80). 사용자가 지운 장르, 서브 장르와 바꾼 이름은 그대로 둔다.
    /// 세부 장르를 모두 지운 서브 장르에는 더하지 않는다.
    /// </summary>
    public static IReadOnlyList<GenreDefinition> AddNew(IReadOnlyList<GenreDefinition> genres)
    {
        var catalog = new GenreCatalog(genres);
        var added = new Dictionary<string, List<string>>();
        foreach (var group in All.Where(x => GenreCatalog.DetailOf(x.SubGenre) is not null).GroupBy(x => (x.Genre, Parent: GenreCatalog.ParentOf(x.SubGenre))))
        {
            if (!catalog.TryResolve(group.Key.Genre, null, out var genre, out _)) continue;
            catalog.TryResolve(group.Key.Genre, group.Key.Parent, out _, out var sub);
            var isNewParent = group.All(x => x.IsNew);
            // 새 서브 장르와 같은 이름을 사용자가 이미 만들었으면 그 안은 건드리지 않는다.
            if (isNewParent ? sub is not null : sub is null || catalog.Genres.First(x => x.Name == genre).DetailsOf(sub).Count == 0) continue;
            if (!added.TryGetValue(genre, out var list)) added[genre] = list = [];
            if (isNewParent) list.Add(group.Key.Parent);
            list.AddRange(group.Where(x => x.IsNew).Select(x => $"{sub ?? group.Key.Parent}{GenreCatalog.Separator}{GenreCatalog.DetailOf(x.SubGenre)}"));
        }
        return new GenreCatalog(catalog.Genres.Select(x => added.TryGetValue(x.Name, out var more) ? x with { SubGenres = [.. x.SubGenres, .. more] } : x)).Genres;
    }
}

/// <summary>서브 장르까지 정한 책의 제목과 장르명에서 세부 장르를 찾는다(R76).</summary>
public sealed class DetailFinder
{
    private readonly Dictionary<(string Genre, string Parent), List<(string SubGenre, Regex? Pattern, string Key)>> _details = [];
    private readonly Dictionary<string, List<(string SubGenre, Regex Pattern)>> _parents = [];

    public DetailFinder(GenreCatalog catalog)
    {
        var patterns = new Dictionary<(string, string), Regex?>();
        var order = new Dictionary<(string, string), int>();
        foreach (var entry in GenreDetails.All)
            if (catalog.TryResolve(entry.Genre, entry.SubGenre, out var genre, out var sub) && sub is not null && GenreCatalog.DetailOf(sub) is null == GenreCatalog.DetailOf(entry.SubGenre) is null)
            {
                if (GenreCatalog.DetailOf(sub) is not null && patterns.TryAdd((genre, sub), entry.Pattern)) order[(genre, sub)] = order.Count;
                else if (GenreCatalog.DetailOf(sub) is null && entry.Pattern is not null) (_parents.TryGetValue(genre, out var parents) ? parents : _parents[genre] = []).Add((sub, entry.Pattern));
            }
        foreach (var genre in catalog.Genres)
            foreach (var sub in genre.SubGenres.Where(x => GenreCatalog.DetailOf(x) is not null))
            {
                var key = (genre.Name, GenreCatalog.ParentOf(sub));
                if (!_details.TryGetValue(key, out var list)) _details[key] = list = [];
                list.Add((sub, patterns.GetValueOrDefault((genre.Name, sub)), TextKey.ForTitle(GenreCatalog.DetailOf(sub)!)));
            }
        // 화면의 순서와 관계없이 좁은 뜻의 말부터 찾는다.
        foreach (var (key, list) in _details.ToList()) _details[key] = [.. list.OrderBy(x => order.GetValueOrDefault((key.Genre, x.SubGenre), -1))];
    }

    /// <summary>장르만 아는 책의 서브 장르를 제목과 장르명에서 찾는다(R80).</summary>
    public (string SubGenre, string Matched)? FindParent(string genre, IEnumerable<BookItem> books)
    {
        if (!_parents.TryGetValue(genre, out var parents)) return null;
        foreach (var book in books)
            foreach (var (sub, pattern) in parents)
                if (pattern.Match(TextOf(book)) is { Success: true } hit) return (sub, hit.Value);
        return null;
    }

    // 저자 이름의 일부는 단서가 아니다. 이름 전체나 성이 맞을 때만 따로 본다.
    private static string TextOf(BookItem book) => book.Authors.Where(x => x.Length > 1).Aggregate(book.SearchText, (all, author) => all.Replace(author, " ", StringComparison.OrdinalIgnoreCase));

    public (string SubGenre, string Matched)? Find(string genre, string parent, IEnumerable<BookItem> books)
    {
        if (!_details.TryGetValue((genre, parent), out var details)) return null;
        foreach (var book in books)
        {
            var text = TextOf(book);
            text = Regex.Replace(text, @"양자\s*역학", "양자"); // 물리의 다른 세부 장르인 '역학'으로 읽지 않는다.
            var keys = string.Join('\n', text.Split('\n').Select(TextKey.ForTitle));
            foreach (var (sub, _, key) in details)
                if (key.Length > 1 && keys.Contains(key, StringComparison.Ordinal)) return (sub, GenreCatalog.DetailOf(sub)!);
            foreach (var (sub, pattern, _) in details)
                if (pattern?.Match(text) is { Success: true } hit) return (sub, hit.Value);
            foreach (var (sub, pattern, _) in details)
                foreach (var author in book.Authors)
                    if (pattern?.Matches(author).FirstOrDefault(x => IsWord(author, x)) is { } name) return (sub, name.Value);
        }
        return null;

        static bool IsWord(string text, Match x) => (x.Index == 0 || !char.IsLetter(text[x.Index - 1])) && (x.Index + x.Length == text.Length || !char.IsLetter(text[x.Index + x.Length]));
    }
}
