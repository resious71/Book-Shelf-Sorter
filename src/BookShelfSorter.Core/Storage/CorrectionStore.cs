using System.Security.Cryptography;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Storage;

public sealed record Correction(string Genre, string? SubGenre, long SavedAt);

/// <summary>
/// 직접 수정한 분류를 data.sqlite에 기억한다(R13).
/// 파일을 옮기거나 이름을 바꿔도 찾을 수 있게 내용의 해시로 연결한다. 해시를 구하기 전에는 경로, 크기, 수정 시각으로 찾는다.
/// </summary>
public sealed class CorrectionStore
{
    private readonly DataFile _data;

    public CorrectionStore(string dataDirectory) => _data = new DataFile(dataDirectory);

    private sealed record Row<T>(long Id, string Path, long Size, long Modified, string? Hash, T Value);

    /// <summary>기억한 분류가 있는 책만 돌려준다. 해시는 크기가 같은 파일만 구한다.</summary>
    public IReadOnlyDictionary<BookItem, Correction> Find(IReadOnlyList<BookItem> books, CancellationToken ct)
    {
        var result = new Dictionary<BookItem, Correction>();
        if (!_data.Exists) return result;
        using var db = _data.Open();
        var series = ReadSeries(db);
        foreach (var (book, rows) in Match(books, ReadRows(db), ct))
            result[book] = rows.Select(x => x.Value).MaxBy(x => x.SavedAt)!;
        foreach (var book in books)
        {
            if (book.Volume is null || !series.TryGetValue(book.SeriesKey, out var saved)) continue;
            foreach (var (authors, correction) in saved)
            {
                if (authors.Count > 0 && book.AuthorKeys.Count > 0 && !authors.Overlaps(book.AuthorKeys)) continue;
                if (!result.TryGetValue(book, out var old) || old.SavedAt < correction.SavedAt) result[book] = correction;
            }
        }
        return result;
    }

    /// <summary>함께 분류되는 책 모두에 같은 분류를 저장한다. 새 권에도 적용되도록 시리즈 제목도 기억한다.</summary>
    public void Save(IReadOnlyList<BookItem> group, string? seriesName, string genre, string? subGenre) => Save([(group, seriesName)], genre, subGenre);

    /// <param name="keepSeries">시리즈에서 빼는 책이라, 남은 권이 따르는 시리즈의 장르를 지우지 않을지 여부.</param>
    public void Save(IReadOnlyList<(IReadOnlyList<BookItem> Books, string? SeriesName)> groups, string genre, string? subGenre, bool keepSeries = false)
    {
        using var db = _data.Open();
        var now = DateTime.UtcNow.Ticks;
        var old = Match([.. groups.SelectMany(x => x.Books)], ReadRows(db), CancellationToken.None);
        using var transaction = db.BeginTransaction();
        Delete(db, transaction, "corrections", old.Values.SelectMany(x => x));
        foreach (var (group, seriesName) in groups)
        {
            foreach (var book in group)
            {
                var hash = old.GetValueOrDefault(book)?.FirstOrDefault(x => x.Hash is not null)?.Hash;
                DataFile.Run(db, transaction, "INSERT INTO corrections(path,size,modified,hash,genre,sub,saved) VALUES($a,$b,$c,$d,$e,$f,$g)",
                    book.Book.FullPath, book.Book.Size, book.Book.LastWriteTimeUtc.Ticks, hash, genre, subGenre, now);
            }
            if (!keepSeries) DeleteSeries(db, transaction, group);
            if (seriesName is null) continue;
            var authors = string.Join('\n', group.SelectMany(x => x.AuthorKeys).Distinct());
            foreach (var key in group.Select(x => x.SeriesKey).Distinct())
                DataFile.Run(db, transaction, "INSERT INTO series_corrections(title,authors,genre,sub,saved) VALUES($a,$b,$c,$d,$e)", key, authors, genre, subGenre, now);
        }
        transaction.Commit();
    }

