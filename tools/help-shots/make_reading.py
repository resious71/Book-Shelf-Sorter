"""독서대를 시험하고 도움말 사진을 찍을 책을 만든다. 글은 모두 이 파일에서 지어낸 것이다.
사용법: python make_reading.py <폴더>   (PDF는 Windows에 들어 있는 Edge로 만든다)"""
import base64, os, random, struct, subprocess, sys, tempfile, zipfile, zlib

root = os.path.abspath(sys.argv[1])
os.makedirs(root, exist_ok=True)
rnd = random.Random(7)

WHO = ["등대지기", "우체부", "제빵사", "사서", "뱃사공", "시계공", "정원사", "화가"]
WHAT = ["낡은 지도를 펼쳐 놓고 오래 들여다보았다", "창밖의 바다를 말없이 바라보았다", "찻잔을 두 손으로 감싸 쥐었다", "마당에 떨어진 잎을 한 장씩 주워 모았다", "종이배를 접어 물 위에 띄웠다", "잠든 고양이의 등을 가만히 쓸어 주었다", "오래된 편지를 다시 접어 서랍에 넣었다"]
WHEN = ["아침 안개가 걷힐 무렵", "해가 기울기 시작하자", "첫 종소리가 울리고 나서", "비가 그친 뒤", "저녁상을 물린 다음", "바람이 잦아들 때쯤"]
SAID = ["“서두르지 않아도 괜찮아요. 길은 도망가지 않으니까요.”", "“이 이야기의 끝을 아는 사람은 아무도 없지요.”", "“바다는 늘 같은 자리에 있는데 우리는 매일 다른 바다를 봅니다.”", "“작은 불빛 하나면 배 한 척은 돌아올 수 있어요.”"]
MORE = ["그 모습은 마치 오래전에 잃어버린 물건을 찾는 사람 같았다.", "아무도 그 까닭을 묻지 않았고, 물을 필요도 없었다.", "마을 사람들은 그런 날을 느린 날이라고 불렀다.", "먼 곳에서 뱃고동 소리가 한 번 길게 울렸다.", "벽에 걸린 시계는 여전히 십 분 늦게 가고 있었다.", "문득 어린 시절의 여름이 떠올라 저도 모르게 웃음이 났다."]


def paragraph():
    text = " ".join(f"{rnd.choice(WHEN)} {rnd.choice(WHO)}는 {rnd.choice(WHAT)}. {rnd.choice(MORE)}" for _ in range(rnd.randint(1, 3)))
    return text + (" " + rnd.choice(SAID) if rnd.random() < .4 else "")


