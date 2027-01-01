using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BookShelfSorter.App.ViewModels;

namespace BookShelfSorter.App.Views;

/// <summary>책장 탭. 파일을 건드리는 것은 고른 책의 분류 이동(R83, 끌어다 놓기는 R92), 시리즈로 묶기(R90), 삭제(R85)뿐이고 모두 한 번 더 묻는다.</summary>
public partial class BookshelfView : UserControl
{
    private const double Side = 44;
    private double _cellWidth;

    public BookshelfView()
    {
        InitializeComponent();
        Resize(1);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is BookshelfViewModel old) { old.PlaceChanged -= OnPlaceChanged; old.PropertyChanged -= OnModelChanged; }
            if (e.NewValue is not BookshelfViewModel model) return;
            model.PlaceChanged += OnPlaceChanged;
            model.PropertyChanged += OnModelChanged;
            Resize(model.CoverScale);
        };
    }

    private BookshelfViewModel Model => (BookshelfViewModel)DataContext;

    /// <summary>표지 메뉴를 단추 아래에 펼친다(R115, R116).</summary>
    private void OnCoverMenu(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        button.ContextMenu!.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void OnPlaceChanged(int row)
    {
        if (FindScroll(Shelves) is not { } scroll) return;
        scroll.ScrollToTop();
        if (row == 0) return;
        Shelves.UpdateLayout();
        if (FindPanel(scroll) is { } panel && row < Shelves.Items.Count) panel.BringIndexIntoViewPublic(row);
    }

    private static VirtualizingStackPanel? FindPanel(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (VisualTreeHelper.GetChild(parent, i) is var child && (child as VirtualizingStackPanel ?? FindPanel(child)) is { } found) return found;
        return null;
    }

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (VisualTreeHelper.GetChild(parent, i) is var child && (child as ScrollViewer ?? FindScroll(child)) is { } found) return found;
        return null;
    }

    private void OnShelfResized(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) CountColumns(e.NewSize.Width);
    }

    private void CountColumns(double width)
    {
        if (DataContext is BookshelfViewModel model && width > 0) model.Columns = Math.Max(1, (int)((width - Side) / _cellWidth));
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookshelfViewModel.CoverScale)) Resize(Model.CoverScale);
    }

    /// <summary>표지와 선반의 크기를 정한다(R111). 글자 크기는 그대로 둔다.</summary>
    private void Resize(double scale)
    {
        var (width, height) = (ShelfCell.FrameWidth * scale, ShelfCell.FrameHeight * scale);
        Resources["ShelfCoverWidth"] = width;
        Resources["ShelfCoverHeight"] = height;
        Resources["ShelfBlankText"] = 110 * scale;
        Resources["ShelfCellWidth"] = _cellWidth = width + 24;
        Resources["ShelfSlotHeight"] = height + 8;
        Resources["ShelfPlankTop"] = new Thickness(0, height + 5, 0, 0);
        Resources["ShelfRowHeight"] = height + 104; // 표지 아래의 선반, 읽은 정도, 제목 두 줄, 저자 한 줄
        CountColumns(Shelves.ActualWidth);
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
        if (((FrameworkElement)sender).DataContext is ShelfCell { IsSeries: false } cell && cell == _first) Model.OpenFileCommand.Execute(cell);
    }

    private void OnFolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node) Model.SelectFolder(node);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (FolderBar.Browse("책장에서 볼 폴더 선택", Model.Folder) is { } folder) Model.Open(folder);
    }

    // ── 책을 끌어 다른 분류로 이동 (R92) ──

    private const string BookFormat = "BookShelfSorter.ShelfBooks";
    private static readonly TimeSpan ExpandDelay = TimeSpan.FromMilliseconds(600);
    private Point? _pressed;
    private ShelfCell? _first;
    private object? _dropped, _hovered;
    private long _hoverStart;

    private void OnBookPressed(object sender, MouseButtonEventArgs e)
    {
        _pressed = e.ClickCount == 1 ? e.GetPosition(this) : null;
        var cell = ((FrameworkElement)sender).DataContext as ShelfCell;
        if (e.ClickCount == 1) _first = cell;
        else if (cell != _first) e.Handled = true; // 시리즈를 두 번 누르면, 펼쳐져 그 자리에 온 책이 눌리지 않게 한다.
    }

    private void OnBookMoved(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not { } from || sender is not Button { DataContext: ShelfCell cell } button) return;
        var moved = e.GetPosition(this) - from;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressed = null;
        _dropped = _hovered = null;
        var model = Model;
        button.ReleaseMouseCapture(); // 놓은 뒤 누른 것으로 처리되지 않게 한다.
        model.BeginDrag(cell);
        MoveTip(e.GetPosition(this));
        object? target = null;
        try
        {
            // 책장이 움직이면 끌던 단추가 화면에서 없어질 수 있으므로 화면 전체에서 끈다. 다른 프로그램에는 아무것도 넘기지 않도록 이 앱만 아는 형식으로 끈다.
            if (DragDrop.DoDragDrop(this, new DataObject(BookFormat, true), DragDropEffects.Move) == DragDropEffects.Move) target = _dropped;
        }
        finally
        {
            _dropped = _hovered = null;
            // 확인 창은 끌기가 완전히 끝난 뒤에 띄운다.
            Dispatcher.BeginInvoke(() => _ = model.EndDragAsync(target));
        }
        e.Handled = true;
    }

    /// <summary>마우스 아래의 폴더, 장르 탭, 선반.</summary>
    private static object? TargetOf(DragEventArgs e)
    {
        for (var x = e.OriginalSource as DependencyObject; x is not null; x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is TreeViewItem or ListBoxItem && ((FrameworkElement)x).DataContext is FolderNode or ShelfTab) return ((FrameworkElement)x).DataContext;
            else if (x is FrameworkElement { DataContext: ShelfRow row }) return row.Section;
        return null;
    }

    private void DragBooks(DragEventArgs e)
    {
        var target = TargetOf(e);
        if (!ReferenceEquals(target, _hovered)) (_hovered, _hoverStart) = (target, Environment.TickCount64);
        // 접힌 폴더 위에 잠시 머물면 펼친다.
        if (target is FolderNode { IsExpanded: false, Children.Count: > 0 } node && Environment.TickCount64 - _hoverStart > ExpandDelay.TotalMilliseconds) node.IsExpanded = true;
        ScrollEdge(Folders, e.GetPosition(Folders), 24, 16);
        ScrollEdge(Shelves, e.GetPosition(Shelves), 40, 28);
        e.Effects = Model.PointAt(target) ? DragDropEffects.Move : DragDropEffects.None;
        MoveTip(e.GetPosition(this));
    }

    /// <summary>폴더 트리나 책장의 위아래 끝에 가까이 가면 가려진 곳이 보이게 움직인다. 끄는 동안 되풀이해서 불린다.</summary>
    private static void ScrollEdge(FrameworkElement list, Point at, double edge, double step)
    {
        if (at.X < 0 || at.X > list.ActualWidth || at.Y < 0 || at.Y > list.ActualHeight || FindScroll(list) is not { } scroll) return;
        if (at.Y < edge) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - step);
        else if (at.Y > list.ActualHeight - edge) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + step);
    }

    private void MoveTip(Point at)
    {
        DragTip.UpdateLayout();
        var place = (TranslateTransform)DragTip.RenderTransform;
        place.X = Math.Max(0, Math.Min(at.X + 18, ActualWidth - DragTip.ActualWidth));
        place.Y = Math.Max(0, at.Y + 22 + DragTip.ActualHeight > ActualHeight ? at.Y - 10 - DragTip.ActualHeight : at.Y + 22);
    }

    private static string? Dropped(DragEventArgs e) => (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(Directory.Exists);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(BookFormat)) DragBooks(e);
        else e.Effects = Dropped(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(BookFormat))
        {
            _dropped = TargetOf(e);
            e.Effects = Model.PointAt(_dropped) ? DragDropEffects.Move : DragDropEffects.None;
        }
        else if (Dropped(e) is { } folder) Model.Open(folder);
        e.Handled = true;
    }
}
