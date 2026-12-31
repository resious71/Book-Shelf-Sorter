"""도움말 사진에 쓸 독서 기록을 시험용 데이터에 넣는다. 책 제목은 make_reading.py가 만든 것이다."""
import datetime, random, sqlite3, sys

db = sqlite3.connect(sys.argv[1])
today = datetime.date.today()
ids = dict(db.execute("SELECT title,id FROM reading_books"))
ticks = lambda days, hour: int((datetime.datetime.combine(today - datetime.timedelta(days), datetime.time(hour)) - datetime.datetime(1, 1, 1)).total_seconds()) * 10_000_000


def read(title, start, days, progress, finished=None):
    """days: (며칠 전, 분, 처음, 끝)"""
    book = ids[title]
    db.execute("DELETE FROM reading_days WHERE book=?", (book,))
    db.executemany("INSERT INTO reading_days VALUES(?,?,?,?,?)", [(book, (today - datetime.timedelta(d)).isoformat(), m * 60, a, b) for d, m, a, b in days])
    db.execute("UPDATE reading_books SET started=?,last=?,progress=?,finished=?,reading=? WHERE id=?", (ticks(start, 1), ticks(days[0][0], 12), progress, finished and ticks(finished, 12), finished is None, book))


read("등대섬 이야기", 6, [(1, 32, .19, .27), (3, 41, .08, .19), (6, 25, 0, .08)], .27)
read("느린 우체국", 9, [(2, 18, .3, .41), (9, 35, 0, .3)], .41)
read("고래 만화", 4, [(4, 8, 0, .67)], .67)
read("종이배 축제", 20, [(12, 55, .5, 1), (20, 62, 0, .5)], 1, 12)
read("겨울 정원", 31, [(28, 44, .4, 1), (31, 27, 0, .4)], 1, 28)
# 통계와 달력이 비어 보이지 않게, 전에 읽은 날을 더한다.
random.seed(7)
for title, first, last in (("겨울 정원", 170, 95), ("종이배 축제", 110, 32), ("느린 우체국", 60, 12)):
    db.execute("UPDATE reading_books SET started=? WHERE id=?", (ticks(first, 1), ids[title]))
    for day in range(first, last, -1):
        if random.random() < 0.45:
            db.execute("INSERT OR IGNORE INTO reading_days VALUES(?,?,?,0,0)", (ids[title], (today - datetime.timedelta(day)).isoformat(), random.choice((8, 12, 20, 25, 35, 40, 65)) * 60))
book = ids["등대섬 이야기"]
db.execute("UPDATE reading_books SET place=? WHERE id=?", ('{"c":3,"o":0,"f":0}', book))
add = lambda kind, first, last, text, memo, color: db.execute("INSERT INTO reading_marks(book,kind,chapter,first,last,progress,text,memo,color,saved) VALUES(?,?,3,?,?,.25,?,?,?,?)", (book, kind, first, last, text, memo, color, ticks(1, 3)))
import re, zipfile, os
path = db.execute("SELECT path FROM reading_books WHERE id=?", (book,)).fetchone()[0]
page = zipfile.ZipFile(path).read("OPS/text/c3.xhtml").decode()
body = re.sub("<script.*?</script>", "", page[page.index("<body>") + 6:page.index("</body>")])
text = re.sub("<[^>]+>", "", body)
spots = [m.span() for m in re.finditer(r"[^.”“]{12,40}\.", text)][:6]
add(1, *spots[0], text[slice(*spots[0])].strip(), "", "yellow")
add(1, *spots[2], text[slice(*spots[2])].strip(), "이 문장이 좋다", "blue")
add(0, spots[4][0], 0, text[spots[4][0]:spots[4][0] + 80].strip(), "", "")
db.commit()