    /// <summary>직접 고친 장르와 시리즈를 모두 지운다.</summary>
    public void Remove(IReadOnlyList<BookItem> books)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        var old = Match(books, ReadRows(db), CancellationToken.None);
        var edits = Match(books, ReadEdits(db), CancellationToken.None);
        using var transaction = db.BeginTransaction();
        Delete(db, transaction, "corrections", old.Values.SelectMany(x => x));
        Delete(db, transaction, "series_edits", edits.Values.SelectMany(x => x));
        DeleteSeries(db, transaction, books);
        transaction.Commit();
    }

    // ── 시리즈 묶기, 풀기, 이름 변경 (R23) ──

    public IReadOnlyDictionary<BookItem, SeriesEdit> FindSeriesEdits(IReadOnlyList<BookItem> books, CancellationToken ct)
    {
        if (!_data.Exists) return new Dictionary<BookItem, SeriesEdit>();
        using var db = _data.Open();
        return Match(books, ReadEdits(db), ct).ToDictionary(x => x.Key, x => x.Value.Select(y => y.Value).MaxBy(y => y.SavedAt)!);
    }

    /// <param name="name">시리즈 이름. null이면 단권으로 푼다.</param>
    public void SaveSeries(IReadOnlyList<BookItem> books, string? name, bool isRename)
    {
        using var db = _data.Open();
        var now = DateTime.UtcNow.Ticks;
        var old = Match(books, ReadEdits(db), CancellationToken.None);
        using var transaction = db.BeginTransaction();
        Delete(db, transaction, "series_edits", old.Values.SelectMany(x => x));
        foreach (var book in books)
            DataFile.Run(db, transaction, "INSERT INTO series_edits(path,size,modified,hash,name,rename,saved) VALUES($a,$b,$c,$d,$e,$f,$g)",
                book.Book.FullPath, book.Book.Size, book.Book.LastWriteTimeUtc.Ticks,
                old.GetValueOrDefault(book)?.FirstOrDefault(x => x.Hash is not null)?.Hash, name, isRename ? 1 : 0, now);
        transaction.Commit();
    }

    // ── 백업과 복원 (R65) ──

    public SavedCorrections Export()
    {
        if (!_data.Exists) return new SavedCorrections([], [], []);
        using var db = _data.Open();
        var series = new List<SavedSeriesCorrection>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT title,authors,genre,sub,saved FROM series_corrections ORDER BY id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                series.Add(new SavedSeriesCorrection(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt64(4)));
        }
        return new SavedCorrections(
            [.. ReadRows(db).Select(x => new SavedCorrection(x.Path, x.Size, x.Modified, x.Hash, x.Value.Genre, x.Value.SubGenre, x.Value.SavedAt))], series,
            [.. ReadEdits(db).Select(x => new SavedSeriesEdit(x.Path, x.Size, x.Modified, x.Hash, x.Value.Name, x.Value.IsRename, x.Value.SavedAt))]);
    }

    /// <summary>모두 지우고 백업한 내용으로 바꾼다.</summary>
    /// <param name="beforeCommit">함께 저장할 일. 실패하면 이 내용도 바꾸지 않는다.</param>
    public void Import(SavedCorrections saved, Action beforeCommit)
    {
        using var db = _data.Open();
        using var transaction = db.BeginTransaction();
        DataFile.Run(db, transaction, "DELETE FROM corrections; DELETE FROM series_corrections; DELETE FROM series_edits;");
        foreach (var x in saved.Books)
            DataFile.Run(db, transaction, "INSERT INTO corrections(path,size,modified,hash,genre,sub,saved) VALUES($a,$b,$c,$d,$e,$f,$g)", x.Path, x.Size, x.Modified, x.Hash, x.Genre, x.SubGenre, x.SavedAt);
        foreach (var x in saved.Series)
            DataFile.Run(db, transaction, "INSERT INTO series_corrections(title,authors,genre,sub,saved) VALUES($a,$b,$c,$d,$e)", x.Title, x.Authors, x.Genre, x.SubGenre, x.SavedAt);
        foreach (var x in saved.Edits)
            DataFile.Run(db, transaction, "INSERT INTO series_edits(path,size,modified,hash,name,rename,saved) VALUES($a,$b,$c,$d,$e,$f,$g)", x.Path, x.Size, x.Modified, x.Hash, x.Name, x.IsRename ? 1 : 0, x.SavedAt);
        beforeCommit();
        transaction.Commit();
    }

    /// <summary>장르 이름을 바꾸면 기억한 분류도 따라 바꾼다.</summary>
    public void Rename(Func<string, string?, (string Genre, string? SubGenre)> map)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        using var transaction = db.BeginTransaction();
        foreach (var table in new[] { "corrections", "series_corrections" })
        {
            var rows = new List<(long Id, string Genre, string? Sub)>();
            using (var command = db.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = $"SELECT id,genre,sub FROM {table}";
                using var reader = command.ExecuteReader();
                while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
            foreach (var row in rows)
            {
                var changed = map(row.Genre, row.Sub);
                if (changed != (row.Genre, row.Sub)) DataFile.Run(db, transaction, $"UPDATE {table} SET genre=$a, sub=$b WHERE id=$c", changed.Genre, changed.SubGenre, row.Id);
            }
        }
        transaction.Commit();
    }

    /// <summary>저장할 때 미뤄 둔 해시를 구한다. 파일이 바뀌었거나 읽을 수 없으면 다음 기회로 넘긴다.</summary>
    public void FillHashes(CancellationToken ct)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        Fill("corrections", ReadRows(db));
        Fill("series_edits", ReadEdits(db));

        void Fill<T>(string table, List<Row<T>> rows)
        {
            foreach (var row in rows.Where(x => x.Hash is null))
            {
                ct.ThrowIfCancellationRequested();
                var file = new FileInfo(row.Path);
                if (!file.Exists || file.Length != row.Size || file.LastWriteTimeUtc.Ticks != row.Modified || BookScanner.IsCloudOnly(file.Attributes)) continue;
                if (TryHash(row.Path, ct) is { } hash) DataFile.Run(db, null, $"UPDATE {table} SET hash=$a WHERE id=$b AND path=$c AND size=$d AND modified=$e", hash, row.Id, row.Path, row.Size, row.Modified);
            }
        }
    }

    private static Dictionary<BookItem, List<Row<T>>> Match<T>(IReadOnlyList<BookItem> books, List<Row<T>> rows, CancellationToken ct)
    {
        var result = new Dictionary<BookItem, List<Row<T>>>();
        if (rows.Count == 0) return result;
        var byPath = rows.ToLookup(x => x.Path, StringComparer.OrdinalIgnoreCase);
        var bySize = rows.Where(x => x.Hash is not null).ToLookup(x => x.Size);
        foreach (var book in books)
        {
            ct.ThrowIfCancellationRequested();
            var file = book.Book;
            var found = byPath[file.FullPath].Where(x => x.Size == file.Size && x.Modified == file.LastWriteTimeUtc.Ticks).ToList();
            if (found.Count == 0 && bySize[file.Size].Any() && TryHash(file.FullPath, ct) is { } hash)
                found = bySize[file.Size].Where(x => x.Hash == hash).ToList();
            if (found.Count > 0) result[book] = found;
        }
        return result;
    }

    private static string? TryHash(string path, CancellationToken ct)
    {
        try
        {
            using var stream = MetadataService.OpenShared(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 1024];
            for (int read; (read = stream.Read(buffer)) > 0;)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<Row<Correction>> ReadRows(SqliteConnection db) => ReadFiles(db, "corrections", "genre,sub,saved", x =>
        new Correction(x.GetString(5), x.IsDBNull(6) ? null : x.GetString(6), x.GetInt64(7)));

    private static List<Row<SeriesEdit>> ReadEdits(SqliteConnection db) => ReadFiles(db, "series_edits", "name,rename,saved", x =>
        new SeriesEdit(x.IsDBNull(5) ? null : x.GetString(5), x.GetInt64(6) != 0, x.GetInt64(7)));

    private static List<Row<T>> ReadFiles<T>(SqliteConnection db, string table, string columns, Func<SqliteDataReader, T> read)
    {
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT id,path,size,modified,hash,{columns} FROM {table}";
        using var reader = command.ExecuteReader();
        var rows = new List<Row<T>>();
        while (reader.Read())
            rows.Add(new Row<T>(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetString(4), read(reader)));
        return rows;
    }

    private static Dictionary<string, List<(HashSet<string> Authors, Correction Correction)>> ReadSeries(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT title,authors,genre,sub,saved FROM series_corrections";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, List<(HashSet<string>, Correction)>>();
        while (reader.Read())
        {
            if (!result.TryGetValue(reader.GetString(0), out var list)) result[reader.GetString(0)] = list = [];
            list.Add(([.. reader.GetString(1).Split('\n', StringSplitOptions.RemoveEmptyEntries)],
                new Correction(reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt64(4))));
        }
        return result;
    }

    private static void Delete<T>(SqliteConnection db, SqliteTransaction transaction, string table, IEnumerable<Row<T>> rows)
    {
        foreach (var id in rows.Select(x => x.Id).Distinct()) DataFile.Run(db, transaction, $"DELETE FROM {table} WHERE id=$a", id);
    }

    /// <summary>제목이 같아도 저자가 다른 시리즈의 기록은 남긴다.</summary>
    private static void DeleteSeries(SqliteConnection db, SqliteTransaction transaction, IReadOnlyList<BookItem> group)
    {
        var authors = group.SelectMany(x => x.AuthorKeys).ToHashSet();
        foreach (var key in group.Select(x => x.SeriesKey).Distinct())
        {
            var ids = new List<long>();
            using (var command = db.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT id,authors FROM series_corrections WHERE title=$a";
                command.Parameters.AddWithValue("$a", key);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var saved = reader.GetString(1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (saved.Length == 0 || authors.Count == 0 || authors.Overlaps(saved)) ids.Add(reader.GetInt64(0));
                }
            }
            foreach (var id in ids) DataFile.Run(db, transaction, "DELETE FROM series_corrections WHERE id=$a", id);
        }
    }
}
