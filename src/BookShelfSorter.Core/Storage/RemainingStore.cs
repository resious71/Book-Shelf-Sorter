using BookShelfSorter.Core.Execution;

namespace BookShelfSorter.Core.Storage;

/// <summary>나눠서 실행하고 남은 책(R31).</summary>
/// <param name="Count">아직 정리하지 않은 책의 파일 수. 사용자가 뺀 파일은 세지 않는다.</param>
public sealed record RemainingWork(DateTime SavedAt, SimulationResult Books, int Count);

/// <summary>
/// 나눠서 실행하기 전의 목록을 저장한다. 읽을 때 이미 옮긴 책을 작업 기록에서 찾아 빼므로,
/// 실행을 취소하거나 되돌려도 실제로 남은 책과 맞는다.
/// </summary>
public sealed class RemainingStore(string dataDirectory)
{
    private readonly DataFile _data = new(dataDirectory);
    private readonly WorkJournal _journal = new(dataDirectory);

    /// <summary>파일을 옮기기 전에 저장한다. 같은 폴더의 이전 목록은 대신한다.</summary>
    public void Save(SimulationResult list)
    {
        var data = SimulationStore.Pack(list);
        using var db = _data.Open();
        DataFile.Run(db, null, "INSERT OR REPLACE INTO remaining(source,target,saved,data) VALUES($a,$b,$c,$d)", list.Source, list.Target, DateTime.UtcNow.Ticks, data);
    }

    /// <summary>가장 최근에 남긴 목록. 남은 책이 없는 목록은 지운다.</summary>
    public RemainingWork? Find()
    {
        foreach (var (source, target, saved, data) in Read())
        {
            if (SimulationStore.Unpack(source, target, data) is not { } list)
            {
                Delete(source, target);
                continue;
            }
            // 드라이브가 빠져 있으면 책이 없어진 것이 아니므로 그대로 둔다.
            if (Directory.Exists(source))
            {
                var done = _journal.Processed(source, target, saved);
                bool IsLeft(string path) => !done.Contains(path) && File.Exists(path);
                list = list with
                {
                    Classified = [.. list.Classified.AsParallel().AsOrdered().Where(x => IsLeft(x.Item.Book.FullPath))],
                    Skipped = [.. list.Skipped.AsParallel().AsOrdered().Where(x => IsLeft(x.FullPath))],
                };
            }
            if (list.Classified.Count > 0) return new RemainingWork(saved.ToLocalTime(), list, list.Classified.Count);
            Delete(source, target);
        }
        return null;
    }

    public void Delete(string source, string target)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        DataFile.Run(db, null, "DELETE FROM remaining WHERE source=$a AND target=$b", source, target);
    }

    private List<(string Source, string Target, DateTime Saved, byte[] Data)> Read()
    {
        var result = new List<(string, string, DateTime, byte[])>();
        if (!_data.Exists) return result;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT source,target,saved,data FROM remaining ORDER BY saved DESC";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add((reader.GetString(0), reader.GetString(1), new DateTime(reader.GetInt64(2), DateTimeKind.Utc), reader.GetFieldValue<byte[]>(3)));
        return result;
    }
}
