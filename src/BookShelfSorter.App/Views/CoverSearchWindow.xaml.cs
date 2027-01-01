using System.Windows;
using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>온라인에서 찾은 표지를 고르는 창(R116). 닫으면 찾기를 멈춘다.</summary>
public partial class CoverSearchWindow : FluentWindow
{
    public CoverSearchWindow(CoverSearchViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        Loaded += async (_, _) => await model.SearchAsync();
        Closed += (_, _) => model.Stop();
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
