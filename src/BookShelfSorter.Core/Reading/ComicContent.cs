using System.Globalization;
using BookShelfSorter.Core.Metadata;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace BookShelfSorter.Core.Reading;

/// <summary>만화책. 그림 하나가 한 쪽이다.</summary>
public sealed class ComicContent : BookContent
{
    private readonly IArchive _archive;
    private readonly SemaphoreSlim _lock = new(1);
    private readonly List<IArchiveEntry> _pages;
    private readonly List<ReadHeading> _headings = [];
    /// <summary>한 덩어리로 압축해 앞에서부터만 풀 수 있는 파일은 지나온 그림을 기억한다.</summary>
    private readonly Dictionary<string, byte[]> _passed = new(StringComparer.Ordinal);
    private IReader? _reader;

    internal ComicContent(Stream stream)
    {
        _archive = ArchiveFactory.Open(stream);
        try
        {
            var files = _archive.Entries.Where(x => !x.IsDirectory).ToList();
            if (files.Any(x => x.IsEncrypted)) throw new UnreadableBookException("암호가 있는 만화책은 독서대에서 읽을 수 없습니다.");
            _pages = [.. files.Where(x => x.Size > 0 && x.Key is { } key && CoverReader.IsImageName(key) && !CoverReader.IsLeftover(key))
                .OrderBy(x => x.Key, StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering))];
            var info = files.FirstOrDefault(x => Path.GetFileName(x.Key ?? "").Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
            IsRightToLeft = info is not null && !_archive.IsSolid && IsManga(info);
        }
        catch (CryptographicException e)
        {
            throw new UnreadableBookException("암호가 있는 만화책은 독서대에서 읽을 수 없습니다.", e);
        }
        Kind = ReadKind.Fixed;
        Chapters = [.. _pages.Select((_, i) => new ReadChapter($"p/{i}.html", 1))];
        // 폴더로 나눈 만화는 폴더를 목차로 쓴다.
        var folders = _pages.Select(x => Path.GetDirectoryName(x.Key!.Replace('\\', '/')) ?? "").ToList();
        for (var i = 0; i < folders.Count; i++)
            if (folders[i].Length > 0 && (i == 0 || folders[i] != folders[i - 1])) _headings.Add(new ReadHeading(Path.GetFileName(folders[i]), 0, $"p/{i}.html", ""));
        if (_headings.Count < 2) _headings.Clear();
    }

    private static bool IsManga(IArchiveEntry info)
    {
        try
        {
            using var stream = info.OpenEntryStream();
            return SafeXml.Load(stream).Root?.Elements().FirstOrDefault(x => x.Name.LocalName == "Manga")?.Value.Trim() == "YesAndRightToLeft";
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException) { return false; }
    }

    public override Task<IReadOnlyList<ReadHeading>> GetHeadingsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ReadHeading>>(_headings);

    public override async Task<ReadResource?> GetAsync(string path, int width, CancellationToken ct)
    {
        if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out var page) || page < 0 || page >= _pages.Count) return null;
        if (path.StartsWith("p/", StringComparison.Ordinal)) return ReadResource.Page($"<!DOCTYPE html><html><body><img src=\"../i/{page}\"></body></html>");
        if (!path.StartsWith("i/", StringComparison.Ordinal)) return null;
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var data = await Task.Run(() => _archive.IsSolid ? Pass(_pages[page].Key!) : ReadAll(_pages[page].OpenEntryStream()), ct).ConfigureAwait(false);
            return data is null ? null : new ReadResource(data, ImageType(data));
        }
        finally { _lock.Release(); }
    }

    private byte[]? Pass(string key)
    {
        if (_passed.TryGetValue(key, out var known)) return known;
        _reader ??= _archive.ExtractAllEntries();
        while (_reader.MoveToNextEntry())
        {
            if (_reader.Entry is not { IsDirectory: false, Key: { } name } || !CoverReader.IsImageName(name)) continue;
            var data = _passed[name] = ReadAll(_reader.OpenEntryStream());
            if (name == key) return data;
        }
        return null;
    }

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    public override void Dispose()
    {
        _reader?.Dispose();
        _archive.Dispose();
    }
}
