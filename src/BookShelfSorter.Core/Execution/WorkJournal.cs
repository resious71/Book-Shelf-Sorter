using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Execution;

/// <summary>작업 기록. 파일을 옮기기 전에 먼저 저장한다(R33, R38, R40).</summary>
public sealed class WorkJournal(string dataDirectory)
{
    private const string JobColumns = """
        SELECT j.id, j.token, j.source, j.target, j.copy, j.remove_empty, j.started, j.finished, j.state, j.undo,
               COUNT(i.dest), COALESCE(SUM(i.state = 2), 0), COALESCE(SUM(i.state = 2 AND i.undo = 2), 0)
        FROM jobs j LEFT JOIN job_items i ON i.job = j.id
        """;

    private readonly DataFile _data = new(dataDirectory);

    /// <summary>계획의 모든 파일을 한 번에 기록한다. 옮기지 않는 파일도 이유와 함께 남긴다.</summary>
    public long Create(MovePlan plan, bool isCopy, bool removeEmptyFolders)
    {
        using var db = _data.Open();
        using var transaction = db.BeginTransaction();
        DataFile.Run(db, transaction, "INSERT INTO jobs(token,source,target,copy,remove_empty,started,state) VALUES($a,$b,$c,$d,$e,$f,0)",
            Guid.NewGuid().ToString("N")[..12], plan.Source, plan.Target, isCopy, removeEmptyFolders, DateTime.UtcNow.Ticks);
        long id;
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT last_insert_rowid()";
            id = (long)command.ExecuteScalar()!;
        }
        var books = new Dictionary<object, int>();
        var moves = plan.Moves.Where(x => x.Kind is not (MoveKind.Keep or MoveKind.Left)).ToList(); // 그대로 두기로 한 책은 작업한 것이 아니다.
        for (var seq = 0; seq < moves.Count; seq++)
        {
            var move = moves[seq];
            var key = MovePlan.BookKey(move);
            if (!books.TryGetValue(key, out var book)) books[key] = book = books.Count;
            var isMoved = move.To is not null && !(isCopy && move.Kind == MoveKind.Duplicate);
            var note = move.To is not null && !isMoved ? $"중복이라 복사하지 않음 / {move.Note}" : move.Note;
            DataFile.Run(db, transaction, """
                INSERT INTO job_items(job,seq,kind,source,dest,size,modified,book,copy,state,note,undo)
                VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j,$k,0)
                """, id, seq, (int)move.Kind, move.File.FullPath, isMoved ? Path.Combine(plan.Target, move.To!) : null, move.File.Size,
                move.File.LastWriteTimeUtc.Ticks, book, isCopy && move.Kind != MoveKind.ShelfMove, (int)(isMoved ? ItemState.Pending : ItemState.Skipped), note);
        }
        transaction.Commit();
        return id;
    }

    /// <summary>최근 작업부터.</summary>
    public IReadOnlyList<WorkJob> List() => ReadJobs("GROUP BY j.id ORDER BY j.id DESC");

    public WorkJob? Find(long id) => ReadJobs("WHERE j.id = $a GROUP BY j.id", id).FirstOrDefault();

    /// <summary>끝나지 않은 작업. 이어서 하거나 그만두기 전에는 새로 시작하지 않는다.</summary>
    public WorkJob? FindUnfinished() => ReadJobs($"WHERE j.state = {(int)JobState.Running} OR j.undo = {(int)JobState.Running} GROUP BY j.id ORDER BY j.id DESC LIMIT 1").FirstOrDefault();

    /// <summary>파일을 옮긴 마지막 작업(R33). 마지막 작업을 모두 되돌렸으면 그 앞의 작업이다. 나눠서 실행한 작업도 차례로 되돌릴 수 있다.</summary>
    public WorkJob? FindUndoable() => ReadJobs("GROUP BY j.id HAVING SUM(i.state = 2 AND i.undo <> 2) > 0 ORDER BY j.id DESC LIMIT 1").FirstOrDefault() is { CanUndo: true } job ? job : null;

    /// <summary><paramref name="since"/> 뒤에 같은 폴더의 작업에서 처리가 끝난 원본. 복사하지 않기로 한 중복도 포함한다.</summary>
    public IReadOnlySet<string> Processed(string source, string target, DateTime since)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_data.Exists) return result;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            SELECT i.source FROM job_items i JOIN jobs j ON j.id = i.job
            WHERE j.source = $a AND j.target = $b AND j.started >= $c
              AND (i.state = {(int)ItemState.Done} AND i.undo <> {(int)UndoState.Done} OR j.copy AND i.kind = {(int)MoveKind.Duplicate})
            """;
        command.Parameters.AddWithValue("$a", source);
        command.Parameters.AddWithValue("$b", target);
        command.Parameters.AddWithValue("$c", since.Ticks);
        using var reader = command.ExecuteReader();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    private List<WorkJob> ReadJobs(string rest, params object[] values)
    {
        if (!_data.Exists) return [];
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"{JobColumns} {rest}";
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (char)('a' + i), values[i]);
        using var reader = command.ExecuteReader();
        var result = new List<WorkJob>();
        while (reader.Read())
            result.Add(new WorkJob(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5),
                Time(reader.GetInt64(6)).ToLocalTime(), reader.IsDBNull(7) ? null : Time(reader.GetInt64(7)).ToLocalTime(), (JobState)reader.GetInt32(8),
                reader.IsDBNull(9) ? null : (JobState)reader.GetInt32(9), reader.GetInt32(10), reader.GetInt32(11), reader.GetInt32(12)));
        return result;
    }

    public IReadOnlyList<WorkItem> Items(long job)
    {
        if (!_data.Exists) return [];
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id,seq,kind,source,dest,size,modified,book,copy,state,note,hash,after,undo,undo_note FROM job_items WHERE job = $a ORDER BY seq";
        command.Parameters.AddWithValue("$a", job);
        using var reader = command.ExecuteReader();
        var result = new List<WorkItem>();
        while (reader.Read())
            result.Add(new WorkItem(reader.GetInt64(0), reader.GetInt32(1), (MoveKind)reader.GetInt32(2), reader.GetString(3), Text(4), reader.GetInt64(5),
                Time(reader.GetInt64(6)), reader.GetInt32(7), reader.GetBoolean(8), (ItemState)reader.GetInt32(9), Text(10), Text(11),
                reader.IsDBNull(12) ? null : Time(reader.GetInt64(12)), (UndoState)reader.GetInt32(13), Text(14)));
        return result;

        string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
    }

    private static DateTime Time(long ticks) => new(ticks, DateTimeKind.Utc);

    internal Session Open(long job) => new(_data.Open(), job);

    /// <summary>
    /// 실행하는 동안 쓰는 연결. 한 파일의 "완료"와 다음 파일의 "시작"을 함께 저장해 디스크 쓰기를 줄인다.
    /// 그 사이에 끊기면 앞 파일은 "시작"으로 남고, 다음에 실제 파일을 보고 판단한다.
    /// </summary>
    internal sealed class Session(SqliteConnection db, long job) : IDisposable
    {
        private SqliteTransaction? _pending;

        private void Run(string sql, params object?[] values) => DataFile.Run(db, _pending ??= db.BeginTransaction(), sql, values);

        /// <summary>여기까지의 기록을 디스크에 저장한다.</summary>
        public void Flush()
        {
            _pending?.Commit();
            _pending?.Dispose();
            _pending = null;
        }

        /// <param name="newFolders">이 파일 때문에 새로 만들 폴더.</param>
        public void Start(WorkItem item, bool isUndo, IEnumerable<string> newFolders)
        {
            Run($"UPDATE job_items SET {(isUndo ? "undo" : "state")}=1 WHERE id=$a", item.Id);
            foreach (var folder in newFolders) Run("INSERT INTO job_folders(job,path,removed) VALUES($a,$b,0)", job, folder);
            Flush();
        }

        public void Finish(WorkItem item, ItemState state, string? note, MovedFile? moved)
        {
            Run("UPDATE job_items SET state=$a, note=$b, hash=$c, after=$d WHERE id=$e", (int)state, note, moved?.Hash, moved?.Modified.Ticks, item.Id);
            if (state == ItemState.Done && !item.IsCopy) Relink(item.From, item.To!, moved!.Modified);
        }

        public void FinishUndo(WorkItem item, UndoState state, string? note, MovedFile? moved)
        {
            Run("UPDATE job_items SET undo=$a, undo_note=$b WHERE id=$c", (int)state, note, item.Id);
            if (moved is not null) Relink(item.To!, item.From, moved.Modified);
        }

        /// <summary>직접 수정한 분류가 옮긴 파일을 계속 가리키게 한다(R13).</summary>
        private void Relink(string from, string to, DateTime modified)
        {
            Run("UPDATE corrections SET path=$a, modified=$b WHERE path=$c", to, modified.Ticks, from);
            Run("UPDATE OR REPLACE ocr_results SET path=$a, modified=$b WHERE path=$c", to, modified.Ticks, from);
            Run("UPDATE series_edits SET path=$a, modified=$b WHERE path=$c", to, modified.Ticks, from);
        }

        public void SkipRest() => Run($"UPDATE job_items SET state={(int)ItemState.NotRun} WHERE job=$a AND state={(int)ItemState.Pending}", job);

        public void SetState(JobState state)
        {
            Run("UPDATE jobs SET state=$a, finished=$b WHERE id=$c", (int)state, DateTime.UtcNow.Ticks, job);
            Flush();
        }

        public void SetUndo(JobState state)
        {
            Run("UPDATE jobs SET undo=$a WHERE id=$b", (int)state, job);
            Flush();
        }

        public void AddRemovedFolder(string path)
        {
            Run("INSERT INTO job_folders(job,path,removed) VALUES($a,$b,1)", job, path);
            Flush();
        }

        public IReadOnlyList<string> Folders(bool removed)
        {
            Flush();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT DISTINCT path FROM job_folders WHERE job=$a AND removed=$b";
            command.Parameters.AddWithValue("$a", job);
            command.Parameters.AddWithValue("$b", removed);
            using var reader = command.ExecuteReader();
            var result = new List<string>();
            while (reader.Read()) result.Add(reader.GetString(0));
            return result;
        }

        public void Dispose()
        {
            _pending?.Dispose(); // 저장하지 못한 "완료"는 다음에 실제 파일을 보고 다시 정한다.
            db.Dispose();
        }
    }
}
