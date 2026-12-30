# Book Shelf Sorter

이북을 장르별로 분류해 정리하는 Windows 애플리케이션. 사용자와는 한국어로 대화한다.

## 기준 문서

- `docs/REQUIREMENTS.md`: 요구사항 R1~R103. 최종 기준이다.
- `docs/GENRES.md`: 기본 장르 목록.
- `docs/DESIGN.md`: 기술과 화면 설계(2026-12-25 승인). 이를 따르고, 바꿔야 하면 먼저 사용자에게 확인한다.
- `docs/PROGRESS.md`: 단계별 진행 상태와 다음 단계에 넘길 내용.
- `prompts/`: 단계별 작업 지시.

## 작업 방식

- 사용자가 "N번 진행해 주세요"라고 하면 `prompts/`에서 그 번호로 시작하는 파일을 읽고 그대로 진행한다.
- 시작 전에 `docs/PROGRESS.md`를 확인한다. 앞 단계가 끝나지 않았으면 알리고 확인을 받는다.
- 해당 번호의 범위만 구현한다. 뒤 단계의 기능은 미리 만들지 않는다.
- 요구사항이 모호하거나 서로 충돌하면 추측하지 말고 질문한다. 바뀐 요구사항은 `docs/REQUIREMENTS.md`에 먼저 반영한다.
- 끝나면 테스트와 앱 실행으로 확인하고, `docs/PROGRESS.md`를 갱신한 뒤 사용자가 직접 확인할 방법을 알려준다. 확인하지 못한 것은 그대로 밝힌다.
- 커밋은 사용자가 요청할 때만 한다.

## 기술과 명령

C# / .NET 10 / WPF. 화면이 없는 기능은 `src/BookShelfSorter.Core`, 화면은 `src/BookShelfSorter.App`, 테스트는 `tests/BookShelfSorter.Tests`에 둔다.

- 빌드: `dotnet build`
- 테스트: `dotnet test`
- 실행: `dotnet run --project src/BookShelfSorter.App -- --data-dir sandbox/data`
- 배포: `dotnet publish src/BookShelfSorter.App -c Release -r win-x64`
- `dotnet`을 찾지 못하면 `C:\Program Files\dotnet\dotnet.exe`를 쓴다.
- 개발과 테스트에서는 항상 `--data-dir`로 사용자의 실제 설정과 분리한다.

## 반드시 지킬 안전 규칙

- 사용자의 실제 이북 폴더로 테스트하지 않는다. 테스트가 직접 만든 임시 파일만 쓴다.
- 앱에서 파일을 옮기는 경로는 실제 작업 탭의 실행, 되돌리기와 책장에서 사용자가 골라 확인한 분류 이동(R83, 끌어다 놓기는 R92)과 시리즈 묶기(R90)·추가(R93)뿐이다. 파일을 지우는 경로는 사용자가 골라 확인한 중복(R78)이나 책(R82, R85)을 휴지통으로 보내는 것뿐이다. 시뮬레이션은 소스와 대상 폴더에 아무것도 쓰지 않는다(R43, R56).
- 옮기기 전에 작업 기록을 먼저 저장해, 중단되어도 이어서 하거나 되돌릴 수 있게 한다(R33, R40).
- 기존 파일을 덮어쓰지 않는다. 파일명은 R17의 예외 말고는 바꾸지 않는다.
- 책 본문을 외부로 보내지 않는다(R9).
- API 키를 코드, 로그, 설정 백업, 저장소에 남기지 않는다(R15, R65).
