using System.Globalization;
using BookShelfSorter.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Reading;

/// <summary>독서대에서 연 적이 있는 책 한 권의 기록.</summary>
/// <param name="Place">읽던 곳. 화면이 만든 값을 그대로 담는다.</param>
/// <param name="Progress">0에서 1까지.</param>
/// <param name="Finished">마지막으로 다 읽은 때. 다시 읽는 중이어도 남는다.</param>
/// <param name="IsReading">읽는 중인지, 다 읽었는지.</param>
/// <param name="IsRightToLeft">사용자가 정한 넘기는 방향. 정하지 않았으면 null.</param>
public sealed record ReadingBook(long Id, string Path, long Size, string Title, string Authors, string Place, double Progress, DateTime Started, DateTime Last,
    DateTime? Finished, bool IsReading, bool? IsRightToLeft, TimeSpan Time);

public enum MarkKind { Bookmark, Highlight }

/// <param name="First">장 안에서 글자의 위치.</param>
/// <param name="Text">고른 글이나 그 쪽의 첫 글.</param>
public sealed record ReadingMark(long Id, MarkKind Kind, int Chapter, int First, int Last, double Progress, string Text, string Memo, string Color, DateTime Saved);

/// <summary>펜으로 그은 획 하나(R119).</summary>
/// <param name="First">획이 붙어 있는 글자의 위치. 가까이 쓴 획은 같은 글자에 붙는다.</param>
/// <param name="Text">붙어 있는 글.</param>
/// <param name="Path">획의 모양. 화면이 만든 값을 그대로 담는다.</param>
public sealed record ReadingInk(long Id, int Chapter, int First, double Progress, string Text, string Color, string Path, DateTime Saved);

/// <summary>모든 책의 기록. 통계를 낼 때 쓴다(R108).</summary>
public sealed record ReadingLog(IReadOnlyList<ReadingBook> Books, ILookup<long, ReadingDay> Days, IReadOnlyList<LoggedMark> Marks);

public readonly record struct LoggedMark(MarkKind Kind, bool HasMemo, DateTime Saved);

/// <summary>하루 동안 읽은 기록.</summary>
public sealed record ReadingDay(DateTime Day, TimeSpan Time, double From, double To);

/// <summary>읽던 곳, 책갈피, 형광펜, 이력을 앱의 데이터 폴더에 저장한다(R101~R103). 책 파일에는 쓰지 않는다.</summary>
public sealed class ReadingStore(string dataDirectory)
{
    private const string Columns = "b.id,b.path,b.size,b.title,b.authors,b.place,b.progress,b.started,b.last,b.finished,b.reading,b.rtl,(SELECT COALESCE(SUM(seconds),0) FROM reading_days d WHERE d.book=b.id),b.modified";
    private const int MaxText = 1000;
    private readonly DataFile _data = new(dataDirectory);

    /// <summary>책의 기록을 찾고, 없으면 만든다. 옮긴 책은 크기와 수정한 때로 찾는다.</summary>
    public ReadingBook Open(string path, string title, string authors)
    {
        var file = new FileInfo(path);
        var (size, modified, now) = (file.Length, file.LastWriteTimeUtc.Ticks, DateTime.UtcNow.Ticks);
        using var db = _data.Open();
        var found = Read(db, "WHERE b.path=$a COLLATE NOCASE", path).FirstOrDefault().Book
            ?? Read(db, "WHERE b.size=$a AND b.modified=$b ORDER BY b.last DESC", size, modified).Select(x => x.Book).FirstOrDefault(x => HasSameType(x.Path, path) && !File.Exists(x.Path));
        if (found is null) DataFile.Run(db, null, "INSERT INTO reading_books(path,size,modified,title,authors,started,last) VALUES($a,$b,$c,$d,$e,$f,$f)", path, size, modified, title, authors, now);
        else DataFile.Run(db, null, "UPDATE reading_books SET path=$b,size=$c,modified=$d,title=$e,authors=$f,last=$g WHERE id=$a", found.Id, path, size, modified, title, authors, now);
        return Read(db, "WHERE b.path=$a", path).First().Book;
    }

    /// <summary>최근에 읽은 책부터. 옮긴 책은 새 위치를 찾아 고친다.</summary>
    public IReadOnlyList<ReadingBook> List()
    {
        if (!_data.Exists) return [];
        using var db = _data.Open();
        return [.. Read(db, "ORDER BY b.last DESC").ToList().Select(x =>
        {
            if (File.Exists(x.Book.Path) || Locate(db, x.Book.Path, x.Book.Size, x.Modified) is not { } moved) return x.Book;
            DataFile.Run(db, null, "UPDATE reading_books SET path=$b WHERE id=$a", x.Book.Id, moved);
            return x.Book with { Path = moved };
        })];
    }

