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
    private static CoverTurnStore? _turns;

    /// <summary>표지를 돌린 책. 같은 표지를 보여주던 화면은 다시 읽는다(R109).</summary>
    public static event Action<ScannedBook>? Turned;

    public static void UseTurns(CoverTurnStore turns) => _turns = turns;

    /// <summary>표지를 시계 방향으로 90도 돌려 기억한다.</summary>
    /// <returns>저장하지 못했으면 그 까닭, 저장했으면 빈 글.</returns>
    public static async Task<string> TurnAsync(ScannedBook book)
    {
        try { await Task.Run(() => _turns?.Turn(book)); }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { return $"표지를 돌린 것을 저장하지 못했습니다. {e.Message}"; }
        Turned?.Invoke(book);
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
        // 그려지지 않는 그림이면 책 안의 다음 그림을 찾는다.
        await CoverReader.ReadAsync(book, ct, x => (image = DrawWithWindows(x, width, isSideways) ?? DrawWithSkia(x, width, isSideways)) is not null);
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
