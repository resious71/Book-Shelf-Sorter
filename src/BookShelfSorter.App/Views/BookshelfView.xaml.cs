using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BookShelfSorter.App.ViewModels;

namespace BookShelfSorter.App.Views;

/// <summary>책장 탭. 파일을 건드리는 단추는 고른 책의 분류 이동(R83)과 삭제(R85) 둘뿐이다.</summary>
public partial class BookshelfView : UserControl
{
    private const double CellWidth = 132, Side = 44;

    public BookshelfView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is BookshelfViewModel old) old.PlaceChanged -= OnPlaceChanged;
            if (e.NewValue is BookshelfViewModel model) model.PlaceChanged += OnPlaceChanged;
        };
    }

    private BookshelfViewModel Model => (BookshelfViewModel)DataContext;

    private void OnPlaceChanged()
    {
        if (Find(Shelves) is { } scroll) scroll.ScrollToTop();

        static ScrollViewer? Find(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (VisualTreeHelper.GetChild(parent, i) is var child && (child as ScrollViewer ?? Find(child)) is { } found) return found;
            return null;
        }
    }

    private void OnShelfResized(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is BookshelfViewModel model && e.WidthChanged) model.Columns = Math.Max(1, (int)((e.NewSize.Width - Side) / CellWidth));
    }

    private void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ShelfRow row) Model.ShowCovers(row);
    }

    private void OnRowUnloaded(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ShelfRow row) BookshelfViewModel.HideCovers(row);
    }

    private void OnBookDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ShelfCell cell) Model.OpenFileCommand.Execute(cell);
    }

    private void OnFolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node) Model.SelectFolder(node);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (FolderBar.Browse("책장에서 볼 폴더 선택", Model.Folder) is { } folder) Model.Open(folder);
    }

    private static string? Dropped(DragEventArgs e) => (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(Directory.Exists);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (Dropped(e) is { } folder) Model.Open(folder);
        e.Handled = true;
    }
}
