using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BookShelfSorter.Core.Online;

namespace BookShelfSorter.Core.Storage;

/// <summary>인증키를 Windows 계정으로 암호화해 keys.dat에 저장한다(R15). 다른 PC나 다른 계정에서는 열리지 않는다.</summary>
public sealed class KeyStore(string dataDirectory)
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("BookShelfSorter.Keys");
    private readonly string _file = Path.Combine(Path.GetFullPath(dataDirectory), "keys.dat");

    private const string Claude = "Claude";

    /// <summary>온라인 도서 정보의 키. 파일이 없거나 이 계정으로 열 수 없으면 비어 있다.</summary>
    public IReadOnlyDictionary<OnlineProvider, string> Load() =>
        ReadAll().Where(x => Enum.TryParse<OnlineProvider>(x.Key, out _)).ToDictionary(x => Enum.Parse<OnlineProvider>(x.Key), x => x.Value);

    /// <summary>Claude API 키. 없으면 null.</summary>
    public string? LoadClaude() => ReadAll().GetValueOrDefault(Claude);

    /// <param name="key">null이면 지운다.</param>
    public void Save(OnlineProvider provider, string? key) => Save(provider.ToString(), key);
    public void SaveClaude(string? key) => Save(Claude, key);

    private Dictionary<string, string> ReadAll()
    {
        if (!File.Exists(_file)) return [];
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), Purpose, DataProtectionScope.CurrentUser);
            var keys = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
            CryptographicOperations.ZeroMemory(plain);
            return keys.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToDictionary();
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return []; }
    }

    private void Save(string name, string? key)
    {
        var keys = ReadAll();
        if (string.IsNullOrWhiteSpace(key)) keys.Remove(name);
        else keys[name] = key.Trim();
        if (keys.Count == 0)
        {
            File.Delete(_file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(keys);
        var temporary = _file + ".tmp";
        File.WriteAllBytes(temporary, ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser));
        CryptographicOperations.ZeroMemory(plain);
        File.Move(temporary, _file, overwrite: true);
    }
}
