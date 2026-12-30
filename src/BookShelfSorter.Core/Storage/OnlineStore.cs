using System.Globalization;
using System.Text.Json;
using BookShelfSorter.Core.Online;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Storage;

/// <summary>온라인 조회 결과와 하루 조회 수를 data.sqlite에 저장한다(R40). 인증키와 서버의 응답 원문은 저장하지 않는다.</summary>
public sealed class OnlineStore(string dataDirectory)
{
    /// <summary>찾은 결과와 찾지 못한 결과를 다시 조회하기까지의 기간. 새로 등록되는 책이 있어 찾지 못한 쪽을 짧게 둔다.</summary>
    public static readonly TimeSpan KeepFound = TimeSpan.FromDays(180), KeepMissing = TimeSpan.FromDays(30);

    /// <summary>예스24 약관은 잠깐 다시 쓰는 것만 허용하므로 찾은 결과도 짧게 둔다(R97).</summary>
    private static TimeSpan KeepOf(OnlineProvider provider, OnlineAnswer? answer) => answer is { Match: > 0 } && provider != OnlineProvider.Yes24 ? KeepFound : KeepMissing;

    private readonly DataFile _data = new(dataDirectory);

    /// <summary>한 번의 분류 동안 파일을 열어 둔다. 여러 스레드에서 불러도 된다.</summary>
    public Session Open() => new(_data.Open());

    /// <summary>키나 한도를 바꾸면, 서비스가 알린 오늘의 한도를 잊고 다시 시도한다.</summary>
    public void Unblock(OnlineProvider provider)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        DataFile.Run(db, null, "UPDATE online_usage SET blocked=0 WHERE provider=$a", provider.ToString());
    }

    public sealed class Session(SqliteConnection db) : IDisposable
    {
        private readonly Lock _gate = new();

        public void Dispose() => db.Dispose();

        /// <summary>저장한 결과. 없거나 오래되었으면 null.</summary>
        public OnlineAnswer? Find(OnlineProvider provider, string query, DateTime now)
        {
            lock (_gate)
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT saved,answer FROM online_answers WHERE provider=$a AND query=$b";
                command.Parameters.AddWithValue("$a", provider.ToString());
                command.Parameters.AddWithValue("$b", query);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) return null;
                try
                {
                    var answer = JsonSerializer.Deserialize<OnlineAnswer>(reader.GetString(1));
                    var keep = KeepOf(provider, answer);
                    return now.Ticks - reader.GetInt64(0) > keep.Ticks ? null : answer;
                }
                catch (JsonException)
                {
                    return null;
                }
            }
        }

        public void Save(OnlineProvider provider, string query, OnlineAnswer answer, DateTime now)
        {
            lock (_gate)
                DataFile.Run(db, null, "INSERT OR REPLACE INTO online_answers(provider,query,saved,answer) VALUES($a,$b,$c,$d)",
                    provider.ToString(), query, now.Ticks, JsonSerializer.Serialize(answer));
        }

        /// <summary>오늘 보낸 요청 수와, 서비스가 한도에 닿았다고 알렸는지 여부.</summary>
        public (int Count, bool IsBlocked) Usage(OnlineProvider provider, DateTime now)
        {
            lock (_gate)
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT count,blocked FROM online_usage WHERE provider=$a AND day=$b";
                command.Parameters.AddWithValue("$a", provider.ToString());
                command.Parameters.AddWithValue("$b", Day(now));
                using var reader = command.ExecuteReader();
                return reader.Read() ? (reader.GetInt32(0), reader.GetInt32(1) != 0) : (0, false);
            }
        }

        public void AddRequest(OnlineProvider provider, DateTime now) => Change(provider, now, 1, 0);
        public void Block(OnlineProvider provider, DateTime now) => Change(provider, now, 0, 1);

        private void Change(OnlineProvider provider, DateTime now, int count, int blocked)
        {
            lock (_gate)
                DataFile.Run(db, null, """
                    INSERT INTO online_usage(provider,day,count,blocked) VALUES($a,$b,$c,$d)
                    ON CONFLICT(provider,day) DO UPDATE SET count=count+$c, blocked=max(blocked,$d)
                    """, provider.ToString(), Day(now), count, blocked);
        }

        private static string Day(DateTime now) => now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
