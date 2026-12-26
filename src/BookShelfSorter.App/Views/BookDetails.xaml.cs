using System.Windows;
using System.Windows.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>고른 책의 표지와 분류 근거를 보여주고 장르와 시리즈를 고친다(R23, R61).</summary>
public partial class BookDetails : UserControl
{
    public BookDetails() => InitializeComponent();

    private void OnEditGenres(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSettings(showGenres: true);
}
