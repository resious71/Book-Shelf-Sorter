using System.Windows;
using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;

namespace BookShelfSorter.App.Views;

/// <summary>목록 위의 안내: 다시 실행 필요, 공간 부족, 유사 중복, 오류.</summary>
public partial class ResultNotice : UserControl
{
    public ResultNotice() => InitializeComponent();

    private async void OnCompareSimilar(object sender, RoutedEventArgs e)
    {
        var list = (BookListViewModel)DataContext;
        if (list.CompareSimilar() is not { } model) return;
        if (new SimilarWindow(model) { Owner = Window.GetWindow(this) }.ShowDialog() == true) await list.ApplySimilarAsync(model);
    }
}
