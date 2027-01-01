using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Storage;

/// <summary>data.sqlite를 열고 표를 준비한다. 손상된 파일은 옆에 보관하고 새로 시작한다.</summary>
internal sealed class DataFile
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS corrections(
            id INTEGER PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL,
            hash TEXT, genre TEXT NOT NULL, sub TEXT, saved INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS series_corrections(
            id INTEGER PRIMARY KEY, title TEXT NOT NULL, authors TEXT NOT NULL, genre TEXT NOT NULL, sub TEXT, saved INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS series_edits(
            id INTEGER PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL,
            hash TEXT, name TEXT, rename INTEGER NOT NULL, saved INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS simulations(
            id INTEGER PRIMARY KEY, saved INTEGER NOT NULL, source TEXT NOT NULL, target TEXT NOT NULL, books INTEGER NOT NULL, data BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS remaining(
            source TEXT NOT NULL, target TEXT NOT NULL, saved INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(source, target));
        CREATE TABLE IF NOT EXISTS jobs(
            id INTEGER PRIMARY KEY AUTOINCREMENT, token TEXT NOT NULL, source TEXT NOT NULL, target TEXT NOT NULL, copy INTEGER NOT NULL,
            remove_empty INTEGER NOT NULL, started INTEGER NOT NULL, finished INTEGER, state INTEGER NOT NULL, undo INTEGER);
        CREATE TABLE IF NOT EXISTS job_items(
            id INTEGER PRIMARY KEY, job INTEGER NOT NULL, seq INTEGER NOT NULL, kind INTEGER NOT NULL, source TEXT NOT NULL, dest TEXT,
            size INTEGER NOT NULL, modified INTEGER NOT NULL, book INTEGER NOT NULL, copy INTEGER NOT NULL, state INTEGER NOT NULL, note TEXT,
            hash TEXT, after INTEGER, undo INTEGER NOT NULL, undo_note TEXT);
        CREATE TABLE IF NOT EXISTS job_folders(
            id INTEGER PRIMARY KEY, job INTEGER NOT NULL, path TEXT NOT NULL, removed INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS online_answers(
            provider TEXT NOT NULL, query TEXT NOT NULL, saved INTEGER NOT NULL, answer TEXT NOT NULL, PRIMARY KEY(provider, query));
        CREATE TABLE IF NOT EXISTS online_usage(
            provider TEXT NOT NULL, day TEXT NOT NULL, count INTEGER NOT NULL, blocked INTEGER NOT NULL, PRIMARY KEY(provider, day));
        CREATE TABLE IF NOT EXISTS ocr_results(
            path TEXT PRIMARY KEY, size INTEGER NOT NULL, modified INTEGER NOT NULL, found TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS ai_answers(
            model TEXT NOT NULL, query TEXT NOT NULL, catalog TEXT NOT NULL, answer TEXT NOT NULL, PRIMARY KEY(model, query));
        CREATE TABLE IF NOT EXISTS ai_usage(
            id INTEGER PRIMARY KEY AUTOINCREMENT, month TEXT NOT NULL, model TEXT NOT NULL, cost INTEGER NOT NULL,
            input INTEGER NOT NULL DEFAULT 0, output INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS library_books(
            root TEXT NOT NULL, path TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, status INTEGER NOT NULL, reason TEXT,
            metadata TEXT NOT NULL, PRIMARY KEY(root, path)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS library_checks(root TEXT PRIMARY KEY, saved INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS reading_books(
            id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, title TEXT NOT NULL, authors TEXT NOT NULL,
            place TEXT NOT NULL DEFAULT '', progress REAL NOT NULL DEFAULT 0, started INTEGER NOT NULL, last INTEGER NOT NULL, finished INTEGER,
            reading INTEGER NOT NULL DEFAULT 1, rtl INTEGER);
        CREATE TABLE IF NOT EXISTS reading_marks(
            id INTEGER PRIMARY KEY AUTOINCREMENT, book INTEGER NOT NULL, kind INTEGER NOT NULL, chapter INTEGER NOT NULL, first INTEGER NOT NULL, last INTEGER NOT NULL,
            progress REAL NOT NULL, text TEXT NOT NULL, memo TEXT NOT NULL, color TEXT NOT NULL, saved INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS reading_inks(
            id INTEGER PRIMARY KEY AUTOINCREMENT, book INTEGER NOT NULL, chapter INTEGER NOT NULL, first INTEGER NOT NULL, progress REAL NOT NULL,
            text TEXT NOT NULL, color TEXT NOT NULL, path TEXT NOT NULL, saved INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS reading_inks_book ON reading_inks(book);
        CREATE TABLE IF NOT EXISTS reading_days(
            book INTEGER NOT NULL, day TEXT NOT NULL, seconds INTEGER NOT NULL, first REAL NOT NULL, last REAL NOT NULL, PRIMARY KEY(book, day)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS cover_turns(
            name TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, turns INTEGER NOT NULL, PRIMARY KEY(name, size, modified)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS cover_picks(
            name TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, file TEXT NOT NULL, PRIMARY KEY(name, size, modified)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS reading_marks_book ON reading_marks(book);
        CREATE INDEX IF NOT EXISTS job_items_job ON job_items(job, seq);
        CREATE INDEX IF NOT EXISTS job_folders_job ON job_folders(job);
        CREATE INDEX IF NOT EXISTS corrections_path ON corrections(path);
        CREATE INDEX IF NOT EXISTS series_edits_path ON series_edits(path);
        """;

    private readonly string _directory;
    private readonly string _file;
    private readonly string _connection;

    public DataFile(string dataDirectory)
    {
        _directory = Path.GetFullPath(dataDirectory);
        _file = Path.Combine(_directory, "data.sqlite");
        _connection = new SqliteConnectionStringBuilder { DataSource = _file, Pooling = false, DefaultTimeout = 10 }.ToString();
    }

    public bool Exists => File.Exists(_file);

    public SqliteConnection Open()
    {
        Directory.CreateDirectory(_directory);
        try
        {
            return OpenAndPrepare();
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)
        {
            var kept = Path.Combine(_directory, $"data.damaged-{DateTime.Now:yyyyMMddHHmmssfff}.sqlite");
            File.Move(_file, kept);
            foreach (var part in new[] { "-wal", "-shm" })
                if (File.Exists(_file + part)) File.Move(_file + part, kept + part);
            return OpenAndPrepare();
        }
    }

    private SqliteConnection OpenAndPrepare()
    {
        var db = new SqliteConnection(_connection);
        try
        {
            db.Open();
            // 파일을 옮길 때마다 기록을 저장하므로, 안전성은 같으면서 디스크에 한 번만 쓰는 WAL을 쓴다.
            Run(db, null, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            Run(db, null, Schema);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <param name="values">차례대로 $a, $b, $c...에 들어간다.</param>
    public static void Run(SqliteConnection db, SqliteTransaction? transaction, string sql, params object?[] values)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (char)('a' + i), values[i] ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
