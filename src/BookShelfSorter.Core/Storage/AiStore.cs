using System.Globalization;
using System.Text.Json;
using BookShelfSorter.Core.Ai;
using Microsoft.Data.Sqlite;

namespace BookShelfSorter.Core.Storage;

/// <summary>AI의 답과 사용 요금을 data.sqlite에 저장한다(R8, R40). 금액은 백만분의 1달러 단위다.</summary>
public sealed class AiStore(string dataDirectory)
{
    private readonly DataFile _data = new(dataDirectory);

    /// <summary>한 번의 분류 동안 파일을 열어 둔다. 여러 스레드에서 불러도 된다.</summary>
    public Session Open() => new(_data.Open());

    public long UsedThisMonth()
    {
        if (!_data.Exists) return 0;
        using var session = Open();
        return session.Used();
    }

    public sealed class Session(SqliteConnection db) : IDisposable
    {
        private readonly Lock _gate = new();

        public void Dispose() => db.Dispose();

        /// <summary>저장한 답과 답한 모델. "모름"은 장르 목록이 그대로일 때만 다시 쓴다.</summary>
        /// <param name="anyModel">고른 모델의 답이 없으면 다른 모델의 답이라도 쓴다.</param>
        public (AiChoice Choice, AiModel Model)? Find(string model, string query, GenreLabels labels, bool anyModel = false)
        {
            lock (_gate)
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT catalog,answer,model FROM ai_answers WHERE query=$b AND (model=$a OR $c) ORDER BY model=$a DESC";
                command.Parameters.AddWithValue("$a", model);
                command.Parameters.AddWithValue("$b", query);
                command.Parameters.AddWithValue("$c", anyModel);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<AiChoice>(reader.GetString(1)) is { } choice &&
                            (reader.GetString(0) == labels.Fingerprint || labels.Find(choice.Label) is not null)) return (choice, AiModel.Of(reader.GetString(2)));
                    }
                    catch (JsonException) { } // 읽을 수 없는 답은 없는 것으로 본다.
                }
                return null;
            }
        }

        public void Save(string model, string query, GenreLabels labels, AiChoice choice)
        {
            lock (_gate)
                DataFile.Run(db, null, "INSERT OR REPLACE INTO ai_answers(model,query,catalog,answer) VALUES($a,$b,$c,$d)", model, query, labels.Fingerprint, JsonSerializer.Serialize(choice));
        }

        public long Used()
        {
            lock (_gate)
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT coalesce(sum(cost),0) FROM ai_usage WHERE month=$a";
                command.Parameters.AddWithValue("$a", Month());
                return (long)command.ExecuteScalar()!;
            }
        }

        /// <summary>요청하기 전에 나올 수 있는 최대 요금을 먼저 적는다. 도중에 꺼져도 한도를 넘겨 쓰지 않는다.</summary>
        /// <returns>한도를 넘을 수 있으면 null.</returns>
        public long? Reserve(string model, long maxCost, long limit)
        {
            lock (_gate)
            {
                using var command = db.CreateCommand();
                command.CommandText = """
                    INSERT INTO ai_usage(month,model,cost) SELECT $m,$model,$cost
                    WHERE (SELECT coalesce(sum(cost),0) FROM ai_usage WHERE month=$m)+$cost<=$limit RETURNING id
                    """;
                command.Parameters.AddWithValue("$m", Month());
                command.Parameters.AddWithValue("$model", model);
                command.Parameters.AddWithValue("$cost", maxCost);
                command.Parameters.AddWithValue("$limit", limit);
                return command.ExecuteScalar() as long?;
            }
        }

        /// <summary>적어 둔 최대 요금을 실제 사용량으로 바꾼다.</summary>
        public void Settle(long id, long cost, long input, long output)
        {
            lock (_gate) DataFile.Run(db, null, "UPDATE ai_usage SET cost=$a,input=$b,output=$c WHERE id=$d", cost, input, output, id);
        }

        private static string Month() => DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }
}
