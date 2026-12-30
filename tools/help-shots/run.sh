# 도움말 화면 사진을 모두 다시 찍는다. 앱을 먼저 빌드해 둔다. 사용자의 책이나 설정은 쓰지 않는다.
# 화면에 짧은 경로가 보이도록 시험용 폴더를 잠시 L: 드라이브로 연결한다.
cd "$(dirname "$0")/../.." || exit 1
only="$*"; D=L; R="sandbox/help"
[ -e "/$(echo $D | tr A-Z a-z)" ] && { echo "$D: 드라이브를 이미 쓰고 있습니다."; exit 1; }
rm -rf "$R"; python tools/help-shots/make_books.py "$R" "$D:" || exit 1
python tools/help-shots/make_reading.py "$R/읽을 책" || exit 1
subst "$D:" "$(cygpath -w "$PWD/$R")"
shot(){ timeout 100 powershell -NoProfile -ExecutionPolicy Bypass -File tools/help-shots/shots.ps1 "$1" "$D:" 2>&1 | sed "s/^/[$1] /"; }
want(){ [ -z "$only" ] || [[ " $only " == *" $1 "* ]]; }
for s in Start Settings; do want $s && shot $s & done; wait
want Work && shot Work # 콤보 상자는 다른 창이 앞으로 나오면 닫히므로 혼자 찍는다.
want Simulation && shot Simulation & want Shelf && shot Shelf & want Watch && shot Watch & wait
want Run && shot Run
want Desk && shot Desk
MSYS_NO_PATHCONV=1 subst "$D:" /D
