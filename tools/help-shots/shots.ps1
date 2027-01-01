param([string]$Section,[string]$Drive='L:',[string]$Exe='')
# 사용법은 README.md에 있다.
$ErrorActionPreference='Stop'
$Base=Split-Path (Split-Path $PSScriptRoot)
$Out=Join-Path $Base 'src\BookShelfSorter.App\Assets\Help'
if(-not $Exe){$Exe=Join-Path $Base 'src\BookShelfSorter.App\bin\Debug\net10.0-windows10.0.19041.0\BookDen.exe'}
. "$PSScriptRoot\lib.ps1"
function B($n){In $root Button $n}
function DetailsOf($r){$l=@();foreach($n in '장르 적용','시리즈로 묶기'){$l+=In $r Button $n};$l}

function Do-Start{
 Snap 'start' $root @((In $root TabItem '책 분류'),(In $root ComboBox '소스 폴더'),(In $root ComboBox '대상 폴더'),(B '바로 분류'),(B '장르 관리'),(B '설정'))
 Snap 'folders' $root @((B '소스 폴더 찾기'),(B '대상 폴더 찾기')) @((In $root ComboBox '소스 폴더'),(In $root ComboBox '대상 폴더'),(B '소스 폴더 찾기'),(B '대상 폴더 찾기')) 46
}
function Do-Simulation{
 Tab $root '분류 시뮬레이션'
 Snap 'sim-start' $root @((In $root RadioButton '빠른 시뮬레이션'),(In $root RadioButton '전체 시뮬레이션'),(In $root ComboBox '범위'),(B '시뮬레이션 시작'))
 Press $root '시뮬레이션 시작';Wait-Status '시뮬레이션 완료'
 Snap 'sim-result' $root @((In $root Tree '정리 후 폴더'),(In $root DataGrid '책 목록'),(B '결과 저장'),(B 'CSV로 내보내기'),(B '책 분류로 보내기'))
}
function Do-Work{
 Press $root '바로 분류';Wait-Status '분류 완료'
 Snap 'work-list' $root @((In $root List '목록 필터'),(In $root Edit '책 검색'),(In $root DataGrid '책 목록'),(B '정리 실행'))
 Snap 'work-filters' $root @() @((In $root Edit '책 검색'),(In $root List '목록 필터')) 12
 Snap 'similar-notice' $root @((B '유사 중복 비교')) @((B '바로 분류'),(B '유사 중복 비교')) 14
 Snap 'run-bar' $root @((In $root RadioButton '이동'),(In $root RadioButton '복사'),(In $root CheckBox '분류된 책만'),(In $root CheckBox '비워진 폴더 삭제'),(B '나눠서 실행'),(B '정리 실행')) @((In $root RadioButton '이동'),(B '정리 실행')) 30
 Pick (Row '제목만 있는 책.epub');Combo $root '장르' '에세이·시';Combo $root '서브 장르' '에세이';Combo $root '세부 장르' '한국에세이'
 Snap 'edit-genre' $root @((Row '제목만 있는 책.epub'),(In $root ComboBox '장르'),(In $root ComboBox '서브 장르'),(In $root ComboBox '세부 장르'),(B '장르 적용'),(B '장르 목록 편집'))
 Press $root '장르 적용';Start-Sleep -Milliseconds 900
 Pick (Row '제목만 있는 책.epub');Snap 'edit-genre-done' $root @((Row '제목만 있는 책.epub'))
 Pick (Row '셜록 홈즈 1.epub')
 Snap 'edit-series' $root @((In $root Edit '시리즈 이름'),(B '시리즈로 묶기'),(B '시리즈에서 풀기'),(B '시리즈 이름 변경')) @((In $root Image '표지'),(B '시리즈 이름 변경'),(B '시리즈로 묶기'),(In $root ComboBox '장르'),(B '장르 목록 편집')) 24
 Pick (Row '운수 좋은 날.epub');PickMore (Row '홍길동전.epub');Snap 'make-series' $root @((Row '홍길동전.epub'),(B '고른 책 시리즈로 묶기'))
 Open $root '고른 책 시리즈로 묶기';$c=Win '시리즈로 묶기 - BookDen';Type-In $c '묶을 시리즈 이름' '한국 소설 모음';Snap 'make-series-name' $c @((In $c Edit '묶을 시리즈 이름'),(In $c Button '이 이름으로 묶기'));Press $c '취소'
 $a=Row '운수 좋은 날.epub';Pick $a;Snap 'delete-books' $root @((Row '운수 좋은 날.epub'),(B '고른 책 삭제'))
 Open $root '고른 책 삭제';$c=Win '고른 책을 휴지통으로 보낼까요?';Snap 'delete-confirm' $c @((In $c Button '휴지통으로 보내기'));Press $c '취소'
 Open $root '중복 삭제';$w=Win '중복 골라 삭제 - BookDen';$x=$w.FindFirst('Descendants',(Cond ControlType $CT::ListItem)).FindFirst('Descendants',(Cond ControlType $CT::CheckBox));$x.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle();Start-Sleep -Milliseconds 400
 Snap 'duplicates' $w @($x,(In $w CheckBox '모두 고르기'),(In $w Button '고른 책 삭제'))
 $w.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close();Start-Sleep -Milliseconds 700
 Open $root '유사 중복 비교';$w=Win '유사 중복 비교 - BookDen'
 Snap 'similar' $w @(@((In $w RadioButton '정리'),(In $w RadioButton '중복 폴더로'),(In $w RadioButton '지금 위치에 두기')),(In $w Button '고른 내용 적용'))
 $w.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close();Start-Sleep -Milliseconds 500
 $b=B '재분류';$b.SetFocus();$b.GetCurrentPattern($InvokeP::Pattern).Invoke();Start-Sleep -Milliseconds 900
 Snap 'reclassify-menu' $root @() @((B '바로 분류'),(B '재분류'),(In $root DataGrid '책 목록')) 14 -popup
}
function Do-Settings{
 Open $root '장르 관리';$w=Win '설정 - BookDen'
 Snap 'genres' $w @((In $w List '장르 목록'),(In $w Edit '장르 이름'),(In $w Button '장르 추가'),(In $w Button '장르 이름 바꾸기'),(In $w Button '장르 삭제'),(In $w Button '장르 위로'))
 Type-In $w '장르 이름' '웹툰';Press $w '장르 추가'
 Snap 'genre-add' $w @((In $w Edit '장르 이름'),(In $w Button '장르 추가'),(Item (In $w List '장르 목록') '웹툰'))
 Type-In $w '서브 장르 이름' '학원물';Press $w '서브 장르 추가';Type-In $w '서브 장르 이름' '판타지 웹툰';Press $w '서브 장르 추가'
 Snap 'subgenre-add' $w @((Item (In $w List '장르 목록') '웹툰'),(In $w Edit '서브 장르 이름'),(In $w Button '서브 장르 추가'),(In $w Button '저장'))
 Type-In $w '세부 장르 이름' '게임 웹툰';Press $w '세부 장르 추가'
 Snap 'detail-add' $w @((Item (In $w List '서브 장르 목록') '판타지 웹툰'),(In $w Edit '세부 장르 이름'),(In $w Button '세부 장르 추가'),(In $w Button '저장'))
 Pick (Item (In $w List '장르 목록') '어린이');Type-In $w '장르 이름' '어린이·청소년';Press $w '장르 이름 바꾸기'
 Snap 'genre-rename' $w @((Item (In $w List '장르 목록') '어린이·청소년'),(In $w Edit '장르 이름'),(In $w Button '장르 이름 바꾸기'),(Id $w 'GenreNote'))
 Pick (Item (In $w List '장르 목록') '만화');Press $w '장르 삭제'
 Snap 'genre-remove' $w @((In $w Button '장르 삭제'),(Id $w 'GenreNote'))
 Tab $w '분류 규칙';Snap 'rules' $w @((In $w ComboBox '규칙 종류'),(In $w Edit '저자나 키워드'),(In $w ComboBox '규칙의 장르'),(In $w Button '규칙 추가'),(In $w List '규칙 목록'))
 Tab $w '일반';Snap 'general' $w
 Tab $w '온라인 조회';Snap 'online' $w @((In $w Button '온라인 도서 정보 사용'),(In $w Button '국립중앙도서관 사용'),(In $w Button '국립중앙도서관 키 신청'))
 Tab $w 'AI';Snap 'ai' $w @((In $w Button 'AI 분류 사용'),(In $w Button 'Claude API 키 만들기'),(In $w Edit 'Claude API 키'),(In $w ComboBox 'AI 모델'),(In $w Edit '한 달 사용 한도'))
 Tab $w '폴더 감시';Snap 'watch' $w @((In $w Button '소스 폴더 감시'),(In $w Button '저장'))
 Tab $w '백업·복원';Snap 'backup' $w @((In $w Button '백업 저장'),(In $w Button '백업 불러오기'))
 Open $w '백업 저장';[Shots]::Dialog($p.Id,"$Drive\backup.json");Start-Sleep 1
 Press $w '취소';Open $root '장르 관리';$w=Win '설정 - BookDen';Type-In $w '장르 이름' '웹툰';Press $w '장르 추가';Press $w '저장'
 Open $root '설정';$w=Win '설정 - BookDen';Tab $w '백업·복원';Open $w '백업 불러오기';[Shots]::Dialog($p.Id,"$Drive\backup.json")
 $c=Win '이 백업으로 복원할까요?';Snap 'restore' $c @((In $c Button '복원'));Press $c '취소';Press $w '취소'
}
# 책을 옮기는 부분이라 마지막에 혼자 찍는다.
function Do-Run{
 Press $root '바로 분류';Wait-Status '분류 완료'
 Open $root '나눠서 실행';$c=Win '책을 옮길까요?';Press $c '이동 실행';Wait-Status '정리가 끝났'
 Snap 'result' $root @((B '통계에서 자세히 보기'),(B '목록으로'),(B '되돌리기'),(B '작업 기록'))
 Snap 'remaining' $root @((B '이어서 정리'),(B '남은 목록 지우기')) @((Id $root 'Remaining'),(B '되돌리기'),(B '이어서 정리'),(B '남은 목록 지우기')) 14
 Open $root '되돌리기';$c=Win '마지막 작업을 되돌릴까요?';Snap 'undo' $c @((In $c Button '되돌리기'));Press $c '되돌리기';Wait-Status '되돌렸|되돌리기'
 if(-not (B '바로 분류')){Press $root '목록으로'};Press $root '바로 분류';Wait-Status '분류 완료'
 Open $root '정리 실행';$c=Win '책을 옮길까요?';Snap 'run-confirm' $c @((In $c Button '이동 실행'));Press $c '이동 실행';Wait-Status '정리가 끝났'
 Open $root '작업 기록';$w=Win '작업 기록 - BookDen';Snap 'history' $w @((In $w List '작업 목록'),(In $w DataGrid '파일별 기록'))
 $w.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close();Start-Sleep -Milliseconds 500
 Tab $root '통계';Chip '통계 화면' '실행 결과';Snap 'stats-result' $root @((In $root List '통계 화면'),(In $root ComboBox '통계를 볼 작업'),(In $root List '통계 종류'))
 Chip '통계 화면' '서재';Wait-Status '서재';Snap 'stats-library' $root @((In $root List '통계 종류'),(In $root Custom '통계 차트'),(In $root DataGrid '통계 표'),(In $root DataGrid '통계 책 목록'))
 Chip '통계 종류' '시리즈';(In $root CheckBox '빠진 권만 보기').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle();Start-Sleep -Milliseconds 900;Snap 'stats-missing' $root @((In $root CheckBox '빠진 권만 보기'),(Row '삼국지' (In $root DataGrid '통계 표')))
 (In $root CheckBox '빠진 권만 보기').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle();Type-In $root '통계 책 검색' '셜록';Start-Sleep -Milliseconds 600;Snap 'stats-search' $root @((In $root Edit '통계 책 검색'),(In $root DataGrid '통계 책 목록'),(B '통계를 CSV로 내보내기'))
}
function Do-Shelf{
 Tab $root '책장';$t=[Diagnostics.Stopwatch]::StartNew();while(-not (In $root Button '삼국지 시리즈 6권') -and $t.Elapsed.TotalSeconds -lt 20){Start-Sleep -Milliseconds 300};Start-Sleep 2
 Snap 'shelf' $root @((B '책장 폴더 고르기'),(In $root List '장르 탭'),(In $root Tree '책장 폴더'),(In $root Edit '책장 검색'),(B '삼국지 시리즈 6권'),(B '책 정보 고정'),(In $root ComboBox '책장 정렬'))
 Press $root '삼국지 시리즈 6권';Start-Sleep 1;Snap 'shelf-stack' $root @((B '상위 폴더'),(B '삼국지 1권'))
 Press $root '삼국지 1권';Combo $root '옮길 장르' '만화';Combo $root '옮길 서브 장르' '교양·역사만화'
 Snap 'shelf-move' $root @((B '삼국지 1권'),@((In $root ComboBox '옮길 장르'),(In $root ComboBox '옮길 서브 장르'),(In $root ComboBox '옮길 세부 장르')),(B '이 분류로 이동'))
 Open $root '이 분류로 이동';$c=Win '고른 책을 옮길까요?';Snap 'shelf-move-confirm' $c @((In $c Button '이동'));Press $c '취소'
 Press $root '삼국지 2권';Snap 'shelf-delete' $root @((B '삼국지 2권'),(B '책장 책 삭제'))
 Chip '장르 탭' '미분류';Start-Sleep 1;Press $root '백범일지'
 Snap 'shelf-add-series' $root @((B '백범일지'),(B '책장 시리즈에 추가'))
 Open $root '책장 시리즈에 추가';$c=Win '시리즈에 추가 - BookDen';Pick (Item (In $c List '시리즈 목록') '삼국지, 소설 › 고전 › 동양고전');Snap 'shelf-add-series-pick' $c @((In $c Edit '시리즈 검색'),(In $c List '시리즈 목록'),(In $c Button '이 시리즈에 추가'));Press $c '취소'
 CtrlPress $root '알 수 없는 책'
 Snap 'shelf-series' $root @((B '백범일지'),(B '책장 시리즈로 묶기'))
 Open $root '책장 시리즈로 묶기';$c=Win '시리즈로 묶기 - BookDen';Type-In $c '묶을 시리즈 이름' '나의 기록';Combo $c '시리즈 장르' '역사';Snap 'shelf-series-name' $c @((In $c Edit '묶을 시리즈 이름'),@((In $c ComboBox '시리즈 장르'),(In $c ComboBox '시리즈 서브 장르'),(In $c ComboBox '시리즈 세부 장르')),(In $c Button '이 이름으로 묶기'));Press $c '취소'
 Chip '장르 탭' '전체';Start-Sleep 1
 Pick (In (In $root Tree '책장 폴더') TreeItem '소설');Pick (In (In $root Tree '책장 폴더') TreeItem '판타지');Start-Sleep -Milliseconds 700;Pick (In (In $root Tree '책장 폴더') TreeItem '정통 판타지');Start-Sleep 1
 Snap 'shelf-folder' $root @((In (In $root Tree '책장 폴더') TreeItem '정통 판타지'),(Id $root 'ShelfPlace'),(B '상위 폴더'))
 Chip '장르 탭' '소설';Type-In $root '책장 검색' '삼국지 2';Start-Sleep 1;Press $root '삼국지 2권';Start-Sleep 1
 Snap 'shelf-search' $root @((In (In $root List '장르 탭') ListItem '소설'),(In $root Edit '책장 검색'),(In $root Tree '책장 폴더'),(B '책장 책 열기'))
}
function Read-Book($n){
 Tab $root '책장';Type-In $root '책장 검색' $n;Start-Sleep -Milliseconds 1200;Press $root $n
 Press $root '책장 책 열기';$t=[Diagnostics.Stopwatch]::StartNew();while(-not (Id $root 'DeskPlace').Current.Name -and $t.Elapsed.TotalSeconds -lt 20){Start-Sleep -Milliseconds 200};Start-Sleep 1
}
function Do-Desk{
 Tab $root '책장';$t=[Diagnostics.Stopwatch]::StartNew();while(-not (In $root Button '느린 우체국') -and $t.Elapsed.TotalSeconds -lt 10){Start-Sleep -Milliseconds 300}
 foreach($n in '겨울 정원','종이배 축제','고래 만화','느린 우체국','등대섬 이야기'){Read-Book $n;Press $root '책 덮기'}
 python "$PSScriptRoot\seed_desk.py" "$Drive\data5\data.sqlite"
 Read-Book '등대섬 이야기';Press $root '보기 설정';Combo $root '쪽 보기' '두 쪽';Press $root '보기 설정';Start-Sleep 1
 Snap 'desk-read' $root @((B '책 덮기'),@((B '목차'),(B '보기 설정')),(B '책갈피'),(In $root Slider '읽는 위치'),@((B '뒤쪽으로')))
 (B '뒤쪽으로').GetCurrentPattern($InvokeP::Pattern).Invoke();Start-Sleep -Milliseconds 150;Snap 'desk-turn';Start-Sleep 1
 Press $root '보기 설정';Combo $root '쪽 보기' '한 쪽';Start-Sleep 1
 Snap 'desk-view' $root @((In $root ComboBox '배경'),(In $root ComboBox '쪽 보기'),(In $root Button '책장 넘김 효과'),@((B '글자 작게'),(B '글자 크게')))
 Press $root '책갈피와 형광펜';Pick ((In $root List '책갈피와 형광펜 목록').FindAll('Descendants',(Cond ControlType $CT::ListItem))[0]);Start-Sleep 1
 Press $root '형광펜 도구';Start-Sleep -Milliseconds 500
 Snap 'desk-marks' $root @((In $root List '책갈피와 형광펜 목록'),(B '표시 지우기'),@((B '형광펜 도구'),(B '지우개 도구')))
 Press $root '형광펜 도구'
 Press $root '책에서 찾기';Type-In $root '찾을 글' '작은 불빛';Press $root '찾기 시작';Start-Sleep 2;Pick ((In $root List '찾은 곳').FindAll('Descendants',(Cond ControlType $CT::ListItem))[1]);Start-Sleep 1
 Snap 'desk-search' $root @((In $root Edit '찾을 글'),(In $root List '찾은 곳'),(B '읽던 곳으로 돌아가기'))
 Press $root '책 덮기';Start-Sleep 1
 Combo $root '하루 목표' '하루 30분';Combo $root '한 해 목표' '한 해 24권';Start-Sleep 1
 Snap 'desk' $root @(@((In $root TabItem '읽는 중'),(In $root TabItem '독서 통계')),(B '등대섬 이야기 이어 읽기'),(B '등대섬 이야기 다 읽음으로 바꾸기'),@((In $root ComboBox '하루 목표'),(In $root ComboBox '한 해 목표')))
 Tab $root '읽은 이력';Start-Sleep 1;Pick ((In $root DataGrid '읽은 이력').FindFirst('Descendants',(Cond ControlType $CT::DataItem)));Start-Sleep 1
 Snap 'desk-history' $root @((In $root DataGrid '읽은 이력'),(@(In $root Text '날짜별 기록')+@($root.FindAll('Descendants',(Cond ControlType $CT::Text))|?{$_.Current.Name -match '% → '})),(B '기록 지우기'))
 Tab $root '독서 통계';Start-Sleep 1;$range=In $root List '통계 기간'
 $texts={param($re)@($root.FindAll('Descendants',(Cond ControlType $CT::Text))|?{$_.Current.Name -match $re -and -not $_.Current.IsOffscreen})}
 Snap 'desk-stats' $root @($range,@((& $texts '^(읽은 시간|읽은 날|이어서 읽은 날|읽은 책|남긴 표시)$')),@((& $texts '^(날짜별 읽은 시간|요일별 읽은 시간)$')))
 [Shots]::Resize($h,[Shots]::Width($h),1420);Start-Sleep 1
 $root.FindFirst('Descendants',(Cond AutomationId 'Scroller')).GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1,100);Start-Sleep 1
 Snap 'desk-stats-more' $root @((In $root List '많이 읽은 순서의 기준'),@((& $texts '^다 읽을 때까지')),@((& $texts '^독서 달력')),@((& $texts '^다 읽은 책 \(')))
}
function Do-Watch{
 $src=Join-Path "$Drive\" '내려받은 책';$more=Join-Path "$Drive\" '새 책'
 Get-ChildItem $more|%{Copy-Item $_.FullName $src}
 $t=[Diagnostics.Stopwatch]::StartNew();while(-not (B '새 책 보기') -and $t.Elapsed.TotalSeconds -lt 40){Start-Sleep -Milliseconds 300}
 Snap 'new-books' $root @((B '새 책 보기'),(Id $root 'WatchText'))
 Press $root '새 책 보기';Wait-Status '새 책 분류 완료';Snap 'new-books-list' $root @((In $root DataGrid '책 목록'))
 Get-ChildItem $more|%{Remove-Item (Join-Path $src $_.Name)}
}
$data=@{Start='data2';Simulation='data2';Shelf='data4'}[$Section]
if($Section -eq 'Work'){$data='data'};if($Section -eq 'Settings'){$data='data4'};if($Section -eq 'Run'){$data='data'};if($Section -eq 'Watch'){$data='data3'};if($Section -eq 'Desk'){$data='data5'}
Start-App $Exe (Join-Path "$Drive\" $data)
try{& "Do-$Section"}catch{"실패: $_ ($($_.InvocationInfo.ScriptLineNumber)줄)"}finally{if($Section -eq 'Watch'){$p.Kill()}else{Stop-App}}
