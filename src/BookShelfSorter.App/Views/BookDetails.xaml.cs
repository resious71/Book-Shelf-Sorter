using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Online;

namespace BookShelfSorter.App.Views;

/// <summary>고른 책의 표지와 분류 근거를 보여주고 장르와 시리즈를 고친다(R23, R61).</summary>
public partial class BookDetails : UserControl
{
    public BookDetails() => InitializeComponent();

    private void OnEditGenres(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSettings(showGenres: true);

    private void OnOpenLink(object sender, RoutedEventArgs e)
    {
        // 저장된 값도 다시 확인해 예스24의 주소만 연다.
        if (((FrameworkElement)sender).DataContext is BookRow row && Yes24Reader.ReadLink(row.Link) is { } link) Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
    }
}
