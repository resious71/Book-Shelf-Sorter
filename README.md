# BookDen

여기저기 쌓인 이북을 **장르별 폴더로 정리**하는 Windows 프로그램입니다. 예전 이름은 Book Shelf Sorter입니다.

[![릴리즈](https://img.shields.io/github/v/release/resious71/Book-Shelf-Sorter?label=release)](https://github.com/resious71/Book-Shelf-Sorter/releases/latest)
![플랫폼](https://img.shields.io/badge/Windows-10%20%7C%2011%20(x64)-0078D4)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)
[![라이선스](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**[⬇ 최신 버전 내려받기](https://github.com/resious71/Book-Shelf-Sorter/releases/latest)** · [사용 설명서](docs/USER_GUIDE.md) · [장르 목록](docs/GENRES.md)

![책을 분류한 화면](docs/images/work.png)

책 파일의 정보, 제목, ISBN으로 장르와 시리즈를 찾고, 어디로 옮길지 먼저 보여줍니다. 확인한 뒤에만 옮기고, 옮긴 뒤에도 되돌릴 수 있습니다.

```text
정리한 책
├─ 소설
│  ├─ 판타지
│  │  └─ 정통 판타지
│  │     └─ 오즈의 마법사          ← 시리즈는 한 폴더로
│  │        ├─ 오즈의 마법사 1.epub
│  │        └─ 오즈의 마법사 2.epub
│  └─ 한국소설
│     └─ 근대소설
│        └─ 운수 좋은 날.epub
├─ 인문
│  └─ 철학 …
└─ 미분류
```

## 주요 기능

- **3단계 장르 분류**: 장르 14개, 서브 장르 115개, 세부 장르 543개가 들어 있고, 직접 추가하거나 바꿀 수 있습니다.
- **시리즈 묶기**: 두 권 이상인 시리즈는 폴더 하나에 모읍니다. 여러 권을 직접 골라 묶을 수도 있습니다.
- **시뮬레이션**: 파일을 건드리지 않고 정리한 뒤의 모습과 통계를 미리 봅니다.
- **되돌리기**: 옮기기 전에 작업 기록을 먼저 저장합니다. 중간에 꺼져도 이어서 하거나 되돌릴 수 있습니다.
- **책장**: 정리한 책을 표지와 읽은 정도를 보고, 검색하고, 정렬하고, 시리즈는 한 칸에 모아 보고, 끌어다 놓아 다른 분류로 옮기거나, 표지가 없는 책에 표지를 넣거나, 시리즈로 묶거나, 있는 시리즈에 넣습니다.
- **독서대**: EPUB, PDF, 만화, TXT, FB2를 앱 안에서 읽습니다. 책장 넘김 효과, 목차, 찾기, 책갈피, 형광펜·펜·메모·지우개 도구, 읽던 곳 이어 읽기, 읽은 이력과 독서 통계, 독서 목표가 있습니다. 인터넷에 연결하지 않습니다.
- **형식 표시**: EPUB, PDF 같은 형식을 색깔 표시로 구별합니다.
- **중복 찾기**: 내용이 완전히 같은 책과 개정판처럼 비슷한 책을 따로 알려 줍니다.
- **통계**: 장르, 형식, 시리즈별 권수와 빠진 권을 봅니다.
- **폴더 감시**: 새 책이 들어오면 알려 줍니다. 자동으로 옮기지는 않습니다.
- **온라인 조회와 AI 분류(선택)**: 국립중앙도서관, 도서관 정보나루, 예스24, Google Books, Apple Books와 Claude를 쓸 수 있습니다. 끄고 써도 됩니다.

지원 형식: EPUB, PDF, MOBI, AZW, AZW3, KFX, FB2, LIT, PDB, DJVU, CBZ, CBR, CB7, TXT

| 책장 | 시뮬레이션 |
|---|---|
| ![책장](docs/images/shelf.png) | ![분류 시뮬레이션](docs/images/simulation.png) |

| 독서대 |
|---|
| ![독서대](docs/images/desk.png) |

## 설치

1. [릴리즈](https://github.com/resious71/Book-Shelf-Sorter/releases/latest)에서 `BookDen.exe`를 내려받습니다.
2. 원하는 폴더에 두고 실행합니다. 설치 과정이 없고 .NET을 따로 깔지 않아도 됩니다.

Windows 10(버전 2004 이상)이나 Windows 11의 64비트가 필요합니다. 실행은 Windows 11에서만 확인했습니다.

> 서명이 없는 프로그램이라 처음 실행할 때 "Windows의 PC 보호" 창이 나올 수 있습니다. 대처 방법은 [사용 설명서](docs/USER_GUIDE.md#1-준비와-첫-실행)에 있습니다. 내려받은 파일이 맞는지는 릴리즈에 적힌 SHA-256 값으로 확인할 수 있습니다.

## 사용법

1. **소스 폴더**(정리할 책)와 **대상 폴더**(정리한 책을 넣을 곳)를 고릅니다.
2. 처음이라면 **시뮬레이션** 탭에서 결과를 미리 봅니다.
3. **책 분류** 탭에서 **[바로 분류]**를 누르고 목록을 확인합니다. 틀린 장르는 바로 고칠 수 있습니다.
4. **[정리 실행]**을 누릅니다. 마음에 들지 않으면 **[되돌리기]**를 누릅니다.

화면 사진이 있는 자세한 설명은 앱의 **도움말** 탭에 있습니다.

## 파일 안전과 개인정보

- 기존 파일을 덮어쓰지 않습니다. 이름이 겹칠 때만 `책 [2].epub`처럼 번호를 붙입니다.
- 책을 자동으로 지우지 않습니다. 사용자가 골라 확인한 책만 휴지통으로 보냅니다.
- 책 본문은 밖으로 보내지 않습니다. 온라인 조회에는 ISBN, 제목, 저자만, AI에는 파일명, 제목, 저자만 보냅니다. 처음 쓸 때 동의를 받습니다.
- API 키는 이 PC에만 암호화해 저장하고 백업 파일에는 넣지 않습니다.

AI 분류는 사용자의 Claude API 키로 동작하며 **요금이 듭니다**. 앱에서 한 달 사용 한도를 정할 수 있습니다.

## 알아 둘 점

- 자동 분류는 틀릴 수 있습니다. 특히 파일에 장르나 ISBN이 없는 책은 미분류로 남거나 잘못 분류될 수 있으니, 옮기기 전에 목록을 확인해 주세요.
- 화면은 한국어만 지원합니다.
- DRM을 풀거나 형식을 바꾸거나 책 내용을 고치지 않습니다.

## 직접 빌드하기

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)가 필요합니다.

```powershell
git clone https://github.com/resious71/Book-Shelf-Sorter.git
cd Book-Shelf-Sorter
dotnet build
dotnet test
dotnet run --project src/BookShelfSorter.App -- --data-dir sandbox/data
```

실행 파일 만들기:

```powershell
dotnet publish src/BookShelfSorter.App -c Release -r win-x64
```

| 폴더 | 내용 |
|---|---|
| `src/BookShelfSorter.Core` | 분류, 계획, 이동, 통계 등 화면이 없는 기능 |
| `src/BookShelfSorter.App` | WPF 화면 |
| `tests` | 자동 테스트 |
| `docs` | [요구사항](docs/REQUIREMENTS.md), [설계](docs/DESIGN.md), [점검 결과](docs/ACCEPTANCE.md) |
| `tools/help-shots` | 도움말 화면 사진을 찍는 도구 |

## 참여하기

오류나 제안은 [Issues](https://github.com/resious71/Book-Shelf-Sorter/issues)에 남겨 주세요. 책 파일이나 API 키는 올리지 말아 주세요.

## 라이선스

[MIT 라이선스](LICENSE)로 공개합니다. 저작권 표시를 남기면 자유롭게 쓰고, 고치고, 배포할 수 있습니다. 함께 쓰는 오픈소스 라이브러리는 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)에 있습니다.
