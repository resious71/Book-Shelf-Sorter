using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Storage;

/// <summary>직접 고친 책 한 권. 해시가 없으면 경로, 크기, 수정 시각으로 찾는다.</summary>
public sealed record SavedCorrection(string Path, long Size, long Modified, string? Hash, string Genre, string? SubGenre, long SavedAt);
public sealed record SavedSeriesCorrection(string Title, string Authors, string Genre, string? SubGenre, long SavedAt);
public sealed record SavedSeriesEdit(string Path, long Size, long Modified, string? Hash, string? Name, bool IsRename, long SavedAt);

/// <summary>직접 수정한 분류 전체.</summary>
public sealed record SavedCorrections(IReadOnlyList<SavedCorrection> Books, IReadOnlyList<SavedSeriesCorrection> Series, IReadOnlyList<SavedSeriesEdit> Edits)
{
    [JsonIgnore] public int Count => Books.Count + Edits.Count;
}

/// <summary>백업하는 내용(R65). API 키, 온라인·AI 동의, 폴더 위치는 넣지 않는다.</summary>
public sealed record BackupData(IReadOnlyList<GenreDefinition> Genres, IReadOnlyList<ClassificationRule> Rules, SavedCorrections Corrections);

public sealed record SettingsBackup(DateTime CreatedAt, BackupData Data);

/// <summary>백업 파일을 쓸 수 없는 이유를 사용자에게 보여줄 말로 담는다.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>장르 목록, 규칙, 직접 수정한 분류를 파일로 저장하고 불러온다(R65).</summary>
public sealed class BackupService(SettingsStore settings, CorrectionStore corrections)
{
    private const string AppName = "BookDen";
    /// <summary>이름을 바꾸기 전(1.8.0까지)에 만든 백업에 적힌 이름.</summary>
    private const string FormerName = "Book Shelf Sorter";
    private const int Version = 3; // 2: 세부 장르, 3: 더 잘게 나눈 장르
    private const long MaxSize = 200L * 1024 * 1024;

    private sealed record Envelope(string? App, int Version, DateTime CreatedAt, string? Checksum, BackupData? Data);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), Converters = { new JsonStringEnumConverter() },
    };

    public static string FileName(DateTime now) => $"BookDen_백업_{now:yyyyMMdd_HHmm}.json";

    /// <summary>복원하기 전에 자동으로 만든 백업을 두는 폴더.</summary>
    public string AutomaticFolder => Path.Combine(settings.DataDirectory, "backups");

    /// <param name="current">화면에서 쓰는 설정.</param>
    public void Save(string path, AppSettings current)
    {
        var data = new BackupData(current.Genres, current.Rules, corrections.Export());
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Envelope(AppName, Version, DateTime.Now, Checksum(data), data), Json));
            File.Move(temporary, path, overwrite: true); // 저장 창에서 덮어쓸지 이미 물었다.
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>파일을 끝까지 확인한다. 설정은 바꾸지 않는다.</summary>
    /// <exception cref="BackupException">백업 파일이 아니거나 손상되었을 때.</exception>
    public static SettingsBackup Load(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxSize) throw new BackupException("백업 파일이라고 보기에는 너무 큽니다.");
            var file = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path), Json);
            if (file is not { App: AppName or FormerName }) throw new BackupException("BookDen의 백업 파일이 아닙니다.");
            if (file.Version > Version) throw new BackupException("더 새로운 버전에서 만든 백업 파일입니다. 앱을 새 버전으로 바꾼 뒤 불러와 주세요.");
            if (file.Data is not { Genres: not null, Rules: not null, Corrections: { Books: not null, Series: not null, Edits: not null } } data || Checksum(data) != file.Checksum)
                throw new BackupException("백업 파일이 손상되었거나 내용이 바뀌었습니다.");
            if (data.Genres.Count == 0 || data.Genres.Any(x => x is not { Name: not null, SubGenres: not null }) || new GenreCatalog(data.Genres).Genres.Count != data.Genres.Count ||
                data.Rules.Any(x => x is not { Text: not null, Genre: not null }) || data.Corrections.Books.Any(x => x is not { Path: not null, Genre: not null }) ||
                data.Corrections.Series.Any(x => x is not { Title: not null, Authors: not null, Genre: not null }) || data.Corrections.Edits.Any(x => x is not { Path: not null }))
                throw new BackupException("백업 파일에 쓸 수 없는 내용이 있습니다.");
            return new SettingsBackup(file.CreatedAt, file.Version < Version ? data with { Genres = SettingsStore.Upgrade(data.Genres, file.Version < 2, true) } : data);
        }
        catch (JsonException e)
        {
            throw new BackupException("백업 파일이 아니거나 손상되었습니다.", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BackupException($"파일을 읽을 수 없습니다. {e.Message}", e);
        }
    }

    /// <summary>지금 설정을 먼저 백업하고, 백업한 내용으로 바꾼다. 도중에 실패하면 처음 상태로 남는다.</summary>
    /// <returns>복원한 설정과, 복원 전에 자동으로 만든 백업 파일.</returns>
    public (AppSettings Settings, string SavedAs) Restore(SettingsBackup backup, AppSettings current)
    {
        Directory.CreateDirectory(AutomaticFolder);
        var savedAs = Path.Combine(AutomaticFolder, $"BookDen_백업_복원전_{DateTime.Now:yyyyMMdd_HHmmssfff}.json");
        Save(savedAs, current);
        var restored = current with { Genres = new GenreCatalog(backup.Data.Genres).Genres, Rules = backup.Data.Rules };
        try
        {
            corrections.Import(backup.Data.Corrections, () => settings.Save(restored));
        }
        catch
        {
            settings.Save(current);
            throw;
        }
        return (restored, savedAs);
    }

    /// <summary>복원하기 전에 보여줄 내용.</summary>
    public static string Describe(SettingsBackup backup, AppSettings current, int currentCorrections)
    {
        var text = new StringBuilder();
        text.AppendLine($"{backup.CreatedAt:yyyy년 M월 d일 HH:mm}에 만든 백업입니다.").AppendLine();
        text.AppendLine($"장르: 지금 {current.Genres.Count:N0}개 → 백업 {backup.Data.Genres.Count:N0}개");
        List(text, "생기는 장르", backup.Data.Genres.Select(x => x.Name).Except(current.Genres.Select(x => x.Name)));
        List(text, "없어지는 장르", current.Genres.Select(x => x.Name).Except(backup.Data.Genres.Select(x => x.Name)));
        text.AppendLine($"분류 규칙: 지금 {current.Rules.Count:N0}개 → 백업 {backup.Data.Rules.Count:N0}개");
        text.AppendLine($"직접 고친 책: 지금 {currentCorrections:N0}건 → 백업 {backup.Data.Corrections.Count:N0}건");
        text.AppendLine().Append("지금 내용은 백업한 내용으로 모두 바뀝니다. 바꾸기 전에 지금 내용을 자동으로 백업합니다. 책 파일은 옮기지 않습니다.");
        return text.ToString();

        static void List(StringBuilder text, string title, IEnumerable<string> names)
        {
            var all = names.ToList();
            if (all.Count > 0) text.AppendLine($"  · {title}: {string.Join(", ", all.Take(8))}{(all.Count > 8 ? $" 등 {all.Count:N0}개" : "")}");
        }
    }

    private static string Checksum(BackupData data) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data, Json)));
}