    public ReadingBook? Find(long id)
    {
        using var db = _data.Open();
        return Read(db, "WHERE b.id=$a", id).FirstOrDefault().Book;
    }

    /// <summary>작업 기록과 저장된 서재에서 크기와 수정한 때가 같은 파일을 찾는다. 옮겨도 두 값은 바뀌지 않는다.</summary>
    private static string? Locate(SqliteConnection db, string path, long size, long modified)
    {
        using var command = Query(db, """
            SELECT dest FROM job_items WHERE size=$a AND modified=$b AND dest IS NOT NULL
            UNION ALL SELECT source FROM job_items WHERE size=$a AND modified=$b
            UNION ALL SELECT root || '\' || path FROM library_books WHERE size=$a AND modified=$b
            """, size, modified);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (reader.GetString(0) is var found && HasSameType(found, path) && new FileInfo(found) is { Exists: true } file && file.Length == size && file.LastWriteTimeUtc.Ticks == modified) return found;
        return null;
    }

    private static bool HasSameType(string a, string b) => Path.GetExtension(a).Equals(Path.GetExtension(b), StringComparison.OrdinalIgnoreCase);

    /// <param name="isAtEnd">끝까지 읽었는지 여부. 읽는 중이던 책이면 다 읽은 책으로 바꾼다.</param>
    public void SavePlace(long id, string place, double progress, bool isAtEnd)
    {
        using var db = _data.Open();
        var now = DateTime.UtcNow.Ticks;
        DataFile.Run(db, null, "UPDATE reading_books SET place=$b,progress=$c,last=$d WHERE id=$a", id, place, Math.Clamp(progress, 0, 1), now);
        if (isAtEnd) DataFile.Run(db, null, "UPDATE reading_books SET reading=0,finished=$b WHERE id=$a AND reading=1", id, now);
    }

