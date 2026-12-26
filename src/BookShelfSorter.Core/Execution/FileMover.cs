using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace BookShelfSorter.Core.Execution;

/// <summary>파일을 옮기지 않은 이유. 파일은 원래 위치에 그대로 있다.</summary>
/// <param name="isChanged">오류가 아니라 그사이 바뀌어서 건너뛰었는지 여부.</param>
internal sealed class MoveRefusedException(string message, bool isChanged = false) : IOException(message)
{
    public bool IsChanged { get; } = isChanged;
}

/// <summary>원본과 대상이 둘 다 남아 사용자가 확인해야 한다.</summary>
internal sealed class NeedsCheckException(string message) : IOException(message);

/// <param name="Hash">복사했을 때만 안다.</param>
internal sealed record MovedFile(string? Hash, DateTime Modified);

/// <summary>
/// 파일 하나를 옮기거나 복사한다. 기존 파일을 덮어쓰지 않는다.
/// 다른 드라이브로는 복사 → 디스크에 저장 → 다시 읽어 SHA-256 비교 → 이름 확정 → 원본 삭제 순서로 옮긴다(R34).
/// </summary>
internal sealed class FileMover(WorkOptions options)
{
    private const int NotSameDevice = 17, SharingViolation = 32, LockViolation = 33, DiskFull = 112, HandleDiskFull = 39, AccessDenied = 5, FileExists = 80, AlreadyExists = 183;

    /// <param name="keepSource">복사하면 true.</param>
    /// <param name="partial">복사하는 동안 쓰는 임시 이름. 이 작업만 쓰는 이름이어야 한다.</param>
    public MovedFile Transfer(string from, string to, string partial, long size, DateTime modified, bool keepSource, Action<long> onBytes, Action check)
    {
        var file = new FileInfo(from);
        if (!file.Exists) throw new MoveRefusedException("파일을 찾을 수 없음");
        if (BookScanner.IsCloudOnly(file.Attributes)) throw new MoveRefusedException("클라우드에만 있는 파일");
        EnsureUnchanged(file.Length, file.LastWriteTimeUtc, size, modified);
        EnsureFree(to);
        if (!keepSource && !options.AlwaysCopy)
        {
            var error = TryRename(from, to);
            if (error == 0)
            {
                options.Checkpoint?.Invoke("moved", partial);
                return new MovedFile(null, File.GetLastWriteTimeUtc(to));
            }
            if (error != NotSameDevice) throw Refused(error);
        }
        return CopyVerified(from, to, partial, size, modified, keepSource, onBytes, check);
    }

