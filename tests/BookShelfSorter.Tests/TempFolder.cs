namespace BookShelfSorter.Tests;

/// <summary>테스트가 끝나면 지워지는 폴더. 사용자의 책은 절대 쓰지 않는다.</summary>
public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("bss-test-").FullName;

    public string At(string relative) => Path.Combine(Root, relative);

    public string Folder(string relative) => Directory.CreateDirectory(At(relative)).FullName;

    public string Write(string relative, byte[] content)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
