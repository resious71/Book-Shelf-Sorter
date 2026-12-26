using System.Text.Json;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Ocr;

namespace BookShelfSorter.Core.Storage;

/// <summary>OCR로 찾은 제목과 ISBN만 저장한다. 읽은 글자 전체는 저장하지 않는다.</summary>
public sealed class OcrStore(string dataDirectory)
{
    private readonly DataFile _data = new(dataDirectory);

    public OcrFinding? Find(ScannedBook book)
    {
        if (!_data.Exists) return null;
        using var db = _data.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT found FROM ocr_results WHERE path=$a AND size=$b AND modified=$c";
        command.Parameters.AddWithValue("$a", book.FullPath);
        command.Parameters.AddWithValue("$b", book.Size);
        command.Parameters.AddWithValue("$c", book.LastWriteTimeUtc.Ticks);
        try { return command.ExecuteScalar() is string text ? JsonSerializer.Deserialize<OcrFinding>(text) : null; }
        catch (JsonException) { return null; }
    }

    public void Save(ScannedBook book, OcrFinding found)
    {
        using var db = _data.Open();
        DataFile.Run(db, null, "INSERT OR REPLACE INTO ocr_results(path,size,modified,found) VALUES($a,$b,$c,$d)",
            book.FullPath, book.Size, book.LastWriteTimeUtc.Ticks, JsonSerializer.Serialize(found));
    }
}