    private MovedFile CopyVerified(string from, string to, string partial, long size, DateTime modified, bool keepSource, Action<long> onBytes, Action check)
    {
        // 다른 프로그램이 쓰는 중이면 열리지 않고, 연 동안에는 아무도 바꾸거나 지울 수 없다.
        // 옮길 때는 지울 권한까지 먼저 확보해, 복사한 뒤에 원본을 지우지 못하는 일을 막는다.
        using var source = Open(from, forDelete: !keepSource);
        EnsureUnchanged(RandomAccess.GetLength(source), File.GetLastWriteTimeUtc(source), size, modified);
        if (options.FreeSpace(Path.GetDirectoryName(to)!) is { } free && free < size) throw new MoveRefusedException("대상 드라이브의 공간 부족");
        var attributes = File.GetAttributes(source);
        string hash;
        DateTime copiedTime;
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                hash = CopyAndHash(source, output, position =>
                {
                    options.Checkpoint?.Invoke("copying", partial);
                    onBytes(position);
                }, check);
                output.Flush(flushToDisk: true);
                File.SetCreationTimeUtc(output.SafeFileHandle, File.GetCreationTimeUtc(source));
                File.SetLastWriteTimeUtc(output.SafeFileHandle, modified);
            }
            options.Checkpoint?.Invoke("copied", partial);
            if (new FileInfo(partial).Length != size || Hash(partial, check) != hash) throw new MoveRefusedException("복사한 파일이 원본과 달라 복사본을 버림");
            copiedTime = File.GetLastWriteTimeUtc(partial);
            var error = TryRename(partial, to);
            if (error != 0) throw Refused(error);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
        options.Checkpoint?.Invoke("renamed", partial);
        if (!keepSource && Delete(source, from, attributes) is var deleteError and not 0)
        {
            // 방금 만들었고 원본과 같은 것을 확인한 복사본만 지운다.
            if (!TryDelete(to)) throw new NeedsCheckException("원본을 지우지 못해 원본과 복사본이 둘 다 있음");
            throw Refused(deleteError);
        }
        const FileAttributes kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        if ((attributes & kept) != 0)
        {
            try { File.SetAttributes(to, File.GetAttributes(to) | (attributes & kept)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 속성은 내용과 관계없다.
        }
        options.Checkpoint?.Invoke("deleted", partial);
        return new MovedFile(hash, copiedTime);
    }

    /// <summary>둘 다 남은 원본과 대상의 내용이 같으면 해시를 돌려준다. 옮기는 중이었으면 원본을 지운다.</summary>
    /// <returns>내용이 다르면 null.</returns>
    public string? FinishPair(string from, string to, bool keepSource, Action check)
    {
        using var source = Open(from, forDelete: !keepSource);
        using var target = Open(to, forDelete: false);
        if (RandomAccess.GetLength(source) != RandomAccess.GetLength(target)) return null;
        var hash = CopyAndHash(source, null, _ => { }, check);
        if (hash != CopyAndHash(target, null, _ => { }, check)) return null;
        if (!keepSource && Delete(source, from, File.GetAttributes(source)) is var error and not 0) throw Refused(error);
        return hash;
    }

    /// <summary>바뀌지 않은 복사본을 휴지통으로 보낸다. 원본이 같은 내용으로 남아 있을 때만 지운다.</summary>
    public void RecycleCopy(string copy, string original, long size, DateTime modified, string? hash, Action check)
    {
        var file = new FileInfo(copy);
        if (!file.Exists) throw new MoveRefusedException("복사본을 찾을 수 없음");
        EnsureUnchanged(file.Length, file.LastWriteTimeUtc, size, modified);
        if (!File.Exists(original)) throw new MoveRefusedException("원본이 없어 복사본을 남겨 둠", isChanged: true);
        var now = Hash(copy, check);
        if (hash is not null && now != hash) throw new MoveRefusedException("그사이 바뀐 파일", isChanged: true);
        if (Hash(original, check) != now) throw new MoveRefusedException("원본이 바뀌어 복사본을 남겨 둠", isChanged: true);
        options.Recycle(copy);
        if (File.Exists(copy)) throw new MoveRefusedException("휴지통으로 보낼 수 없음");
    }

    public static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string Describe(Exception e) => e switch
    {
        MoveRefusedException or NeedsCheckException => e.Message,
        UnauthorizedAccessException => "권한이 없음",
        PathTooLongException => "경로가 너무 긺",
        _ => Describe(e.HResult & 0xFFFF) ?? $"옮길 수 없음: {e.Message}",
    };

    private static string? Describe(int error) => error switch
    {
        SharingViolation or LockViolation => "다른 프로그램에서 사용 중",
        DiskFull or HandleDiskFull => "대상 드라이브의 공간 부족",
        AccessDenied => "권한이 없거나 사용 중",
        FileExists or AlreadyExists => "대상에 같은 이름이 이미 있음",
        _ => null,
    };

    private static MoveRefusedException Refused(int error) => new(Describe(error) ?? $"옮길 수 없음: {new Win32Exception(error).Message}");

    private static void EnsureUnchanged(long nowSize, DateTime nowModified, long size, DateTime modified)
    {
        if (nowSize != size || nowModified != modified) throw new MoveRefusedException("그사이 바뀐 파일", isChanged: true);
    }

    private static void EnsureFree(string to)
    {
        if (File.Exists(to) || Directory.Exists(to)) throw Refused(AlreadyExists);
    }

    private static string Hash(string path, Action check)
    {
        using var stream = MetadataService.OpenShared(path);
        return CopyAndHash(stream.SafeFileHandle, null, _ => { }, check);
    }

    private static string CopyAndHash(SafeFileHandle source, Stream? output, Action<long> onBytes, Action check)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        long position = 0;
        for (int read; (read = RandomAccess.Read(source, buffer, position)) > 0;)
        {
            check();
            sha.AppendData(buffer, 0, read);
            output?.Write(buffer, 0, read);
            position += read;
            onBytes(position);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static SafeFileHandle Open(string path, bool forDelete)
    {
        const uint genericRead = 0x80000000, delete = 0x00010000, shareRead = 1, openExisting = 3, sequential = 0x08000000;
        var handle = CreateFileW(Extended(path), genericRead | (forDelete ? delete : 0), shareRead, 0, openExisting, sequential, 0);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw Refused(error);
    }

    /// <summary>내용을 확인한 바로 그 파일을 지운다. 성공하면 0, 아니면 Windows 오류 번호.</summary>
    private static int Delete(SafeFileHandle source, string path, FileAttributes attributes)
    {
        const int dispositionInfo = 4;
        var isReadOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        try
        {
            if (isReadOnly) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return AccessDenied;
        }
        byte yes = 1;
        if (SetFileInformationByHandle(source, dispositionInfo, ref yes, 1)) return 0;
        var error = Marshal.GetLastPInvokeError();
        if (isReadOnly)
        {
            try { File.SetAttributes(path, attributes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 지우지 못한 이유를 알리는 것이 먼저다.
        }
        return error == 0 ? AccessDenied : error;
    }

    /// <summary>같은 드라이브 안에서만 이름을 바꾼다. 대상이 있으면 실패한다. 성공하면 0, 아니면 Windows 오류 번호.</summary>
    private static int TryRename(string from, string to)
    {
        const uint writeThrough = 8; // 덮어쓰기와 드라이브 사이 복사는 허용하지 않는다.
        return MoveFileExW(Extended(from), Extended(to), writeThrough) ? 0 : Marshal.GetLastPInvokeError() is var error and not 0 ? error : AccessDenied;
    }

    /// <summary>260자가 넘는 경로도 쓸 수 있는 표기로 바꾼다(R37).</summary>
    private static string Extended(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string from, string to, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte info, uint size);
}

/// <summary>실제 파일 시스템에 닿는 부분. 테스트에서 드라이브가 다른 상황, 공간 부족, 강제 종료를 만든다.</summary>
public sealed record WorkOptions
{
    /// <summary>같은 드라이브에서도 복사, 검증, 삭제로 옮긴다.</summary>
    public bool AlwaysCopy { get; init; }
    public Func<string, long?> FreeSpace { get; init; } = DiskSpace.Available;
    public Action<string> Recycle { get; init; } = RecycleBin.Send;
    /// <summary>사용자가 고른 중복이나 책을 휴지통으로 보낸다(R78, R82).</summary>
    public Action<string> RecycleOrAsk { get; init; } = RecycleBin.SendOrAsk;
    public Func<string, bool> CanRecycle { get; init; } = RecycleBin.IsAvailable;
    /// <summary>단계 이름과 임시 파일 경로를 받는다.</summary>
    public Action<string, string>? Checkpoint { get; init; }
}
