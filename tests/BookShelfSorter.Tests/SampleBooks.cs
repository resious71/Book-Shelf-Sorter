using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BookShelfSorter.Tests;

/// <summary>각 형식의 작은 시험용 책을 만든다.</summary>
public static class SampleBooks
{
    public const string Isbn = "9788937460449";

    public static byte[] Epub(string metadata, params (string Name, string Text)[] extra) => Zip([
        ("mimetype", "application/epub+zip"),
        ("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
        ("OEBPS/content.opf", Opf(metadata)),
        .. extra]);

    public static string Opf(string metadata) =>
        $"""<?xml version="1.0" encoding="utf-8"?><package xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">{metadata}</metadata></package>""";

    public static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                var item = zip.CreateEntry(name);
                item.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero); // 만든 때가 달라도 내용이 같으면 같은 파일이 되게 한다.
                using var entry = item.Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return buffer.ToArray();
    }

    public static byte[] Fb2(Encoding encoding, string title, string body = "<p>본문</p>") => encoding.GetBytes(
        $"""
        <?xml version="1.0" encoding="{encoding.WebName}"?>
        <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><description><title-info>
        <genre>sf_fantasy</genre><author><first-name>George</first-name><last-name>Martin</last-name></author>
        <book-title>{title}</book-title><lang>ko</lang><sequence name="Ice and Fire" number="2"/></title-info>
        <publish-info><isbn>{Isbn}</isbn></publish-info></description><body>{body}</body></FictionBook>
        """);

    /// <summary>압축하지 않은 PDF. 쪽마다 영문 글자를 넣을 수 있다.</summary>
    public static byte[] Pdf(int pages, string? title = null, string? author = null, string pageText = "Page", bool encrypted = false)
    {
        static string Hex(string text) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
        var objects = new List<string>
        {
            "<</Type/Catalog/Pages 2 0 R>>",
            $"<</Type/Pages/Count {pages}/Kids[{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{5 + i * 2} 0 R"))}]>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            $"<<{(title is null ? "" : "/Title" + Hex(title))}{(author is null ? "" : "/Author" + Hex(author))}>>",
        };
        for (var i = 0; i < pages; i++)
        {
            var content = $"BT /F1 12 Tf 50 700 Td ({pageText}) Tj ET";
            objects.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F1 3 0 R>>>>/Contents {6 + i * 2} 0 R>>");
            objects.Add($"<</Length {content.Length}>>stream\n{content}\nendstream");
        }
        var trailer = "/Root 1 0 R/Info 4 0 R";
        if (encrypted)
        {
            var bytes = new string('A', 64);
            objects.Add($"<</Filter/Standard/V 1/R 2/Length 40/P -4/O<{bytes}>/U<{bytes}>>>");
            trailer += $"/Encrypt {objects.Count} 0 R/ID[<{bytes[..32]}><{bytes[..32]}>]";
        }
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        offsets.ForEach(x => pdf.Append($"{x:D10} 00000 n \n"));
        pdf.Append($"trailer\n<</Size {objects.Count + 1}{trailer}>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    public static byte[] Mobi(string title, bool drm = false, params (int Id, string Value)[] extra)
    {
        const int mobiLength = 232;
        var exth = new MemoryStream();
        foreach (var (id, value) in extra)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            exth.Write(Int32(id));
            exth.Write(Int32(bytes.Length + 8));
            exth.Write(bytes);
        }
        var name = Encoding.UTF8.GetBytes(title);
        var nameOffset = 16 + mobiLength + 12 + (int)exth.Length;
        var record = new byte[nameOffset + name.Length + 4];
        if (drm) record[13] = 2;
        "MOBI"u8.CopyTo(record.AsSpan(16));
        Int32(mobiLength).CopyTo(record, 20);
        Int32(65001).CopyTo(record, 28);
        Int32(nameOffset).CopyTo(record, 84);
        Int32(name.Length).CopyTo(record, 88);
        Int32(0x40).CopyTo(record, 128);
        "EXTH"u8.CopyTo(record.AsSpan(16 + mobiLength));
        Int32((int)exth.Length + 12).CopyTo(record, 16 + mobiLength + 4);
        Int32(extra.Length).CopyTo(record, 16 + mobiLength + 8);
        exth.ToArray().CopyTo(record, 16 + mobiLength + 12);
        name.CopyTo(record, nameOffset);
        return Palm("db_name", "BOOKMOBI", record, [1, 2, 3, 4]);
    }

    public static byte[] Palm(string name, string type, params byte[][] records)
    {
        var header = new byte[78 + 8 * records.Length + 2];
        Encoding.UTF8.GetBytes(name).CopyTo(header, 0);
        Encoding.ASCII.GetBytes(type).CopyTo(header, 60);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(76), (ushort)records.Length);
        var offset = header.Length;
        for (var i = 0; i < records.Length; i++)
        {
            Int32(offset).CopyTo(header, 78 + 8 * i);
            offset += records[i].Length;
        }
        return [.. header, .. records.SelectMany(x => x)];
    }

    private static byte[] Int32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>압축하지 않은 RAR4 파일을 직접 만든다. RAR를 만드는 공개 라이브러리가 없다.</summary>
    public static byte[] Rar(string name, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var fileName = Encoding.ASCII.GetBytes(name);
        byte[] Block(byte type, ushort flags, byte[] body)
        {
            var block = new byte[7 + body.Length];
            block[2] = type;
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(3), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(5), (ushort)block.Length);
            body.CopyTo(block, 7);
            BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)Crc32(block.AsSpan(2)));
            return block;
        }
        var file = new byte[25 + fileName.Length];
        BinaryPrimitives.WriteInt32LittleEndian(file, data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), data.Length);
        file[8] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(9), Crc32(data));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(13), 0x5A210000);
        file[17] = 20;
        file[18] = 0x30;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(19), (ushort)fileName.Length);
        file[21] = 0x20;
        fileName.CopyTo(file, 25);
        return [.. "Rar!\x1a\x07\0"u8, .. Block(0x73, 0, new byte[6]), .. Block(0x74, 0x8000, file), .. data, .. Block(0x7B, 0x4000, [])];
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>Windows에 포함된 tar로 7z 파일을 만든다.</summary>
    public static byte[] SevenZip(TempFolder temp, string name, string text)
    {
        var folder = temp.Folder("make7z");
        File.WriteAllText(Path.Combine(folder, name), text);
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"),
            ["-a", "-cf", "out.7z", name]) { WorkingDirectory = folder, CreateNoWindow = true };
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        var result = File.ReadAllBytes(Path.Combine(folder, "out.7z"));
        Directory.Delete(folder, true);
        return result;
    }
}
