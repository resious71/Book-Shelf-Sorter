using System.Windows;
using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>묶을 시리즈의 이름을 묻는다. 책장에서는 시리즈를 둘 분류도 함께 고른다.</summary>
public partial class SeriesWindow : FluentWindow
{
    public SeriesWindow(SeriesRequest request)
    {
        DataContext = request;
        InitializeComponent();
        OkButton.IsEnabled = request.IsComplete;
        request.PropertyChanged += (_, _) => OkButton.IsEnabled = request.IsComplete;
        if (request.Picker is { } picker) picker.PropertyChanged += (_, _) => OkButton.IsEnabled = request.IsComplete;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
