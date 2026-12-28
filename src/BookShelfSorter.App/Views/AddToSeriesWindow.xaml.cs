using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>고른 책을 넣을 시리즈를 고르는 창(R93).</summary>
public partial class AddToSeriesWindow : FluentWindow
{
    public AddToSeriesWindow(AddToSeriesRequest request)
    {
        DataContext = request;
        InitializeComponent();
        OkButton.IsEnabled = request.Selected is not null;
        request.PropertyChanged += (_, _) => OkButton.IsEnabled = request.Selected is not null;
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            if (request.Selected is { } selected) SeriesList.ScrollIntoView(selected);
        };
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject x && ItemsControl.ContainerFromElement(SeriesList, x) is not null && OkButton.IsEnabled) DialogResult = true;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
