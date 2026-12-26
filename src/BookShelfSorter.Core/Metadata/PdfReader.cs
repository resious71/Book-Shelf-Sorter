using BookShelfSorter.Core.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace BookShelfSorter.Core.Metadata;

internal static class PdfReader
{
    private const int IsbnPages = 4;

    public static ReadResult Read(Stream stream)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        }
        catch (PdfDocumentEncryptedException)
        {
            return new ReadResult(BookMetadata.Empty, "암호가 있는 PDF");
        }
        using (document)
        {
            var info = document.Information;
            if (document.NumberOfPages == 0) throw new DamagedBookException("쪽이 없는 PDF");
            var number = FindNumber(document);
            return new ReadResult(new BookMetadata
            {
                Title = MetadataText.CleanTitle(info.Title),
                Authors = MetadataText.CleanAuthors(MetadataText.Split(info.Author, ';', ',')),
                Subjects = MetadataText.Split(info.Keywords, ';', ','),
                Isbn = MetadataText.FindIsbn(info.Subject) ?? MetadataText.FindIsbn(info.Keywords) ?? number?.Isbn,
                AddCode = number?.AddCode,
                PageCount = document.NumberOfPages,
            });
        }
    }

    /// <summary>앞쪽에 글자가 거의 없으면 그림만 있는 스캔 PDF로 본다.</summary>
    public static bool LooksScanned(string path, int pages)
    {
        const int MaxLetters = 100;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            var letters = 0;
            for (var i = 1; i <= Math.Min(pages, document.NumberOfPages) && letters <= MaxLetters; i++) letters += document.GetPage(i).Text.Count(char.IsLetterOrDigit);
            return letters <= MaxLetters;
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException or OutOfMemoryException))
        {
            return false;
        }
    }

    /// <summary>판권면은 보통 앞쪽이나 맨 뒤에 있다.</summary>
    private static BookNumber? FindNumber(PdfDocument document)
    {
        var count = document.NumberOfPages;
        foreach (var number in Enumerable.Range(1, Math.Min(IsbnPages, count)).Append(count).Distinct())
        {
            try
            {
                if (BookNumber.Find(document.GetPage(number).Text) is { } found) return found;
            }
            catch (Exception)
            {
                // 한 쪽을 해석하지 못해도 책 전체를 손상된 것으로 보지 않는다.
            }
        }
        return null;
    }
}
