using System.Globalization;
using System.Text;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using CsvHelper;

namespace BookShelfSorter.Core.Library;

/// <summary>통계에서 여는 책 목록의 한 줄.</summary>
/// <param name="Key">같은 책의 여러 형식은 값이 같다. 권수는 이 값으로 센다(R19).</param>
/// <param name="Place">지금 위치나 이동할 위치.</param>
public sealed record StatBook(ScannedBook File, object Key, string Title, string Authors, string Genre, string SubGenre, string Series, string Volume, string State, string Place, string Note)
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Title;
    private TextSearch? _search;
    public decimal VolumeOrder { get; init; } = -1;
    public string FileName => File.FileName;
    public long Size => File.Size;
    public string Format => FormatOf(File);
    public TextSearch Search => _search ??= new TextSearch(FileName, Title, Authors, Series, Genre, SubGenre, Format);

    public static string FormatOf(ScannedBook file) => file.Extension.TrimStart('.').ToUpperInvariant();
}

/// <summary>통계 표의 한 줄. 숫자는 모두 <see cref="Items"/>에서 센다. 그래서 차트, 표, 책 목록, CSV가 어긋나지 않는다.</summary>
/// <param name="Name">항목 이름.</param>
/// <param name="Total">비율의 기준이 되는 권수.</param>
public sealed record StatRow(string Name, IReadOnlyList<StatBook> Items, int Total)
{
    /// <summary>화면 읽기 프로그램이 읽는 이름.</summary>
    public override string ToString() => Name;
    public int Books { get; } = CountBooks(Items);
    public int Files => Items.Count;
    public long Size { get; } = Items.Sum(x => x.Size);
    public double Share => Total == 0 ? 0 : (double)Books / Total;
    /// <summary>실행하기 전에 예상한 권수. 비교하지 않는 표이면 null.</summary>
    public int? Expected { get; init; }
    public int? Difference => Books - Expected;
    /// <summary>시리즈에서 중간에 빠진 권. 없으면 비어 있다.</summary>
    public string Missing { get; init; } = "";

    public static int CountBooks(IEnumerable<StatBook> items) => items.Select(x => x.Key).Distinct().Count();
}

/// <param name="Basis">무엇을 센 표인지 알려 주는 말.</param>
public sealed record StatTable(string Name, string Basis, IReadOnlyList<StatRow> Rows)
{
    public bool HasExpected => Rows.Any(x => x.Expected is not null);
    public bool HasMissing => Rows.Any(x => x.Missing.Length > 0);

    /// <summary>책을 이름으로 묶어 많은 순서로 늘어놓는다.</summary>
    /// <param name="last">권수와 관계없이 맨 뒤에 둘 이름.</param>
    internal static StatTable GroupBy(string name, string basis, IReadOnlyList<StatBook> books, Func<StatBook, string> key, params string[] last)
    {
        var total = StatRow.CountBooks(books);
        return new StatTable(name, basis, [.. books.GroupBy(key).Select(x => new StatRow(x.Key, [.. x], total))
            .OrderBy(x => Array.IndexOf(last, x.Name)).ThenByDescending(x => x.Books).ThenBy(x => x.Name, StringComparer.CurrentCulture)]);
    }

    internal static StatTable Genres(string basis, IReadOnlyList<StatBook> books) =>
        GroupBy("장르", basis, books, x => x.Genre, Classification.GenreCatalog.Unclassified);

    internal static StatTable SubGenres(string basis, IReadOnlyList<StatBook> books) =>
        GroupBy("서브 장르", basis, books, x => x.SubGenre.Length == 0 ? x.Genre : $"{x.Genre} › {x.SubGenre.Split(" › ")[0]}", Classification.GenreCatalog.Unclassified);

    internal static StatTable Details(string basis, IReadOnlyList<StatBook> books) =>
        GroupBy("세부 장르", $"{basis} 세부 장르를 모르는 책은 '기타'로 셉니다.", books, x => x.SubGenre.Length == 0 ? x.Genre
            : $"{x.Genre} › {x.SubGenre}{(x.SubGenre.Contains(" › ") || x.SubGenre == Classification.GenreCatalog.Other ? "" : $" › {Classification.GenreCatalog.Other}")}", Classification.GenreCatalog.Unclassified);

    internal static StatTable Formats(string basis, IReadOnlyList<StatBook> books) =>
        GroupBy("형식", $"{basis} 같은 책의 여러 형식은 형식마다 셉니다.", books, x => x.Format);
}

/// <summary>통계 화면 하나의 모든 표(R50~R52).</summary>
public sealed record StatReport(string Name, IReadOnlyList<StatTable> Tables)
{
    /// <summary>이 화면에서 볼 수 있는 모든 책.</summary>
    public required IReadOnlyList<StatBook> Books { get; init; }
    private static readonly string[] Header = ["화면", "통계", "항목", "권수", "파일 수", "비율(%)", "용량(바이트)", "예상 권수", "차이", "빠진 권"];

    public StatTable this[string name] => Tables.Single(x => x.Name == name);

    /// <summary>Excel에서 한글이 깨지지 않도록 BOM이 있는 UTF-8로 쓴다(R54).</summary>
    public void WriteCsv(Stream stream)
    {
        stream.Write(Encoding.UTF8.Preamble);
        // "=..."로 시작하는 시리즈 이름이 Excel에서 수식으로 실행되지 않게 한다.
        using var csv = CsvWriter.Create(stream, CsvWriterOptions.Default with { Injection = CsvInjection.Escape }, true);
        csv.WriteRecord(Header);
        foreach (var table in Tables)
            foreach (var row in table.Rows)
                csv.WriteRecord([Name, table.Name, row.Name, Text(row.Books), Text(row.Files), row.Expected is null ? (100 * row.Share).ToString("0.0", CultureInfo.InvariantCulture) : "",
                    row.Size.ToString(CultureInfo.InvariantCulture), Text(row.Expected), Text(row.Difference), row.Missing]);

        static string Text(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    }
}
