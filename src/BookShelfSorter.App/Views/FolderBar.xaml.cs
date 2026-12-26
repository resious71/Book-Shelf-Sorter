using System.IO;
using System.Windows;
using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Scanning;
using Microsoft.Win32;

namespace BookShelfSorter.App.Views;

public partial class FolderBar : UserControl
{
    public FolderBar() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private void OnBrowseSource(object sender, RoutedEventArgs e) => Model.PickSource(Browse("소스 폴더 선택", Model.Source, Model.RecentSources));

    private void OnBrowseTarget(object sender, RoutedEventArgs e) => Model.PickTarget(Browse("대상 폴더 선택", Model.Target, Model.RecentTargets));

    public static string? Browse(string title, string current, IEnumerable<string>? recent = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (PathRules.FindStart(current, recent ?? []) is { } start) dialog.InitialDirectory = start;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static string? DroppedFolder(DragEventArgs e) =>
        (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(Directory.Exists);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFolder(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private void OnSourceDrop(object sender, DragEventArgs e)
    {
        Model.PickSource(DroppedFolder(e));
        e.Handled = true;
    }

    private void OnTargetDrop(object sender, DragEventArgs e)
    {
        Model.PickTarget(DroppedFolder(e));
        e.Handled = true;
    }
}
