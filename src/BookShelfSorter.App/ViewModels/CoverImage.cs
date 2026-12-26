using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;

namespace BookShelfSorter.App.ViewModels;

internal static class CoverImage
{
    public const int Large = 300, Small = 200;

    /// <summary>표지가 없거나 그릴 수 없으면 null. 큰 그림도 화면 크기로 줄여 메모리를 아낀다.</summary>
    public static async Task<ImageSource?> LoadAsync(ScannedBook book, CancellationToken ct, int width = Large)
    {
        var data = await CoverReader.ReadAsync(book, ct);
        if (data is null) return null;
        return await Task.Run(() =>
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.DecodePixelWidth = width;
                image.StreamSource = new MemoryStream(data);
                image.EndInit();
                image.Freeze();
                return (ImageSource)image;
            }
            catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException)
            {
                return null; // 깨진 그림이나 Windows가 모르는 형식
            }
        }, ct);
    }
}
