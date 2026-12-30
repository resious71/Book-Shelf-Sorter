"""도움말 화면을 찍을 때 쓰는 시험용 책을 만든다. 인자: 만들 폴더. 이미 있는 폴더에는 만들지 않는다."""
import json, os, shutil, struct, sys, time, zipfile, zlib

root = os.path.abspath(sys.argv[1])
if os.path.exists(root):
    sys.exit(f"이미 있는 폴더입니다: {root}")
SRC, DST = os.path.join(root, "내려받은 책"), os.path.join(root, "정리한 책")


def cover(color):
    c = bytes.fromhex(color)
    w, h = 300, 420
    light = bytes(min(255, x + 110) for x in c)
    row = lambda y: b"".join(light if 14 <= x < 18 or 60 < x < 240 and (90 < y < 100 or 118 < y < 124) or (x - 150) ** 2 + (y - 270) ** 2 < 2500 else c for x in range(w))
    chunk = lambda n, d: struct.pack(">I", len(d)) + n + d + struct.pack(">I", zlib.crc32(n + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(b"".join(b"\0" + row(y) for y in range(h)))) + chunk(b"IEND", b"")


def book(folder, name, title=None, author="", genre="", color="3b5a7a", extra=0, date="2025-03-02"):
    path = os.path.join(folder, name + ".epub")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    title = title or os.path.basename(name)
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("mimetype", "application/epub+zip")
        z.writestr("META-INF/container.xml", '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="c.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
        meta = f"<dc:title>{title}</dc:title>" + (f"<dc:creator>{author}</dc:creator>" if author else "") + (f"<dc:subject>{genre}</dc:subject>" if genre else "")
        z.writestr("c.png", cover(color))
        z.writestr("c.opf", f'<package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/">{meta}<meta name="cover" content="cv"/></metadata><manifest><item id="cv" href="c.png" media-type="image/png" properties="cover-image"/><item id="t" href="t.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="t"/></spine></package>')
        z.writestr("t.xhtml", f'<html xmlns="http://www.w3.org/1999/xhtml"><head><title/></head><body><p>{title}{author}{color}</p></body></html>')
        z.writestr("body.bin", os.urandom(200_000 + extra))
    t = time.mktime(time.strptime(date, "%Y-%m-%d"))
    os.utime(path, (t, t))
    return path


for i in (1, 2, 3):
    book(SRC, f"셜록 홈즈 {i}", author="코난 도일", genre="추리소설", color="4a3b6b")
for i in (1, 2):
    book(SRC, f"해저 2만리 {i}권", author="쥘 베른", genre="SF", color="1f5f73")
book(SRC, "홍길동전", author="허균", genre="고전", color="7a3b3b")
book(SRC, "이상한 나라의 앨리스", author="루이스 캐럴", genre="판타지", color="3a7a55")
book(SRC, "메밀꽃 필 무렵", author="이효석", genre="한국소설", color="8a7a3a")
book(SRC, "운수 좋은 날", author="현진건", genre="한국소설", color="6b5a4a")
book(SRC, "하늘과 바람과 별과 시", author="윤동주", genre="시", color="27406b")
book(SRC, "난중일기", author="이순신", genre="한국사", color="7a4a2b")
book(SRC, "종의 기원", author="찰스 다윈", genre="생명과학", color="3f6b3a")
book(SRC, "국부론", author="애덤 스미스", genre="경제", color="5a5a6b")
book(SRC, "우리 집 밥상", author="김하나", genre="요리", color="b0603a")
book(SRC, "제주 걷기 여행", author="박세찌", genre="여행", color="2f8a8a", date="2023-05-01")
book(SRC, "개정판/제주 걷기 여행", author="박세찌", genre="여행", color="2f6a9a", extra=60_000, date="2025-06-10")
shutil.copy2(os.path.join(SRC, "국부론.epub"), os.path.join(SRC, "개정판", "국부론.epub"))
book(SRC, "제목만 있는 책")
book(SRC, "이름 모를 원고")


def pdf(folder, name, pages=60):
    """글자가 없는 빈 쪽만 있는 PDF."""
    objects = [b"<</Type/Catalog/Pages 2 0 R>>", b"<</Type/Pages/Count %d/Kids[%s]>>" % (pages, b" ".join(b"%d 0 R" % (i + 3) for i in range(pages)))]
    objects += [b"<</Type/Page/Parent 2 0 R/MediaBox[0 0 420 595]>>"] * pages
    data, offsets = b"%PDF-1.4\n%" + name.encode("unicode_escape") + b"\n", []  # 책마다 내용이 달라야 중복으로 보지 않는다.
    for i, body in enumerate(objects):
        offsets.append(len(data))
        data += b"%d 0 obj%sendobj\n" % (i + 1, body)
    start = len(data)
    data += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1) + b"".join(b"%010d 00000 n \n" % x for x in offsets)
    data += b"trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF" % (len(objects) + 1, start)
    save(folder, name + ".pdf", data)


def comic(folder, name, color):
    path = save(folder, name + ".cbz", b"")
    with zipfile.ZipFile(path, "w") as z:
        for i in range(1, 9):
            z.writestr(f"{i:03}.png", cover(color))


def save(folder, name, data):
    path = os.path.join(folder, name)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)
    return path


