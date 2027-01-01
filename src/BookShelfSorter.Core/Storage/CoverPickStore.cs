using System.Security.Cryptography;
using BookShelfSorter.Core.Models;
using BookKey = (string Name, long Size, long Modified);

namespace BookShelfSorter.Core.Storage;

/// <summary>사용자가 지정한 표지(R115, R116). 그림은 데이터 폴더의 covers에 복사해 두고 책 파일은 고치지 않는다. 책은 <see cref="CoverTurnStore"/>와 같은 값으로 찾으므로 옮겨도 이어진다.</summary>
public sealed class CoverPickStore(string dataDirectory)
{
    private readonly DataFile _data = new(dataDirectory);
    private readonly string _folder = Path.Combine(Path.GetFullPath(dataDirectory), "covers");
    private readonly Lock _lock = new();
    private Dictionary<BookKey, string>? _picks;

    public bool Has(ScannedBook book)
    {
        lock (_lock) return (_picks ??= Load()).ContainsKey(CoverTurnStore.KeyOf(book));
    }

    /// <summary>지정한 그림. 지정하지 않았거나 그림 파일이 없어졌으면 null.</summary>
    public byte[]? Read(ScannedBook book)
    {
        lock (_lock)
            return (_picks ??= Load()).TryGetValue(CoverTurnStore.KeyOf(book), out var name) && File.Exists(Path.Combine(_folder, name)) ? File.ReadAllBytes(Path.Combine(_folder, name)) : null;
    }

    /// <summary>여러 책에 지정한다. 같은 그림은 한 번만 저장한다.</summary>
    public void Set(IReadOnlyList<(IReadOnlyList<ScannedBook> Books, byte[] Image)> covers) => Change(covers.SelectMany(x =>
    {
        var name = Save(x.Image);
        return x.Books.Select(y => (CoverTurnStore.KeyOf(y), (string?)name));
    }));

    /// <summary>지정을 풀어 책 안의 표지로 돌아간다.</summary>
    public void Remove(IReadOnlyList<ScannedBook> books) => Change(books.Select(x => (CoverTurnStore.KeyOf(x), (string?)null)));

    private string Save(byte[] image)
    {
        var name = Convert.ToHexString(SHA256.HashData(image)) + ".img";
        var file = Path.Combine(_folder, name);
        if (File.Exists(file)) return name;
        Directory.CreateDirectory(_folder);
        var part = file + ".part";
        File.WriteAllBytes(part, image); // 쓰다가 멈춘 그림을 표지로 쓰지 않게 다 쓴 뒤에 이름을 바꾼다.
        File.Move(part, file);
        return name;
    }

    private void Change(IEnumerable<(BookKey Key, string? File)> changes)
    {
        lock (_lock)
        {
            var next = new Dictionary<BookKey, string>(_picks ??= Load());
            using (var db = _data.Open())
            {
                using var transaction = db.BeginTransaction();
                foreach (var (key, file) in changes)
                {
                    if (file is null)
                    {
                        DataFile.Run(db, transaction, "DELETE FROM cover_picks WHERE name=$a AND size=$b AND modified=$c", key.Name, key.Size, key.Modified);
                        next.Remove(key);
                    }
                    else
                    {
                        DataFile.Run(db, transaction, "INSERT OR REPLACE INTO cover_picks(name,size,modified,file) VALUES($a,$b,$c,$d)", key.Name, key.Size, key.Modified, file);
                        next[key] = file;
                    }
                }
                transaction.Commit();
            }
            var unused = _picks.Values.Except(next.Values).ToList();
            _picks = next;
            foreach (var name in unused)
            {
                try { File.Delete(Path.Combine(_folder, name)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 남아도 쓰이지 않는 복사본이다.
            }
        }
    }

    private Dictionary<BookKey, string> Load()
    {
        Dictionary<BookKey, string> picks = [];
        if (!_data.Exists) return picks;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT name,size,modified,file FROM cover_picks";
        using var reader = command.ExecuteReader();
        while (reader.Read()) picks[(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2))] = Path.GetFileName(reader.GetString(3));
        return picks;
    }
}
