using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Storage;

/// <summary>누운 표지를 시계 방향으로 90도씩 몇 번 돌려 볼지 기억한다(R109). 책 파일은 고치지 않는다. 옮겨도 바뀌지 않는 파일명, 크기, 수정한 때로 책을 찾는다.</summary>
public sealed class CoverTurnStore(string dataDirectory)
{
    private readonly DataFile _data = new(dataDirectory);
    private readonly Lock _lock = new();
    private Dictionary<(string Name, long Size, long Modified), int>? _turns;

    /// <returns>0에서 3까지.</returns>
    public int Find(ScannedBook book)
    {
        lock (_lock) return (_turns ??= Load()).GetValueOrDefault(KeyOf(book));
    }

    /// <summary>90도 더 돌린다. 네 번 돌리면 처음으로 돌아온다.</summary>
    public void Turn(ScannedBook book)
    {
        lock (_lock)
        {
            var (key, turns) = (KeyOf(book), _turns ??= Load());
            var next = (turns.GetValueOrDefault(key) + 1) % 4;
            using var db = _data.Open();
            if (next == 0) DataFile.Run(db, null, "DELETE FROM cover_turns WHERE name=$a AND size=$b AND modified=$c", key.Name, key.Size, key.Modified);
            else DataFile.Run(db, null, "INSERT OR REPLACE INTO cover_turns(name,size,modified,turns) VALUES($a,$b,$c,$d)", key.Name, key.Size, key.Modified, next);
            turns[key] = next;
        }
    }

    /// <summary>다른 그림을 표지로 지정하면 앞의 그림을 돌린 것은 잊는다.</summary>
    public void Clear(IReadOnlyList<ScannedBook> books)
    {
        lock (_lock)
        {
            var turns = _turns ??= Load();
            var keys = books.Select(KeyOf).Where(turns.ContainsKey).ToList();
            if (keys.Count == 0) return;
            using var db = _data.Open();
            foreach (var key in keys)
            {
                DataFile.Run(db, null, "DELETE FROM cover_turns WHERE name=$a AND size=$b AND modified=$c", key.Name, key.Size, key.Modified);
                turns.Remove(key);
            }
        }
    }

    public static bool IsSame(ScannedBook a, ScannedBook b) => KeyOf(a) == KeyOf(b);

    public static (string Name, long Size, long Modified) KeyOf(ScannedBook book) => (Path.GetFileName(book.FullPath).ToLowerInvariant(), book.Size, book.LastWriteTimeUtc.Ticks);

    private Dictionary<(string, long, long), int> Load()
    {
        Dictionary<(string, long, long), int> turns = [];
        if (!_data.Exists) return turns;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT name,size,modified,turns FROM cover_turns";
        using var reader = command.ExecuteReader();
        while (reader.Read()) turns[(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2))] = reader.GetInt32(3) & 3;
        return turns;
    }
}
