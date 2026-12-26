# 도움말 사진 찍기

도움말 탭의 글은 `src/BookShelfSorter.App/Assets/Help/help.md`, 사진은 같은 폴더의 PNG다. 화면이 바뀌면 사진을 다시 찍는다(R70).

```
dotnet build
MSYS_NO_PATHCONV=1 bash tools/help-shots/run.sh              # 전체, 약 1분 30초
MSYS_NO_PATHCONV=1 bash tools/help-shots/run.sh Work Run     # 일부만
```

- 구역: Start, Simulation, Work, Settings, Watch, Run. 어떤 사진을 찍는지는 `shots.ps1`에 있다.
- `sandbox/help`에 가짜 책을 만들고 잠시 `L:` 드라이브로 연결한다. 사용자의 책과 설정은 쓰지 않는다. `L:`을 이미 쓰고 있으면 멈춘다.
- 찍는 동안 앱 창이 열렸다 닫힌다. 밝은 테마, 배율 150%에서 찍는다.
- 사진의 주황 번호는 `Snap`에 넘긴 순서이고, `help.md`의 `(1) (2)`와 맞아야 한다. 번호가 이어지는지와 사진이 모두 있는지는 `HelpTests`가 확인한다. 뜻이 맞는지는 눈으로 확인한다.
- `.ps1` 파일은 UTF-8 BOM으로 저장한다.

`help.md`의 표시: `##` 묶음, `# 제목 | 아이콘` 주제, `###` 소제목, `(1)` 사진 번호 설명, `1.` 순서, `-` 목록, `>` 도움말, `!` 주의, `![설명](사진 이름)`.