pdf(SRC, "메밀꽃 필 무렵")
pdf(DST, "인문/철학/동양철학/논어")
pdf(DST, "소설/고전/동양고전/삼국지/삼국지 2권")
comic(DST, "만화/교양·역사만화/기타/그림으로 보는 세계사", "a0522d")
broken = os.path.join(SRC, "열리지 않는 책.epub")
open(broken, "wb").close()
os.utime(broken, (1.7e9, 1.7e9))

for i in (1, 2, 4, 5, 7):
    book(DST, f"소설/고전/동양고전/삼국지/삼국지 {i}권", author="나관중", genre="고전", color="6b2f2f")
for i in (1, 2, 3):
    book(DST, f"소설/판타지/정통 판타지/오즈의 마법사/오즈의 마법사 {i}", author="프랭크 바움", genre="판타지", color="2f7a4a")
book(DST, "소설/공포/기타/지킬 박사와 하이드", author="스티븐슨", genre="공포", color="33333f")
book(DST, "소설/SF/기타/타임머신", author="허버트 웰스", genre="SF", color="4a5a8a")
book(DST, "인문/철학/동양철학/논어", author="공자", genre="철학", color="7a6a4a")
book(DST, "과학/물리/기타/작은 아씨들", author="루이자 올컷", genre="외국소설", color="9a5a7a")
book(DST, "미분류/백범일지", author="김구", genre="한국사", color="5a4a3a")
book(DST, "미분류/알 수 없는 책")

for i, (title, author, genre) in enumerate((("별 헤는 밤", "윤동주", "시"), ("80일간의 세계 일주", "쥘 베른", "외국소설"), ("동의보감", "허준", "의학"))):
    book(os.path.join(root, "새 책"), title, author=author, genre=genre, color=("2f4f7a", "7a5a2f", "4a6b4a")[i])

for name in ("data", "data2", "data3", "data4", "data5"):
    os.makedirs(os.path.join(root, name))
    rules = [{"Kind": "Author", "Text": "김용", "Genre": "소설", "SubGenre": "무협"}, {"Kind": "Keyword", "Text": "레시피", "Genre": "취미·실용", "SubGenre": "요리"}]
    with open(os.path.join(root, name, "settings.json"), "w", encoding="utf-8") as f:
        json.dump({"Source": sys.argv[2] + "\\내려받은 책", "Target": sys.argv[2] + ("\\읽을 책" if name == "data5" else "\\정리한 책"), "Rules": rules, "WatchSource": name == "data3"}, f, ensure_ascii=False)