    public void AddTime(long id, TimeSpan time, double from, double to, DateTime now)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, """
            INSERT INTO reading_days(book,day,seconds,first,last) VALUES($a,$b,$c,$d,$e)
            ON CONFLICT(book,day) DO UPDATE SET seconds=seconds+excluded.seconds,last=excluded.last
            """, id, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), (long)Math.Round(time.TotalSeconds), from, to);
    }

    public void SetFinished(long id, bool isFinished)
    {
        using var db = _data.Open();
        if (isFinished) DataFile.Run(db, null, "UPDATE reading_books SET reading=0,finished=$b WHERE id=$a", id, DateTime.UtcNow.Ticks);
        else DataFile.Run(db, null, "UPDATE reading_books SET reading=1 WHERE id=$a", id);
    }

    /// <summary>처음부터 다시 읽는다. 다 읽은 날과 책갈피, 형광펜은 남긴다.</summary>
    public void Restart(long id)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "UPDATE reading_books SET reading=1,place='',progress=0 WHERE id=$a", id);
    }

    public void SetDirection(long id, bool isRightToLeft)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "UPDATE reading_books SET rtl=$b WHERE id=$a", id, isRightToLeft ? 1 : 0);
    }

    /// <summary>고른 책의 기록을 모두 지운다. 책 파일은 그대로 둔다.</summary>
    public void Remove(IEnumerable<long> ids)
    {
        using var db = _data.Open();
        using var transaction = db.BeginTransaction();
        foreach (var id in ids)
        {
            DataFile.Run(db, transaction, "DELETE FROM reading_marks WHERE book=$a", id);
            DataFile.Run(db, transaction, "DELETE FROM reading_inks WHERE book=$a", id);
            DataFile.Run(db, transaction, "DELETE FROM reading_days WHERE book=$a", id);
            DataFile.Run(db, transaction, "DELETE FROM reading_books WHERE id=$a", id);
        }
        transaction.Commit();
    }

    /// <summary>날짜별 기록. 최근 날짜부터.</summary>
    public IReadOnlyList<ReadingDay> Days(long id)
    {
        using var db = _data.Open();
        using var command = Query(db, "SELECT day,seconds,first,last FROM reading_days WHERE book=$a ORDER BY day DESC", id);
        using var reader = command.ExecuteReader();
        var days = new List<ReadingDay>();
        while (reader.Read())
            days.Add(new ReadingDay(DateTime.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeSpan.FromSeconds(reader.GetInt64(1)), reader.GetDouble(2), reader.GetDouble(3)));
        return days;
    }

    /// <summary>통계에 쓸 모든 기록.</summary>
    public ReadingLog Log()
    {
        var books = List();
        if (!_data.Exists) return new ReadingLog(books, Array.Empty<(long, ReadingDay)>().ToLookup(x => x.Item1, x => x.Item2), []);
        using var db = _data.Open();
        var days = new List<(long Book, ReadingDay Day)>();
        using (var command = Query(db, "SELECT book,day,seconds,first,last FROM reading_days ORDER BY day"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                days.Add((reader.GetInt64(0), new ReadingDay(DateTime.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeSpan.FromSeconds(reader.GetInt64(2)), reader.GetDouble(3), reader.GetDouble(4))));
        var marks = new List<LoggedMark>();
        using (var command = Query(db, "SELECT kind,memo<>'',saved FROM reading_marks"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) marks.Add(new LoggedMark((MarkKind)reader.GetInt32(0), reader.GetInt32(1) != 0, Local(reader.GetInt64(2))));
        return new ReadingLog(books, days.ToLookup(x => x.Book, x => x.Day), marks);
    }

    /// <summary>모든 책을 합쳐 <paramref name="from"/>부터 읽은 시간.</summary>
    public TimeSpan TimeSince(DateTime from)
    {
        if (!_data.Exists) return TimeSpan.Zero;
        using var db = _data.Open();
        using var command = Query(db, "SELECT COALESCE(SUM(seconds),0) FROM reading_days WHERE day>=$a", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return TimeSpan.FromSeconds((long)command.ExecuteScalar()!);
    }

    // ── 책갈피와 형광펜 ──

    public IReadOnlyList<ReadingMark> Marks(long book)
    {
        using var db = _data.Open();
        using var command = Query(db, "SELECT id,kind,chapter,first,last,progress,text,memo,color,saved FROM reading_marks WHERE book=$a ORDER BY chapter,first,id", book);
        using var reader = command.ExecuteReader();
        var marks = new List<ReadingMark>();
        while (reader.Read())
            marks.Add(new ReadingMark(reader.GetInt64(0), (MarkKind)reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetDouble(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), Local(reader.GetInt64(9))));
        return marks;
    }

    public void AddMark(long book, ReadingMark mark)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "INSERT INTO reading_marks(book,kind,chapter,first,last,progress,text,memo,color,saved) VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j)",
            book, (int)mark.Kind, mark.Chapter, mark.First, mark.Last, mark.Progress, mark.Text.Length > MaxText ? mark.Text[..MaxText] : mark.Text, mark.Memo, mark.Color, DateTime.UtcNow.Ticks);
    }

    public void ChangeMark(long id, string color, string memo)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "UPDATE reading_marks SET color=$b,memo=$c WHERE id=$a", id, color, memo);
    }

    public void RemoveMark(long id)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "DELETE FROM reading_marks WHERE id=$a", id);
    }

    public IReadOnlyList<ReadingInk> Inks(long book)
    {
        using var db = _data.Open();
        using var command = Query(db, "SELECT id,chapter,first,progress,text,color,path,saved FROM reading_inks WHERE book=$a ORDER BY chapter,first,id", book);
        using var reader = command.ExecuteReader();
        var inks = new List<ReadingInk>();
        while (reader.Read())
            inks.Add(new ReadingInk(reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetDouble(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), Local(reader.GetInt64(7))));
        return inks;
    }

    public void AddInk(long book, ReadingInk ink)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "INSERT INTO reading_inks(book,chapter,first,progress,text,color,path,saved) VALUES($a,$b,$c,$d,$e,$f,$g,$h)",
            book, ink.Chapter, ink.First, ink.Progress, ink.Text.Length > MaxText ? ink.Text[..MaxText] : ink.Text, ink.Color, ink.Path, DateTime.UtcNow.Ticks);
    }

    public void RemoveInks(IEnumerable<long> ids)
    {
        using var db = _data.Open();
        using var transaction = db.BeginTransaction();
        foreach (var id in ids) DataFile.Run(db, transaction, "DELETE FROM reading_inks WHERE id=$a", id);
        transaction.Commit();
    }

    private static IEnumerable<(ReadingBook Book, long Modified)> Read(SqliteConnection db, string rest, params object[] values)
    {
        using var command = Query(db, $"SELECT {Columns} FROM reading_books b {rest}", values);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            yield return (new ReadingBook(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetDouble(6),
                Local(reader.GetInt64(7)), Local(reader.GetInt64(8)), reader.IsDBNull(9) ? null : Local(reader.GetInt64(9)), reader.GetInt32(10) != 0,
                reader.IsDBNull(11) ? null : reader.GetInt32(11) != 0, TimeSpan.FromSeconds(reader.GetInt64(12))), reader.GetInt64(13));
    }

    private static DateTime Local(long ticks) => new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();

    private static SqliteCommand Query(SqliteConnection db, string sql, params object[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (char)('a' + i), values[i]);
        return command;
    }
}
