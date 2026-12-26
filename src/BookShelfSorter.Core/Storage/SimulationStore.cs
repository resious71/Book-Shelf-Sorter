using System.IO.Compression;
using System.Text.Json;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.Core.Storage;

/// <summary>저장한 결과 목록의 한 줄.</summary>
public sealed record SimulationEntry(long Id, DateTime SavedAt, string Source, string Target, int Books);

/// <param name="Classified">정리 대상으로 분류한 결과.</param>
/// <param name="Skipped">정리하지 않는 파일.</param>
/// <param name="Hashes">중복 확인에 쓴 해시. 다시 읽지 않게 한다.</param>
public sealed record SimulationResult(string Source, string Target,
    IReadOnlyList<ClassifiedBook> Classified, IReadOnlyList<ScannedBook> Skipped, IReadOnlyDictionary<string, string> Hashes)
{
    /// <summary>온라인 도서 정보를 쓴 결과인지 여부. 불러온 뒤 고쳐도 저장된 조회 결과를 계속 쓴다.</summary>
    public bool UsesOnline { get; init; }
    public bool UsesAi { get; init; }
    /// <summary>유사 중복을 비교해 중복 폴더로 보내기로 한 파일(R64).</summary>
    public IReadOnlyList<string> ToDuplicates { get; init; } = [];
}

/// <summary>시뮬레이션 결과를 data.sqlite에 저장해, 다시 분류하지 않고 이어서 쓴다(R48).</summary>
public sealed class SimulationStore(string dataDirectory)
{
    private const int Version = 1;
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    private readonly DataFile _data = new(dataDirectory);

    // 같은 묶음을 가리키는 책이 많으므로 묶음은 번호로 저장한다.
    private sealed record SavedFile(ScannedBook File, ShelfLocation? Shelf);
    private sealed record SavedBook(int File, int Group, Classification.Classification Classification, string? Series, int Volumes,
        IReadOnlyList<string> Reasons, bool FolderExists, bool SeriesEdited, bool? IsFlat = null);
    private sealed record SavedData(int Version, IReadOnlyList<SavedFile> Files, IReadOnlyList<int[]> Groups, IReadOnlyList<SavedBook> Books,
        IReadOnlyList<ScannedBook> Skipped, IReadOnlyDictionary<string, string> Hashes, bool UsesOnline = false, bool UsesAi = false, IReadOnlyList<string>? ToDuplicates = null);

    public long Save(SimulationResult result)
    {
        var data = Pack(result);
        using var db = _data.Open();
        DataFile.Run(db, null, "INSERT INTO simulations(saved,source,target,books,data) VALUES($a,$b,$c,$d,$e)",
            DateTime.UtcNow.Ticks, result.Source, result.Target, result.Classified.Count, data);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT last_insert_rowid()";
        return (long)command.ExecuteScalar()!;
    }

    internal static byte[] Pack(SimulationResult result)
    {
        var files = new List<SavedFile>();
        var index = new Dictionary<BookItem, int>();
        int IndexOf(BookItem item)
        {
            if (index.TryGetValue(item, out var known)) return known;
            files.Add(new SavedFile(item.Book, item.Shelf));
            return index[item] = files.Count - 1;
        }
        var groups = new List<int[]>();
        var groupIndex = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var books = new List<SavedBook>();
        foreach (var book in result.Classified)
        {
            if (!groupIndex.TryGetValue(book.Group, out var group))
            {
                groupIndex[book.Group] = group = groups.Count;
                groups.Add([.. book.Group.Select(IndexOf)]);
            }
            books.Add(new SavedBook(IndexOf(book.Item), group, book.Classification, book.Series, book.SeriesVolumes, book.ReviewReasons, book.SeriesFolderExists, book.SeriesEdited, book.IsFlat));
        }
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(zip, new SavedData(Version, files, groups, books, result.Skipped, result.Hashes, result.UsesOnline, result.UsesAi, result.ToDuplicates), Json);
        return buffer.ToArray();
    }

    public IReadOnlyList<SimulationEntry> List()
    {
        if (!_data.Exists) return [];
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id,saved,source,target,books FROM simulations ORDER BY saved DESC, id DESC";
        using var reader = command.ExecuteReader();
        var result = new List<SimulationEntry>();
        while (reader.Read())
            result.Add(new SimulationEntry(reader.GetInt64(0), new DateTime(reader.GetInt64(1), DateTimeKind.Utc).ToLocalTime(), reader.GetString(2), reader.GetString(3), reader.GetInt32(4)));
        return result;
    }

    /// <summary>없거나 읽을 수 없으면 null.</summary>
    public SimulationResult? Load(long id)
    {
        if (!_data.Exists) return null;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT source,target,data FROM simulations WHERE id=$a";
        command.Parameters.AddWithValue("$a", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Unpack(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<byte[]>(2)) : null;
    }

    internal static SimulationResult? Unpack(string source, string target, byte[] packed)
    {
        SavedData? data;
        try
        {
            using var zip = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress);
            data = JsonSerializer.Deserialize<SavedData>(zip, Json);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return null;
        }
        if (data is not { Version: Version }) return null;
        var items = data.Files.AsParallel().AsOrdered().Select(x => new BookItem(x.File, x.Shelf)).ToList();
        var groups = data.Groups.Select(x => (IReadOnlyList<BookItem>)[.. x.Select(i => items[i])]).ToList();
        var books = data.Books.Select(x => new ClassifiedBook(items[x.File], x.Classification, x.Series, x.Volumes, x.Reasons)
        {
            Group = groups[x.Group], SeriesFolderExists = x.FolderExists, IsFlat = x.IsFlat ?? x.FolderExists, // 이전 파일에는 2단계 위치만 있다.
            SeriesEdited = x.SeriesEdited,
        }).ToList();
        return new SimulationResult(source, target, books, data.Skipped, data.Hashes) { UsesOnline = data.UsesOnline, UsesAi = data.UsesAi, ToDuplicates = data.ToDuplicates ?? [] };
    }

    public void Delete(long id)
    {
        if (!_data.Exists) return;
        using var db = _data.Open();
        DataFile.Run(db, null, "DELETE FROM simulations WHERE id=$a", id);
    }
}
