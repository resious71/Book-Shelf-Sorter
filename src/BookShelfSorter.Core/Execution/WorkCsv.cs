using System.Globalization;
using System.Text;
using CsvHelper;

namespace BookShelfSorter.Core.Execution;

public static class WorkCsv
{
    private static readonly string[] Header = ["결과", "파일명", "이전 위치", "지금 위치", "비고", "크기(바이트)", "작업 시작", "방식"];

    /// <summary>Excel에서 한글이 깨지지 않도록 BOM이 있는 UTF-8로 쓴다.</summary>
    public static void Write(Stream stream, WorkJob job, IEnumerable<WorkItem> items)
    {
        stream.Write(Encoding.UTF8.Preamble);
        // "=..."로 시작하는 파일명이 Excel에서 수식으로 실행되지 않게 한다.
        using var csv = CsvWriter.Create(stream, CsvWriterOptions.Default with { Injection = CsvInjection.Escape }, true);
        csv.WriteRecord(Header);
        foreach (var item in items)
            csv.WriteRecord([WorkResults.Label(WorkResults.KindOf(item, job)), item.FileName, item.From, item.CurrentPath, WorkResults.NoteOf(item),
                item.Size.ToString(CultureInfo.InvariantCulture), job.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), item.IsCopy ? "복사" : "이동"]);
    }
}
