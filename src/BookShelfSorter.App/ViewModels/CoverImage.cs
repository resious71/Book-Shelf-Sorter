using System.Data.Common;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Storage;
using SkiaSharp;
using SkiaSharp.Views.WPF;

namespace BookShelfSorter.App.ViewModels;

internal static class CoverImage
{
    public const int Large = 300, Small = 200;
    /// <summary>지정한 표지를 저장하는 가장 큰 크기. 더 큰 그림은 줄인다.</summary>
    private const int MaxWidth = 900, MaxHeight = 1300, MaxKept = 2 * 1024 * 1024;
    public const int MaxFile = 30 * 1024 * 1024;
    private static CoverTurnStore? _turns;
    private static CoverPickStore? _picks;

    /// <summary>표지를 돌리거나(R109) 지정한(R115) 책. 같은 표지를 보여주던 화면은 다시 읽는다.</summary>
    public static event Action<IReadOnlyList<ScannedBook>>? Changed;

    public static void UseStores(CoverTurnStore turns, CoverPickStore picks) => (_turns, _picks) = (turns, picks);

    private static bool IsStorageError(Exception e) => e is DbException or IOException or UnauthorizedAccessException;

    public static bool IsPicked(ScannedBook book)
    {
        try { return _picks?.Has(book) == true; }
        catch (Exception e) when (IsStorageError(e)) { return false; }
    }

    /// <summary>고른 그림을 표지로 기억한다(R115, R116).</summary>
    /// <returns>저장하지 못했으면 그 까닭, 저장했으면 빈 글.</returns>
    public static Task<string> PickAsync(IReadOnlyList<(IReadOnlyList<ScannedBook> Books, byte[] Image)> covers) =>
        ChangeAsync([.. covers.SelectMany(x => x.Books)], () => _picks?.Set([.. covers.Select(x => (x.Books, Shrink(x.Image)))]), "표지를 저장하지 못했습니다.");

    /// <summary>책 안의 표지로 돌아간다.</summary>
    public static Task<string> ResetAsync(IReadOnlyList<ScannedBook> books) => ChangeAsync(books, () => _picks?.Remove(books), "원래 표지로 돌리지 못했습니다.");

    private static async Task<string> ChangeAsync(IReadOnlyList<ScannedBook> books, Action change, string failure)
    {
        try
        {
            await Task.Run(() =>
            {
                change();
                _turns?.Clear(books);
            });
        }
        catch (Exception e) when (IsStorageError(e)) { return $"{failure} {e.Message}"; }
        Changed?.Invoke(books);
        return "";
    }

    /// <summary>큰 사진은 책장에 쓸 만큼만 줄여 저장한다. 작은 그림은 받은 그대로 둔다.</summary>
    private static byte[] Shrink(byte[] data)
    {
        using var full = SKBitmap.Decode(data);
        if (full is null) return data;
        var scale = Math.Min(1, Math.Min((double)MaxWidth / full.Width, (double)MaxHeight / full.Height));
        if (scale == 1 && data.Length <= MaxKept) return data;
        using var small = full.Resize(new SKImageInfo(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var output = small?.Encode(SKEncodedImageFormat.Jpeg, 88);
        return output?.ToArray() ?? data;
    }

    /// <summary>표지로 쓸 수 있는 그림인지 확인한다. 너무 작거나 지나치게 큰 그림, 그림이 아닌 파일은 거른다.</summary>
    public static bool CanDraw(byte[] data)
    {
        const long maxPixels = 120_000_000;
        using var stream = new MemoryStream(data);
        using var codec = SKCodec.Create(stream);
        return codec is not null && codec.Info is { Width: >= 32, Height: >= 32 } info && (long)info.Width * info.Height <= maxPixels && Draw(data) is not null;
    }

    public static ImageSource? Draw(byte[] data) => Draw(new CoverCandidate(data), Small, false);
    private static BitmapSource? Draw(CoverCandidate cover, int width, bool isSideways) => DrawWithWindows(cover, width, isSideways) ?? DrawWithSkia(cover, width, isSideways);

    private static byte[]? PickOf(ScannedBook book)
    {
        try { return _picks?.Read(book); }
        catch (Exception e) when (IsStorageError(e)) { return null; }
    }

    /// <summary>표지를 시계 방향으로 90도 돌려 기억한다.</summary>
    /// <returns>저장하지 못했으면 그 까닭, 저장했으면 빈 글.</returns>
    public static async Task<string> TurnAsync(ScannedBook book)
    {
        try { await Task.Run(() => _turns?.Turn(book)); }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { return $"표지를 돌린 것을 저장하지 못했습니다. {e.Message}"; }
        Changed?.Invoke([book]);
        return "";
    }

    private static int TurnsOf(ScannedBook book)
    {
        try { return _turns?.Find(book) ?? 0; }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>표지가 없거나 그릴 수 없으면 null. 큰 그림도 화면 크기로 줄여 메모리를 아낀다.</summary>
    public static async Task<ImageSource?> LoadAsync(ScannedBook book, CancellationToken ct, int width = Large)
    {
        BitmapSource? image = null;
        var turns = await Task.Run(() => TurnsOf(book), ct);
        var isSideways = turns % 2 == 1;
        image = await Task.Run(() => PickOf(book) is { } pick ? Draw(new CoverCandidate(pick), width, isSideways) : null, ct);
        // 그려지지 않는 그림이면 책 안의 다음 그림을 찾는다.
        if (image is null) await CoverReader.ReadAsync(book, ct, x => (image = Draw(x, width, isSideways)) is not null);
        if (image is null || turns == 0) return image;
        var turned = new TransformedBitmap(image, new RotateTransform(turns * 90));
        turned.Freeze();
        return turned;
    }

    /// <summary>빈 점 하나짜리 그림과, 짐작한 그림 중 로고나 장식으로 보이는 것은 쓰지 않는다.</summary>
    private static bool IsCover(int width, int height, bool isGuess) =>
        isGuess ? width >= 120 && height >= 160 && height >= width * 0.9 : width >= 32 && height >= 32;

    /// <param name="isSideways">옆으로 돌려 보여줄 그림인지 여부. 돌린 뒤의 너비가 되는 높이를 맞춘다.</param>
    private static BitmapSource? DrawWithWindows(CoverCandidate cover, int width, bool isSideways)
    {
        try
        {
            var size = BitmapFrame.Create(new MemoryStream(cover.Data), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (!IsCover(size.PixelWidth, size.PixelHeight, cover.IsGuess)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (isSideways) image.DecodePixelHeight = width;
            else image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(cover.Data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null; // 깨진 그림이나 Windows가 모르는 형식. 형식마다 다른 예외를 낸다.
        }
    }

    /// <summary>코덱이 없는 PC의 WebP처럼 Windows가 그리지 못하는 그림.</summary>
    private static BitmapSource? DrawWithSkia(CoverCandidate cover, int width, bool isSideways)
    {
        try
        {
            using var full = SKBitmap.Decode(cover.Data);
            if (full is null || !IsCover(full.Width, full.Height, cover.IsGuess)) return null;
            using var small = full.Resize(isSideways ? new SKImageInfo(Math.Max(1, (int)((long)full.Width * width / full.Height)), width) : new SKImageInfo(width, Math.Max(1, (int)((long)full.Height * width / full.Width))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            var image = small?.ToWriteableBitmap();
            image?.Freeze();
            return image;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }
}