def png(w, h, paint):
    chunk = lambda n, d: struct.pack(">I", len(d)) + n + d + struct.pack(">I", zlib.crc32(n + d))
    rows = b"".join(b"\0" + bytes(v for x in range(w) for v in paint(x, y)) for y in range(h))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def sea(night=False):
    sky, water, sand = ((28, 36, 74), (18, 54, 84), (92, 82, 70)) if night else ((190, 222, 240), (74, 140, 170), (232, 214, 170))
    def paint(x, y):
        if (x - 300) ** 2 + (y - 70) ** 2 < 900: return (250, 240, 190)
        if 90 < x < 116 and 60 < y < 175: return (245, 245, 245) if (y // 18) % 2 else (200, 70, 60)
        return sky if y < 130 else water if y < 200 + (x % 40) // 8 else sand
    return png(400, 260, paint)


COVER = png(300, 420, lambda x, y: (245, 240, 220) if 40 < x < 260 and (70 < y < 78 or 130 < y < 134) or (x - 150) ** 2 + (y - 270) ** 2 < 2600 else (38, 84, 110) if y < 330 else (24, 56, 78))
TITLES = ["안개 속의 섬", "느린 우체국", "빵 굽는 새벽", "도서관의 고래", "시계탑의 비밀", "종이배 축제", "겨울 정원", "마지막 등불"]


def epub(name, title, author):
    pages, nav, ncx = [], [], []
    for i, heading in enumerate(TITLES, 1):
        body = [f'<h1 id="top">{i}. {heading}</h1>']
        for part in range(1, 4):
            if part > 1: body.append(f'<h2 id="s{part}">{"둘째" if part == 2 else "셋째"} 이야기</h2>')
            body += [f"<p>{paragraph()}</p>" for _ in range(rnd.randint(7, 11))]
            if i == 1 and part == 1: body.insert(4, '<p>섬에는 오래된 등대가 하나 있었다.<a id="r1" href="notes.xhtml#n1">[1]</a> 등대의 역사는 <a href="https://example.com/lighthouse">이 누리집</a>에도 적혀 있다.</p>')
            if part == 2 and i % 2: body.append(f'<figure><img src="../img/{"night" if i % 4 == 3 else "day"}.png" alt="바다"/><figcaption>섬에서 본 바다</figcaption></figure>')
        # 막아야 하는 것들: 스크립트, 외부 그림, 외부 글꼴
        body.append('<script>document.title="뚫림";parent.document.body.innerHTML="뚫림"</script><img src="https://example.com/track.png" alt="" onerror="parent.leaked=1"/>')
        pages.append((f"text/c{i}.xhtml", f'<html xmlns="http://www.w3.org/1999/xhtml"><head><title/><link rel="stylesheet" href="../style.css"/></head><body>{"".join(body)}</body></html>'))
        nav.append(f'<li><a href="text/c{i}.xhtml">{i}. {heading}</a><ol><li><a href="text/c{i}.xhtml#s2">둘째 이야기</a></li><li><a href="text/c{i}.xhtml#s3">셋째 이야기</a></li></ol></li>')
    pages.append(("text/notes.xhtml", '<html xmlns="http://www.w3.org/1999/xhtml"><head><title/></head><body><h1>주석</h1><p id="n1"><a href="c1.xhtml#r1">[1]</a> 섬 이름은 지어낸 것이다.</p></body></html>'))
    items = "".join(f'<item id="p{i}" href="{x}" media-type="application/xhtml+xml"/>' for i, (x, _) in enumerate(pages))
    with zipfile.ZipFile(os.path.join(root, name), "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("mimetype", "application/epub+zip")
        z.writestr("META-INF/container.xml", '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="OPS/book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
        z.writestr("OPS/book.opf", f'<package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{title}</dc:title><dc:creator>{author}</dc:creator><dc:subject>한국소설</dc:subject><dc:language>ko</dc:language><meta name="cover" content="cv"/></metadata><manifest><item id="cv" href="img/cover.png" media-type="image/png" properties="cover-image"/><item id="cp" href="text/cover.xhtml" media-type="application/xhtml+xml"/><item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/><item id="css" href="style.css" media-type="text/css"/><item id="d" href="img/day.png" media-type="image/png"/><item id="n" href="img/night.png" media-type="image/png"/>{items}</manifest><spine><itemref idref="cp"/>{"".join(f"<itemref idref=\'p{i}\'/>" for i in range(len(pages)))}</spine></package>')
        z.writestr("OPS/nav.xhtml", f'<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol>{"".join(nav)}</ol></nav></body></html>')
        z.writestr("OPS/style.css", "@import url(https://example.com/font.css);body{font-family:serif;line-height:1.75}h1{font-size:1.5em;text-align:center;margin:2em 0 2.5em}h2{font-size:1.15em;margin:2em 0 1em}p{margin:0 0 .2em;text-indent:1em;text-align:justify}figure{margin:1.5em 0;text-align:center}figcaption{font-size:.85em}")
        z.writestr("OPS/text/cover.xhtml", '<html xmlns="http://www.w3.org/1999/xhtml"><head><title/></head><body><div style="text-align:center"><img src="../img/cover.png" alt="표지"/></div></body></html>')
        z.writestr("OPS/img/cover.png", COVER)
        z.writestr("OPS/img/day.png", sea())
        z.writestr("OPS/img/night.png", sea(True))
        for path, text in pages: z.writestr("OPS/" + path, text)


def pdf(name, title, count=12):
    body = f"<h1 style='margin-top:35%;text-align:center'>{title}</h1>"
    for i in range(1, count):
        body += f"<h2 style='page-break-before:always'>{i}장 {TITLES[(i - 1) % len(TITLES)]}</h2>" + "".join(f"<p>{paragraph()}</p>" for _ in range(6))
        if i % 3 == 1: body += f"<p style='text-align:center'><img width=300 src='data:image/png;base64,{base64.b64encode(sea(i % 2 == 0)).decode()}'></p>"
    page = os.path.join(tempfile.mkdtemp(), "a.html")
    with open(page, "w", encoding="utf-8") as f:
        f.write(f"<meta charset=utf-8><title>{title}</title><style>@page{{size:A5;margin:16mm}}body{{font:11pt/1.8 'Malgun Gothic'}}</style>{body}")
    edge = next(x for x in (os.path.join(os.environ[k], r"Microsoft\Edge\Application\msedge.exe") for k in ("ProgramFiles(x86)", "ProgramFiles")) if os.path.exists(x))
    subprocess.run([edge, "--headless", "--disable-gpu", f"--user-data-dir={tempfile.mkdtemp()}", "--no-pdf-header-footer", "--generate-pdf-document-outline", f"--print-to-pdf={os.path.join(root, name)}", page], check=True, capture_output=True, timeout=90)


def comic(name, count=9, manga=False):
    DIGIT = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001", "111100111001111", "111100111101111", "111001010010010", "111101111101111", "111101111001111"]
    with zipfile.ZipFile(os.path.join(root, name), "w") as z:
        for i in range(1, count + 1):
            tone = [(250, 228, 214), (222, 238, 250), (228, 246, 226), (244, 230, 250)]
            def paint(x, y):
                if x < 14 or x > 385 or y < 14 or y > 545 or abs(y - 200) < 5 or abs(y - 380) < 5 or y > 380 and abs(x - 200) < 5: return (255, 255, 255)
                if 170 <= x < 230 and 40 <= y < 140: return (60, 60, 60) if DIGIT[i % 10][((y - 40) // 20) * 3 + (x - 170) // 20] == "1" else tone[i % 4]
                panel = 0 if y < 200 else 1 if y < 380 else 2 + (x > 200)
                return (90, 110, 140) if panel == 1 and (x - 60 - i * 25) ** 2 + (y - 290) ** 2 < 1600 else tone[(i + panel) % 4]
            z.writestr(f"{i:03}.png", png(400, 560, paint))
        if manga: z.writestr("ComicInfo.xml", "<ComicInfo><Manga>YesAndRightToLeft</Manga></ComicInfo>")


def txt(name):
    lines = []
    for i, heading in enumerate(TITLES, 1): lines += [f"제{i}장 {heading}", ""] + [x for _ in range(24) for x in (paragraph(), "")]
    with open(os.path.join(root, name), "w", encoding="cp949", errors="replace", newline="\r\n") as f: f.write("\n".join(lines))


def fb2(name, title):
    sections = "".join(f'<section><title><p>{x}</p></title>' + "".join(f"<p>{paragraph()}</p>" for _ in range(14)) + ('<image l:href="#sea.png"/><p>각주<a l:href="#note1">[1]</a>가 있다.</p>' if i == 0 else "") + "</section>" for i, x in enumerate(TITLES[:4]))
    with open(os.path.join(root, name), "w", encoding="utf-8") as f:
        f.write(f'<?xml version="1.0" encoding="utf-8"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink"><description><title-info><genre>sf_fantasy</genre><author><first-name>한</first-name><last-name>바다</last-name></author><book-title>{title}</book-title></title-info></description><body>{sections}</body><body name="notes"><section id="note1"><p>지어낸 이야기다.</p></section></body><binary id="sea.png" content-type="image/png">{base64.b64encode(sea()).decode()}</binary></FictionBook>')


epub("등대섬 이야기.epub", "등대섬 이야기", "한바다")
pdf("느린 우체국.pdf", "느린 우체국")
comic("고래 만화.cbz")
comic("오른쪽부터 읽는 만화.cbz", manga=True)
txt("종이배 축제.txt")
fb2("겨울 정원.fb2", "겨울 정원")
print("만들었습니다:", root)
