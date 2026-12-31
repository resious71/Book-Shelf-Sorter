using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;

namespace BookShelfSorter.App.Views;

/// <summary>검색, 필터, 책 표. 실제 작업과 시뮬레이션 탭이 함께 쓴다.</summary>
public partial class BookListView : UserControl
{
    public BookListView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is BookListViewModel old) old.PropertyChanged -= OnFollow;
            if (e.NewValue is BookListViewModel model) model.PropertyChanged += OnFollow;
            ArrangeColumns();
        };
        IsVisibleChanged += (_, _) => Follow();
        ((System.Collections.Specialized.INotifyCollectionChanged)BookList.Items).CollectionChanged += (_, _) => Renumber();
    }

    // ── 번호 (R88) ──

    private readonly HashSet<DataGridRow> _rows = [];
    private bool _isRenumbering;

    private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        _rows.Add(e.Row);
        e.Row.Tag = e.Row.GetIndex() + 1;
    }

    private void OnUnloadingRow(object? sender, DataGridRowEventArgs e) => _rows.Remove(e.Row);

    /// <summary>책이 늘거나 줄면 화면에 있는 줄의 번호를 다시 매긴다. 잇달아 바뀌면 한 번만 한다.</summary>
    private void Renumber()
    {
        if (_isRenumbering) return;
        _isRenumbering = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            _isRenumbering = false;
            foreach (var row in _rows)
                if (row.GetIndex() is var index and >= 0) row.Tag = index + 1;
        });
    }

    // ── 자동 스크롤 (R73) ──

    /// <summary>사용자가 목록을 만진 뒤 따라가지 않고 기다리는 시간.</summary>
    private const long HoldMs = 10_000;
    private long _touchedAt = -HoldMs;
    private bool IsHeld => Environment.TickCount64 - _touchedAt < HoldMs || BookList.IsMouseCaptureWithin;

    private void OnFollow(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookListViewModel.IsFollowing)) _touchedAt = -HoldMs; // 다시 켜면 바로 따라간다.
        if (e.PropertyName is nameof(BookListViewModel.CurrentRow) or nameof(BookListViewModel.IsFollowing)) Follow();
        if (e.PropertyName == nameof(BookListViewModel.CurrentRow) && sender is BookListViewModel { CurrentRow: null }) ReturnToTop();
    }

    private void Follow()
    {
        if (IsVisible && !IsHeld && DataContext is BookListViewModel { IsFollowing: true, CurrentRow: { } row } && BookList.Items.PassesFilter(row)) BookList.ScrollIntoView(row);
    }

    /// <summary>끝나면 처음부터 확인할 수 있게 맨 위로 돌아간다. 직접 스크롤했거나 책을 골랐으면 그대로 둔다.</summary>
    private void ReturnToTop() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
    {
        if (IsVisible && !IsHeld && DataContext is BookListViewModel { IsFollowing: true, CurrentRow: null } && BookList.SelectedItem is null && BookList.Items.Count > 0) BookList.ScrollIntoView(BookList.Items[0]);
    });

    /// <summary>사용자가 목록을 직접 움직이면 잠시 다른 곳으로 끌고 가지 않는다. 따라가기 자체는 켜 둔다.</summary>
    private void OnUserScroll(object sender, System.Windows.Input.InputEventArgs e)
    {
        if (DataContext is BookListViewModel { CurrentRow: not null }) _touchedAt = Environment.TickCount64;
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookListViewModel.IsReclassify)) ArrangeColumns();
    }

    /// <summary>시뮬레이션과 재분류에서는 현재 위치와 이동할 위치를 나란히 비교할 수 있게 앞에 둔다(R44).</summary>
    private void ArrangeColumns()
    {
        if (DataContext is not BookListViewModel model) return;
        if (!model.IsSimulation)
        {
            model.PropertyChanged -= OnModelChanged;
            model.PropertyChanged += OnModelChanged;
        }
        if (!model.IsSimulation && !model.IsReclassify)
        {
            CurrentColumn.DisplayIndex = BookList.Columns.Count - 1;
            TargetColumn.DisplayIndex = 4; // 실행하기 전에 어디로 가는지 먼저 보이게 한다.
            return;
        }
        CurrentColumn.DisplayIndex = 4;
        TargetColumn.DisplayIndex = 5;
        FileColumn.Width = 200;
        CurrentColumn.Width = 130;
        TargetColumn.Width = 230;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == BookList && DataContext is BookListViewModel model) model.SetSelection([.. BookList.SelectedItems.OfType<BookRow>()]);
    }
}
