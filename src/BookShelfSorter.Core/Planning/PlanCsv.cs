using System.Globalization;
using System.Text;
using BookShelfSorter.Core.Classification;
using CsvHelper;

namespace BookShelfSorter.Core.Planning;

public static class PlanCsv
{
    private static readonly string[] Header =
    [
        "처리", "파일명", "현재 위치", "이동할 위치", "제목", "저자", "장르", "서브 장르", "시리즈", "권수",
        "신뢰도", "분류 근거", "확인할 내용", "비고", "파일 상태", "형식", "크기(바이트)",
    ];

    /// <summary>Excel에서 한글이 깨지지 않도록 BOM이 있는 UTF-8로 쓴다.</summary>
    public static void Write(Stream stream, MovePlan plan)
    {
        stream.Write(Encoding.UTF8.Preamble);
        // "=..."로 시작하는 파일명이 Excel에서 수식으로 실행되지 않게 한다.
        using var csv = CsvWriter.Create(stream, CsvWriterOptions.Default with { Injection = CsvInjection.Escape }, true);
        csv.WriteRecord(Header);
        foreach (var move in plan.Moves)
        {
            var book = move.Book;
            var item = book?.Item;
            string?[] values =
            [
                Labels.Kind(move), move.File.FileName, move.File.FullPath, move.To is null ? "" : Path.Combine(plan.Target, move.To),
                item?.Title ?? move.File.Metadata.Title, string.Join(", ", item?.DisplayAuthors ?? move.File.Metadata.Authors),
                book is null ? "" : book.Classification.Genre ?? GenreCatalog.Unclassified,
                book?.Classification.Genre is null ? "" : GenreCatalog.Show(book.Classification.SubGenre),
                book?.Series, item?.Volume?.Text, book is null ? "" : Labels.ConfidenceOf(book.Classification), book?.Classification.Basis,
                book is null ? "" : string.Join(" / ", book.ReviewReasons), move.Note, Labels.Status(move.File.Status),
                move.File.Extension.TrimStart('.').ToUpperInvariant(), move.File.Size.ToString(CultureInfo.InvariantCulture),
            ];
            csv.WriteRecord([.. values.Select(x => x ?? "")]);
        }
    }
}
