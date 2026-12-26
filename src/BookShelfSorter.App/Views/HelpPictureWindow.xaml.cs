using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>도움말 사진을 크게 본다.</summary>
public partial class HelpPictureWindow : FluentWindow
{
    public HelpPictureWindow(HelpPicture picture)
    {
        MaxWidth = SystemParameters.WorkArea.Width * 0.95;
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        DataContext = picture;
        InitializeComponent();
    }

    private void OnClick(object sender, MouseButtonEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
