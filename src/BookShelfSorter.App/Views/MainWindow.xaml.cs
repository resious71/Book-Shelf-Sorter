using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Planning;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

public partial class MainWindow : FluentWindow
{
    private bool _isClosing;
    private bool _isExiting;
    private bool _hasToldHidden;
    private TrayIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            Model.Confirm = (title, text, action, cancel) =>
            {
                ShowInFront(); // 알림 영역에 숨어 있으면 묻는 창이 보이지 않는다.
                return ConfirmBox.ShowAsync(this, title, text, action, cancel);
            };
            Model.AskSeries = x => new SeriesWindow(x) { Owner = this }.ShowDialog() == true;
            Model.AskAddToSeries = x => new AddToSeriesWindow(x) { Owner = this }.ShowDialog() == true;
            Model.AskCovers = x => new CoverSearchWindow(x) { Owner = this }.ShowDialog() == true;
            Model.AskPicture = () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "표지로 쓸 그림 고르기", Filter = "그림 파일|*.jpg;*.jpeg;*.jfif;*.png;*.webp;*.bmp;*.gif" };
                return dialog.ShowDialog(this) == true ? dialog.FileName : null;
            };
            Model.IsInFront = () => IsVisible && Application.Current.Windows.OfType<Window>().Any(x => x.IsActive);
            Model.Notified += x => Tray().Show(x);
            Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.WatchText)) UpdateTray();
            };
            Model.Desk.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ReadingDeskViewModel.IsFullScreen)) ShowFullScreen(Model.Desk.IsFullScreen);
            };
            Model.UpdateWatcher();
            UpdateTray();
            Model.Execution.Confirm = ConfirmAsync;
            await Model.Execution.RefreshAsync();
        };
    }

    private Task<bool> ConfirmAsync(string title, string text, string action) => ConfirmBox.ShowAsync(this, title, text, action);

    private MainViewModel Model => (MainViewModel)DataContext;

    private void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();
    private void OnGenres(object sender, RoutedEventArgs e) => OpenSettings(showGenres: true);

    public async void OpenSettings(bool showGenres = false)
    {
        var window = new SettingsWindow(Model, showGenres) { Owner = this };
        if (window.ShowDialog() == true) await Model.ApplySettingsAsync(window.Model.Result, window.Model.Rename);
    }

    private WindowState _stateBefore;

    /// <summary>독서대만 남기고 화면을 가득 채운다(R99).</summary>
    private void ShowFullScreen(bool isFull)
    {
        foreach (var part in (UIElement[])[Caption, Corner, StatusBar, .. Tabs.Items.OfType<TabItem>()]) part.Visibility = isFull ? Visibility.Collapsed : Visibility.Visible;
        Body.Margin = isFull ? new Thickness(0, -14, 0, 0) : new Thickness(24, 0, 24, 14);
        if (isFull)
        {
            _stateBefore = WindowState;
            WindowState = WindowState.Normal; // 이미 최대화한 창은 작업 표시줄을 가리지 않으므로 다시 키운다.
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            ResizeMode = ResizeMode.CanResize;
            WindowState = _stateBefore;
        }
    }

    private void OnFolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // 목록을 다시 만들 때 트리가 선택을 잠시 비우는 것은 무시한다.
        if (e.NewValue is FolderNode node) Model.Simulation.SelectedNode = node;
    }

    private async void OnLoadResult(object sender, RoutedEventArgs e)
    {
        if (Model.IsBusy) return;
        var window = new SavedResultsWindow(Model.Simulations) { Owner = this };
        if (window.ShowDialog() == true && window.SelectedId is { } id)
            await Model.LoadSimulationAsync(id, ((FrameworkElement)sender).Tag is "Work" ? Model.Work : Model.Simulation);
    }

    private async void OnExportCsv(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "CSV로 내보내기", Filter = "CSV 파일|*.csv", DefaultExt = ".csv", FileName = $"BookDen_시뮬레이션_{DateTime.Now:yyyyMMdd_HHmm}.csv",
        };
        if (dialog.ShowDialog(this) == true) await Model.Simulation.ExportCsvAsync(dialog.FileName);
    }

    /// <summary>다시 분류할 범위를 고르는 메뉴를 연다. 대상 폴더에 있는 장르만 보여준다.</summary>
    private void OnReclassify(object sender, RoutedEventArgs e)
    {
        var button = (UIElement)sender;
        var target = Model.Target.Trim();
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        Add(ReclassifyScope.All, ReclassifyScope.All.Name);
        Add(ReclassifyScope.Unclassified, "미분류만");
        if (target.Length > 0 && Path.IsPathFullyQualified(target))
        {
            var genres = Model.Settings.Genres.Where(x => Directory.Exists(Path.Combine(target, x.Name))).ToList();
            if (genres.Count > 0) menu.Items.Add(new Separator());
            foreach (var genre in genres) Add(new ReclassifyScope(genre.Name, genre.Name), $"{genre.Name}만");
        }
        menu.IsOpen = true;

        void Add(ReclassifyScope scope, string text)
        {
            var item = new System.Windows.Controls.MenuItem { Header = text };
            item.Click += (_, _) => Model.Work.RunCommand.Execute(scope);
            menu.Items.Add(item);
        }
    }

    private async void OnDuplicates(object sender, RoutedEventArgs e)
    {
        if (!Model.Execution.CanRemoveDuplicates || await Model.Work.FindDuplicatesAsync() is not { } model) return;
        if (new DuplicatesWindow(model) { Owner = this }.ShowDialog() == true) await Model.Work.RemoveDuplicatesAsync(model.Chosen);
    }

    private void OnHistory(object sender, RoutedEventArgs e) => new WorkHistoryWindow(new WorkHistoryViewModel(Model.Execution.Journal)) { Owner = this }.ShowDialog();

    /// <summary>옮기는 중이면 지금 파일을 마무리하고 기록을 저장한 뒤에 닫는다.</summary>
    private async void CloseAfterRun()
    {
        if (_isClosing) return;
        _isClosing = true;
        try
        {
            if (!await ConfirmAsync("작업을 멈추고 닫을까요?", "지금 파일까지만 처리하고 닫습니다. 다음에 열면 이어서 할 수 있습니다.", "멈추고 닫기")) return;
            Model.Execution.Suspend();
            await Model.Execution.Running;
            _isExiting = true;
            Close();
        }
        finally
        {
            if (IsLoaded) _isExiting = false; // 계속하기로 했으면 다음에 닫을 때 다시 알림 영역으로 간다.
            _isClosing = false;
        }
    }

    // ── 알림 영역 (R67) ──

    private TrayIcon Tray() => _tray ??= new TrayIcon(ShowInFront, Exit);

    /// <summary>감시하는 동안 아이콘을 둔다. 완료 알림을 보낼 때도 필요해 그때 만들고, 감시하지 않으면 창과 함께 없앤다.</summary>
    private void UpdateTray()
    {
        if (Model.Settings.WatchSource) Tray();
        _tray?.SetText(Model.WatchText);
    }

    public void ShowInFront()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>알림 영역으로 보내지 않고 끝낸다.</summary>
    private void Exit()
    {
        if (OwnedWindows.Count > 0) // 설정 창처럼 답을 기다리는 창이 있으면 먼저 보여준다.
        {
            ShowInFront();
            return;
        }
        _isExiting = true;
        if (Model.Execution.IsExecuting) ShowInFront();
        Close();
    }

    /// <summary>Windows를 끌 때는 숨기지 않는다.</summary>
    public void OnSessionEnding() => _isExiting = true;

    protected override void OnClosed(EventArgs e)
    {
        _tray?.Dispose();
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Model.Settings.WatchSource && !_isExiting)
        {
            e.Cancel = true;
            Model.SaveFolders();
            Hide();
            if (!_hasToldHidden) Tray().Show(new AppNotice("알림 영역에서 계속 실행합니다", "소스 폴더를 감시하고 있습니다. 완전히 끝내려면 아이콘을 오른쪽 단추로 눌러 [완전히 종료]를 고르세요."));
            _hasToldHidden = true;
            return;
        }
        if (Model.Execution.IsExecuting)
        {
            e.Cancel = true;
            CloseAfterRun();
            return;
        }
        Model.OnClosing();
        base.OnClosing(e);
    }
}
