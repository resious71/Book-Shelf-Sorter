using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using SkiaSharp;
using SkiaSharp.Views.WPF;

namespace BookShelfSorter.App.ViewModels;

internal static class CoverImage
{
    public const int Large = 300, Small = 200;

    /// <summary>표지가 없거나 그릴 수 없으면 null. 큰 그림도 화면 크기로 줄여 메모리를 아낀다.</summary>
    public static async Task<ImageSource?> LoadAsync(ScannedBook book, CancellationToken ct, int width = Large)
    {
        ImageSource? image = null;
        // 그려지지 않는 그림이면 책 안의 다음 그림을 찾는다.
        await CoverReader.ReadAsync(book, ct, x => (image = DrawWithWindows(x, width) ?? DrawWithSkia(x, width)) is not null);
        return image;
    }

    /// <summary>빈 점 하나짜리 그림과, 짐작한 그림 중 로고나 장식으로 보이는 것은 쓰지 않는다.</summary>
    private static bool IsCover(int width, int height, bool isGuess) =>
        isGuess ? width >= 120 && height >= 160 && height >= width * 0.9 : width >= 32 && height >= 32;

    private static ImageSource? DrawWithWindows(CoverCandidate cover, int width)
    {
        try
        {
            var size = BitmapFrame.Create(new MemoryStream(cover.Data), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (!IsCover(size.PixelWidth, size.PixelHeight, cover.IsGuess)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = width;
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
    private static ImageSource? DrawWithSkia(CoverCandidate cover, int width)
    {
        try
        {
            using var full = SKBitmap.Decode(cover.Data);
            if (full is null || !IsCover(full.Width, full.Height, cover.IsGuess)) return null;
            using var small = full.Resize(new SKImageInfo(width, Math.Max(1, (int)((long)full.Height * width / full.Width))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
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
