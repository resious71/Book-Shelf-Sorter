using System.Collections.Concurrent;
using System.Data.Common;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Reading;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

public sealed record ShelfOrderChoice(ShelfOrder Order, string Name);

/// <summary>책장 탭(R75). 사용자가 고른 책을 다른 분류로 옮기거나(R83) 시리즈로 묶거나(R90) 지울 때(R85) 말고는 고른 폴더의 책을 읽기만 한다.</summary>
public sealed partial class BookshelfViewModel : ObservableObject
{
    private readonly MainViewModel main;
    private const int MaxCovers = 300;
    private readonly LibraryStore _library;
    private readonly ReadingStore _reading;
    private Dictionary<string, ReadingBook> _read = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>파일을 만든 때. 정렬할 때마다 디스크를 다시 읽지 않게 기억한다.</summary>
    private readonly ConcurrentDictionary<string, DateTime> _added = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<ShelfCell> _covers = [];
    private IReadOnlyList<ShelfBook>? _books;
    private Dictionary<string, ShelfCell> _cells = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>두 권 이상 있는 시리즈를 모은 칸(R94).</summary>
    private Dictionary<SeriesKey, ShelfCell> _stacks = [];
    private List<ShelfCell> _shown = [];
    /// <summary>한 번 만든 선반. 끄는 동안 줄을 다시 나눠도 놓을 곳 표시가 남도록 다시 쓴다.</summary>
    private readonly Dictionary<(string Genre, string SubGenre), ShelfSection> _sections = [];
    /// <summary>선반마다 찾은 권수.</summary>
    private Dictionary<(string Genre, string SubGenre), int> _counts = [];
    private HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _refresh, _filter, _coverLoad;
    private bool _isReplacing;
    private int _loads;

    public BookshelfViewModel(MainViewModel main, string dataDirectory)
    {
        this.main = main;
        _library = new LibraryStore(dataDirectory);
        _reading = new ReadingStore(dataDirectory);
        CoverImage.Changed += OnCoverTurned;
        ResizeCovers();
        Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GenrePicker.Detail) or nameof(GenrePicker.SubGenre) or nameof(GenrePicker.Genre)) MoveCommand.NotifyCanExecuteChanged();
        };
    }

    public JobViewModel Job { get; } = new("책장");
    private bool IsShown => main.SelectedTab == MainViewModel.BookshelfTab;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FolderName))] public partial string Folder { get; set; } = "";
    public string FolderName => Path.GetFileName(Folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : Folder;
    [ObservableProperty] public partial string EmptyText { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial bool HasBooks { get; set; }

    [ObservableProperty] public partial IReadOnlyList<ShelfTab> Tabs { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SearchHint))] public partial ShelfTab? SelectedTab { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    public string SearchHint => SelectedTab?.Genre is { } genre ? $"{genre}에서 찾기" : "책장 전체에서 찾기";
    [ObservableProperty] public partial IReadOnlyList<FolderNode> Tree { get; set; } = [];
    /// <summary>지금 보고 있는 폴더의 경로.</summary>
    [ObservableProperty] public partial string Place { get; set; } = "";
    [ObservableProperty] public partial string CountText { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ShelfRow> Rows { get; set; } = [];
    /// <summary>선반 하나에 꽂을 권수. 창의 너비에 맞춘다.</summary>
    [ObservableProperty] public partial int Columns { get; set; } = 5;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection), nameof(HasDetails))] public partial ShelfCell? Selected { get; set; }
    public bool HasSelection => Selected is not null;
    /// <summary>책 정보 판을 보여줄지 여부.</summary>
    public bool HasDetails => HasSelection || IsDetailsPinned;
    /// <summary>책을 고르지 않아도 책 정보 판을 띄워 둔다(R104).</summary>
    public bool IsDetailsPinned
    {
        get => main.Settings.PinShelfDetails;
        set
        {
            if (value == IsDetailsPinned) return;
            main.SaveSettings(main.Settings with { PinShelfDetails = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDetails));
        }
    }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TurnCoverCommand))] public partial ImageSource? Cover { get; set; }

    /// <summary>다른 책장이나 다른 책을 보게 되어 맨 위로 올라가야 할 때 알린다.</summary>
    /// <remarks>넘기는 값은 보여줄 줄의 번호다. 시리즈를 보고 돌아올 때는 그 시리즈가 있던 줄이고, 그 밖에는 0이다.</remarks>
    public event Action<int>? PlaceChanged;

    // ── 폴더 ──

    public void OnShown()
    {
        _ = ShowAsync();
        _ = ShowReadingAsync();
        if (Order == ShelfOrder.Read) _ = FilterAsync(TimeSpan.Zero, moved: false); // 그사이 독서대에서 읽은 책을 앞으로 옮긴다.
    }

    /// <summary>책마다 읽은 정도를 독서대의 기록에서 가져온다(R114).</summary>
    private async Task ShowReadingAsync()
    {
        try
        {
            var log = await Task.Run(_reading.List);
            _read = new(StringComparer.OrdinalIgnoreCase);
            foreach (var x in log) _read.TryAdd(x.Path, x);
        }
        catch (Exception e) when (IsStorageError(e)) { return; } // 읽지 못하면 앞에서 보여준 값을 그대로 둔다.
        ApplyReading();
    }

    private void ApplyReading()
    {
        foreach (var cell in _cells.Values.Concat(_stacks.Values)) cell.Reading = ShelfReading.Of(cell.Volumes, _read.GetValueOrDefault);
    }

    // ── 정렬 (R112) ──

    public IReadOnlyList<ShelfOrderChoice> Orders { get; } = [new(ShelfOrder.Title, "제목순"), new(ShelfOrder.Author, "저자순"), new(ShelfOrder.Added, "최근 추가순"), new(ShelfOrder.Read, "최근 읽은 순")];

    public ShelfOrder Order
    {
        get => main.Settings.ShelfOrder;
        set
        {
            if (value == Order) return;
            main.SaveSettings(main.Settings with { ShelfOrder = value });
            OnPropertyChanged();
            _ = FilterAsync(TimeSpan.Zero);
        }
    }

    private IReadOnlyList<ShelfBook> Sort(IReadOnlyList<ShelfBook> books, ShelfOrder order)
    {
        var read = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (order == ShelfOrder.Added) Parallel.ForEach(books.SelectMany(x => x.Files), x => _added.GetOrAdd(x.File.FullPath, AddedAt));
        if (order == ShelfOrder.Read)
        {
            try
            {
                foreach (var x in _reading.List()) read.TryAdd(x.Path, x.Last);
            }
            catch (Exception e) when (IsStorageError(e)) { } // 기록을 읽지 못하면 제목순으로 보여준다.
        }
        return Bookshelf.Sort(books, order, x => x.Files.Max(y => order == ShelfOrder.Added ? _added.GetValueOrDefault(y.File.FullPath) : read.GetValueOrDefault(y.File.FullPath)));
    }

    private static DateTime AddedAt(string path)
    {
        try
        {
            return File.GetCreationTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    /// <summary>작업이 시작되면 폴더 확인을 멈추고, 끝나면 바뀐 내용을 반영한다.</summary>
    public void OnBusyChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        OnExecutionChanged();
        if (main.IsBusy) Notice = ""; // 다른 작업을 시작하면 지난 결과와 되돌리기 단추가 맞지 않는다.
        if (main.IsBusy) _refresh?.Cancel();
        else if (IsShown) _ = ShowAsync();
    }

    /// <summary>표지 크기의 배율(R111).</summary>
    public double CoverScale => main.Settings.ShelfCovers switch { ShelfCoverSize.Large => 1.25, ShelfCoverSize.ExtraLarge => 1.5, _ => 1 };

    private void ResizeCovers()
    {
        var width = (int)(CoverImage.Small * CoverScale);
        if (width == ShelfCell.CoverWidth) return;
        ShelfCell.CoverWidth = width;
        // 작게 읽어 둔 표지는 키우면 흐리므로 다시 읽는다.
        foreach (var cell in _covers) cell.Forget();
        OnPropertyChanged(nameof(CoverScale));
    }

    public void OnSettingsChanged()
    {
        ResizeCovers();
        _books = null; // 장르 목록이 바뀌면 꽂을 자리도 달라진다.
        if (IsShown) _ = ShowAsync();
    }

    public void Open(string folder)
    {
        main.RememberShelf(folder);
        _ = ShowAsync();
    }

    [RelayCommand]
    private void OpenTarget() => Open("");

    private async Task ShowAsync()
    {
        var folder = (main.Settings.ShelfFolder.Length > 0 ? main.Settings.ShelfFolder : main.Target).Trim();
        if (folder != Folder)
        {
            if (_refresh is not null)
            {
                _refresh.Cancel();
                _refresh = null;
                Job.Finish("책장 확인을 멈췄습니다", completed: false);
            }
            Clear();
            Folder = folder;
        }
        RefreshCommand.NotifyCanExecuteChanged();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            Clear();
            EmptyText = "[폴더 고르기]를 눌러 책이 있는 폴더를 골라 주세요.";
            return;
        }
        if (_books is null) await LoadAsync(folder);
        if (folder == Folder && _refresh is null && RefreshCommand.CanExecute(null)) await RefreshAsync();
    }

    private void Clear()
    {
        _loads++;
        _books = null;
        _cells.Clear();
        _stacks.Clear();
        _sections.Clear();
        _covers.Clear();
        _added.Clear();
        _expanded.Clear();
        _filter?.Cancel();
        _isReplacing = true;
        Tabs = [];
        SelectedTab = null;
        Search = "";
        _isReplacing = false;
        Tree = [];
        Rows = [];
        _shown = [];
        Selected = null;
        HasBooks = false;
        EmptyText = Message = Notice = Place = CountText = "";
    }

    /// <summary>저장해 둔 정보로 책장을 채운다.</summary>
    private async Task LoadAsync(string folder)
    {
        var mine = ++_loads;
        var settings = main.Settings;
        try
        {
            var books = await Task.Run(() => Bookshelf.BuildAsync(_library.Load(folder), settings, main.Classifier, main.Closing));
            if (mine != _loads) return;
            Show(books);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsStorageError(e))
        {
            if (mine == _loads) Message = $"책장을 채우지 못했습니다. {e.Message}";
        }
    }

    internal static bool IsStorageError(Exception e) => e is DbException or IOException or UnauthorizedAccessException;

    private bool CanRefresh => !main.IsBusy && Folder.Length > 0;

    [RelayCommand(CanExecute = nameof(CanRefresh), AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        _refresh?.Cancel();
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(main.Closing);
        _refresh = refresh;
        var folder = Folder;
        var problem = "";
        var text = "책장 확인을 멈췄습니다";
        var isChanged = false;
        Job.Start();
        main.ActiveJob = Job;
        if (!HasBooks) EmptyText = "책을 읽는 중입니다. 읽은 책부터 책장에 꽂습니다.";
        try
        {
            var progress = new Progress<JobProgress>(x => { if (_refresh == refresh) Job.Update(x); });
            var work = Task.Run(() => _library.RefreshAsync(folder, progress, refresh.Token));
            // 처음 여는 큰 폴더는 오래 걸리므로 읽은 책부터 보여준다.
            while (await Task.WhenAny(work, Task.Delay(4000)) != work)
                if (_refresh == refresh && Job.Text.StartsWith("서재", StringComparison.Ordinal)) await LoadAsync(folder);
            var change = await work;
            isChanged = change is not { Read: 0, Removed: 0 };
            text = isChanged ? $"책장을 갱신했습니다  새로 읽은 파일 {change.Read:N0}개, 없어진 파일 {change.Removed:N0}개" : "책장이 최신 상태입니다";
            if (change.SkippedFolders.Count > 0) problem = $"열지 못한 폴더가 {change.SkippedFolders.Count:N0}개 있습니다. {change.SkippedFolders[0]}";
        }
        catch (OperationCanceledException)
        {
            isChanged = true;
            problem = main.IsBusy ? "다른 작업이 끝나면 책장을 다시 확인합니다." : "";
        }
        catch (DirectoryNotFoundException) { problem = HasBooks ? "폴더를 찾을 수 없어 마지막으로 저장한 책장을 보여줍니다." : "폴더를 찾을 수 없습니다. 드라이브가 연결되어 있는지 확인해 주세요."; }
        catch (Exception e) when (IsStorageError(e)) { problem = $"폴더를 확인하지 못했습니다. {e.Message}"; }
        if (_refresh != refresh) return; // 다른 폴더를 열었다.
        _refresh = null;
        Job.Finish(text, completed: problem.Length == 0);
        if (main.Closing.IsCancellationRequested || folder != Folder) return;
        if (isChanged) _added.Clear();
        if (isChanged || _books is null) await LoadAsync(folder);
        if (folder != Folder) return;
        if (HasBooks) Message = problem;
        else EmptyText = problem.Length > 0 ? problem : "이 폴더에는 책이 없습니다.";
    }

    // ── 장르 탭과 폴더 트리 ──

    private void Show(IReadOnlyList<ShelfBook> books)
    {
        var chosen = _chosen.Select(x => (x.IsSeries, Path: x.Book.Main.File.FullPath, Key: x.Book.SeriesKey)).ToList();
        var (old, oldStacks) = (_cells, _stacks);
        // 바뀌지 않은 책은 읽어 둔 표지를 그대로 쓴다.
        _cells = books.ToDictionary(x => x.Main.File.FullPath, x => old.GetValueOrDefault(x.Main.File.FullPath) is { } cell && IsSame(cell.Book, x) ? cell : new ShelfCell([x]), StringComparer.OrdinalIgnoreCase);
        _stacks = books.Where(x => x.Series.Length > 0).GroupBy(x => x.SeriesKey).Where(x => x.Count() > 1).ToDictionary(x => x.Key, x =>
        {
            List<ShelfBook> volumes = [.. x.Select(y => _cells[y.Main.File.FullPath].Book)];
            return oldStacks.GetValueOrDefault(x.Key) is { } stack && stack.Volumes.SequenceEqual(volumes, ReferenceEqualityComparer.Instance) ? stack : new ShelfCell(volumes);
        });
        _books = books;
        HasBooks = books.Count > 0;
        ApplyReading();
        _ = ShowReadingAsync(); // 옮긴 책은 기록에서 새 위치를 다시 찾는다.
        _isReplacing = true;
        var genre = SelectedTab?.Genre;
        var before = Tabs.ToDictionary(x => x.Name);
        ShelfTab Tab(string? name, int count)
        {
            var tab = before.GetValueOrDefault(name ?? "전체") ?? new ShelfTab(name);
            tab.Count = count;
            return tab;
        }
        Tabs = books.Count == 0 ? [] : [Tab(null, books.Count), .. Bookshelf.Genres(books).Select(x => Tab(x.Genre, x.Count))];
        SelectedTab = Tabs.FirstOrDefault(x => x.Genre == genre) ?? Tabs.FirstOrDefault();
        Search = SelectedTab?.Search ?? "";
        _isReplacing = false;
        Choose([.. chosen.Select(x => x.IsSeries ? _stacks.GetValueOrDefault(x.Key) : _cells.GetValueOrDefault(x.Path)).OfType<ShelfCell>()]);
        _ = FilterAsync(TimeSpan.Zero, moved: false);

        static bool IsSame(ShelfBook a, ShelfBook b) => a.Genre == b.Genre && a.SubGenre == b.SubGenre && a.Series == b.Series && a.Folder == b.Folder &&
            a.Files.Select(x => (x.File.FullPath, x.Size, x.File.LastWriteTimeUtc, x.Title, x.Authors)).SequenceEqual(b.Files.Select(x => (x.File.FullPath, x.Size, x.File.LastWriteTimeUtc, x.Title, x.Authors)));
    }

    partial void OnSelectedTabChanged(ShelfTab? value)
    {
        if (_isReplacing || value is null) return;
        _isReplacing = true;
        Search = value.Search;
        _isReplacing = false;
        Selected = null;
        _ = FilterAsync(TimeSpan.Zero);
    }

    partial void OnSearchChanged(string value)
    {
        if (_isReplacing || SelectedTab is null) return;
        SelectedTab.Search = value;
        SelectedTab.Series = null; // 찾기는 시리즈가 아니라 고른 폴더 안에서 한다.
        _ = FilterAsync(TimeSpan.FromMilliseconds(200));
    }

    /// <summary>트리에서 폴더를 고르면 그 안의 책만 보여주고, 더 내려갈 수 있게 하위 폴더를 펼친다.</summary>
    public void SelectFolder(FolderNode node)
    {
        node.IsExpanded = true;
        if (SelectedTab is null || node.Path == SelectedTab.Folder) return;
        SelectedTab.Folder = node.Path;
        SelectedTab.Series = null;
        UpFolderCommand.NotifyCanExecuteChanged();
        _ = FilterAsync(TimeSpan.Zero);
    }

    /// <summary>시리즈의 모든 권을 펼쳐 본다(R94). [상위 폴더]로 돌아온다.</summary>
    private void OpenSeries(ShelfCell stack)
    {
        if (SelectedTab is null) return;
        SelectedTab.Series = stack.Book.SeriesKey;
        _ = FilterAsync(TimeSpan.Zero);
    }

    private bool CanGoUp => SelectedTab is { } tab && (tab.Series is not null || tab.Folder.Length > 0);

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void UpFolder()
    {
        if (SelectedTab!.Series is { } series)
        {
            SelectedTab.Series = null;
            _ = FilterAsync(TimeSpan.Zero, from: _stacks.GetValueOrDefault(series));
            return;
        }
        SelectedTab.Folder = Path.GetDirectoryName(SelectedTab.Folder) ?? "";
        _ = FilterAsync(TimeSpan.Zero);
    }

    /// <param name="from">방금 닫은 시리즈. 그 줄이 보이게 돌아간다.</param>
    private async Task FilterAsync(TimeSpan delay, bool moved = true, ShelfCell? from = null)
    {
        _filter?.Cancel();
        var mine = _filter = new CancellationTokenSource();
        if (delay > TimeSpan.Zero) await Task.Delay(delay);
        if (mine.IsCancellationRequested || _books is not { } books || SelectedTab is not { } tab)
        {
            if (!mine.IsCancellationRequested) (Rows, Tree, _shown) = ([], [], []);
            return;
        }
        if (tab.Series is { } key && !_stacks.ContainsKey(key)) tab.Series = null; // 옮기거나 지워 없어진 시리즈
        var (search, folder) = (tab.Search, tab.Folder);
        var opened = tab.Series is { } open ? _stacks[open] : null;
        var order = Order;
        var (found, node) = await Task.Run(() =>
        {
            var query = new TextSearch.Query(search);
            // 트리의 권수도 검색 결과로 세어, 찾은 책이 어느 폴더에 있는지 따라 내려갈 수 있다.
            List<ShelfBook> matched = [.. books.Where(x => (tab.Genre is null || x.Genre == tab.Genre) && x.Search.Matches(query))];
            return (Sort([.. matched.Where(x => x.IsIn(folder))], order), ShelfTree.Build(matched.Select(x => (x.Folder, (object)x)), folder));
        });
        if (mine.IsCancellationRequested || _books != books) return;
        if (opened is not null) found = opened.Volumes;
        foreach (var x in Tree.SelectMany(x => x.All))
            if (x.IsExpanded) _expanded.Add(x.Path); else _expanded.Remove(x.Path);
        for (var up = folder; up.Length > 0; up = Path.GetDirectoryName(up) ?? "") _expanded.Add(up);
        Tree = [new FolderNode(node, _expanded, folder, FolderName)];
        Place = folder.Length == 0 ? FolderName : $"{FolderName} › {folder.Replace(@"\", " › ")}";
        if (opened is not null) Place += $" › {opened.Title}";
        CountText = $"{found.Count:N0}권";
        _counts = found.GroupBy(x => (x.Genre, x.SubGenre)).ToDictionary(x => x.Key, x => x.Count());
        _shown = opened is not null ? [.. found.Select(CellOf)] : [.. Bookshelf.Stack(found, folder).Select(x => x.Count > 1 ? _stacks[x[0].SeriesKey] : CellOf(x[0]))];
        if (_chosen.Count > 0)
        {
            var visible = _shown.ToHashSet();
            if (!_chosen.All(visible.Contains)) Choose([.. _chosen.Where(visible.Contains)]); // 보이지 않는 책을 모르고 옮기지 않게 한다.
        }
        UpFolderCommand.NotifyCanExecuteChanged();
        UnbindOpenedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanShowUnbindAll));
        Arrange();
        if (moved) PlaceChanged?.Invoke(from is null ? 0 : Math.Max(0, Rows.ToList().FindIndex(x => x.Cells.Contains(from))));

        ShelfCell CellOf(ShelfBook book) => _cells[book.Main.File.FullPath];
    }

    partial void OnColumnsChanged(int value) => Arrange();

    /// <summary>서브 장르마다 이름표를 붙이고, 선반 하나에 들어갈 만큼 나눠 꽂는다.</summary>
    private void Arrange() => Rows = [.. _shown.GroupBy(x => (x.Book.Genre, x.Book.SubGenre)).SelectMany(x =>
    {
        if (!_sections.TryGetValue(x.Key, out var section)) _sections[x.Key] = section = new ShelfSection(x.Key.Genre, x.Key.SubGenre);
        return x.Chunk(Columns).Select(y => new ShelfRow("", 0, y, section)).Prepend(new ShelfRow(section.Name, _counts.GetValueOrDefault(x.Key), [], section));
    })];

    // ── 표지와 책 정보 ──

    public void ShowCovers(ShelfRow row)
    {
        foreach (var cell in row.Cells)
        {
            _ = cell.ShowAsync();
            _covers.Remove(cell);
            _covers.AddLast(cell);
        }
        // 지나간 책의 표지는 오래된 것부터 버려 메모리를 아낀다.
        for (var node = _covers.First; node is not null && _covers.Count > MaxCovers;)
        {
            var next = node.Next;
            if (!node.Value.IsVisible)
            {
                node.Value.Forget();
                _covers.Remove(node);
            }
            node = next;
        }
    }

    public static void HideCovers(ShelfRow row)
    {
        foreach (var cell in row.Cells) cell.Hide();
    }

    /// <summary>책을 고른다. 모아 둔 시리즈는 그냥 누르면 펼치고, Ctrl이나 Shift를 누르고 있으면 모든 권을 고른다. Ctrl을 누르고 있으면 고른 책에 더하거나 빼고, Shift를 누르고 있으면 마지막에 고른 책부터 이어서 고른다.</summary>
    [RelayCommand]
    private void Select(ShelfCell cell)
    {
        var from = Selected is null ? -1 : _shown.IndexOf(Selected);
        var to = _shown.IndexOf(cell);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && from >= 0 && to >= 0)
        {
            var range = _shown.GetRange(Math.Min(from, to), Math.Abs(from - to) + 1);
            Choose([.. _chosen.Except(range), .. range.Where(x => x != cell), cell]);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Choose(_chosen.Contains(cell) ? [.. _chosen.Where(x => x != cell)] : [.. _chosen, cell]);
        else if (cell.IsSeries) OpenSeries(cell);
        else Choose([cell]);
    }

    private IReadOnlyList<ShelfCell> _chosen = [];
    /// <summary>고른 책. 모아 둔 시리즈를 골랐으면 모든 권이다.</summary>
    private List<ShelfBook> ChosenBooks => [.. _chosen.SelectMany(x => x.Volumes)];

    private void Choose(IReadOnlyList<ShelfCell> cells)
    {
        foreach (var cell in _chosen.Except(cells)) cell.IsSelected = false;
        foreach (var cell in cells) cell.IsSelected = true;
        var isSame = _chosen.SequenceEqual(cells);
        _chosen = cells;
        Selected = cells.LastOrDefault();
        if (isSame) return;
        OnPropertyChanged(nameof(ChosenText));
        OnPropertyChanged(nameof(RemoveText));
        OnPropertyChanged(nameof(HasMany));
        RemoveCommand.NotifyCanExecuteChanged();
        MakeSeriesCommand.NotifyCanExecuteChanged();
        AddToSeriesCommand.NotifyCanExecuteChanged();
        UnbindSeriesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSeriesChosen));
        OnPropertyChanged(nameof(HasPicked));
        PickCoverCommand.NotifyCanExecuteChanged();
        FindCoverCommand.NotifyCanExecuteChanged();
        ResetCoverCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanShowUnbindAll));
        LoadPicker();
    }

    [RelayCommand]
    private void CloseDetails() => Selected = null;

    async partial void OnSelectedChanged(ShelfCell? oldValue, ShelfCell? newValue)
    {
        if (newValue is null && _chosen.Count > 0) Choose([]);
        _coverLoad?.Cancel();
        Cover = newValue?.Cover;
        if (newValue is not null) await LoadCoverAsync(newValue);
    }

    private async Task LoadCoverAsync(ShelfCell cell)
    {
        _coverLoad?.Cancel();
        var load = _coverLoad = new CancellationTokenSource();
        try
        {
            var image = await cell.ReadAsync(CoverImage.Large, load.Token);
            if (!load.IsCancellationRequested) Cover = image;
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>누운 표지를 90도 돌린다(R109). 책 파일은 고치지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanTurnCover))]
    private async Task TurnCoverAsync()
    {
        if (Selected?.CoverFile is { } file && await CoverImage.TurnAsync(file) is { Length: > 0 } problem) Message = problem;
    }

    private bool CanTurnCover => Cover is not null;

    private void OnCoverTurned(IReadOnlyList<ScannedBook> books)
    {
        var keys = books.Select(CoverTurnStore.KeyOf).ToHashSet();
        bool IsChanged(ShelfCell x) => x.Volumes.SelectMany(y => y.Files).Any(y => keys.Contains(CoverTurnStore.KeyOf(y.File)));
        foreach (var cell in _covers.Where(IsChanged).ToList()) _ = cell.RefreshAsync();
        if (Selected is { } selected && IsChanged(selected)) _ = LoadCoverAsync(selected);
        OnPropertyChanged(nameof(HasPicked));
        ResetCoverCommand.NotifyCanExecuteChanged();
    }

    // ── 표지 지정과 찾기 (R115, R116) ──

    private bool CanPickCover => _chosen.Count > 0;
    private List<ScannedBook> ChosenFiles => [.. ChosenBooks.SelectMany(x => x.Files).Select(x => x.File)];
    /// <summary>표지를 따로 지정한 책을 골랐는지 여부.</summary>
    public bool HasPicked => _chosen.Count > 0 && ChosenFiles.Any(CoverImage.IsPicked);

    private void Tell(string text) => (CanUndoMove, Notice) = (false, text);

    /// <summary>PC의 그림을 고른 책의 표지로 지정한다. 책 파일은 고치지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanPickCover))]
    private async Task PickCoverAsync()
    {
        Notice = "";
        var (files, count) = (ChosenFiles, ChosenBooks.Count);
        if (files.Count == 0 || main.AskPicture() is not { } path) return;
        byte[] image;
        try
        {
            if (new FileInfo(path).Length > CoverImage.MaxFile)
            {
                Tell("그림 파일이 너무 큽니다. 30MB보다 작은 그림을 골라 주세요.");
                return;
            }
            image = await File.ReadAllBytesAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Tell($"그림을 읽지 못했습니다. {e.Message}");
            return;
        }
        if (!await Task.Run(() => CoverImage.CanDraw(image)))
        {
            Tell("표지로 쓸 수 없는 그림입니다. JPG, PNG, WebP 그림을 골라 주세요.");
            return;
        }
        if (count > 1 && !await main.Confirm("같은 표지를 지정할까요?", $"고른 책 {count:N0}권에 모두 이 그림을 표지로 지정합니다. 책 파일은 바뀌지 않으며, [표지]의 [원래 표지로]로 되돌릴 수 있습니다.", "지정", "취소")) return;
        Tell(await CoverImage.PickAsync([(files, image)]) is { Length: > 0 } problem ? problem : $"{count:N0}권의 표지를 지정했습니다.");
    }

    /// <summary>지정한 표지를 풀고 책 안의 표지로 돌아간다.</summary>
    [RelayCommand(CanExecute = nameof(HasPicked))]
    private async Task ResetCoverAsync()
    {
        Notice = "";
        var files = ChosenFiles.Where(CoverImage.IsPicked).ToList();
        if (files.Count == 0) return;
        if (files.Count > 1 && !await main.Confirm("원래 표지로 되돌릴까요?", $"고른 책에서 지정한 표지 {files.Count:N0}개를 지웁니다. 책 파일은 바뀌지 않습니다.", "되돌리기", "취소")) return;
        Tell(await CoverImage.ResetAsync(files) is { Length: > 0 } problem ? problem : "원래 표지로 되돌렸습니다.");
    }

    private bool CanFindCover => _chosen.Count > 0 && !main.IsBusy;

    /// <summary>국립중앙도서관에서 표지를 찾아 사용자가 고른 것만 저장한다.</summary>
    [RelayCommand(CanExecute = nameof(CanFindCover))]
    private async Task FindCoverAsync()
    {
        Notice = "";
        var books = ChosenBooks;
        if (main.Online.CreateCoverFinder(main.Settings) is not { } finder)
        {
            Tell("표지를 찾으려면 설정의 [온라인 조회]에서 국립중앙도서관을 켜고 인증키를 입력해 주세요. PC의 그림은 [표지]의 [PC의 그림으로 지정]으로 넣을 수 있습니다.");
            return;
        }
        if (!main.Settings.UseOnline)
        {
            if (!await main.Confirm(OnlineAccess.ConsentTitle, OnlineAccess.ConsentText, "동의하고 사용", "취소")) return;
            main.SaveSettings(main.Settings with { UseOnline = true });
        }
        if (books.Count > 1)
        {
            Tell("표지가 없는 책을 고르는 중입니다.");
            var has = new ConcurrentDictionary<ShelfBook, bool>(ReferenceEqualityComparer.Instance as IEqualityComparer<ShelfBook>);
            await Parallel.ForEachAsync(books, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (x, ct) => has[x] = await new ShelfCell([x]).ReadAsync(CoverImage.Small, ct) is not null);
            books = [.. books.Where(x => !has[x])];
            Notice = "";
            if (books.Count == 0)
            {
                Tell("고른 책에는 모두 표지가 있습니다. 다른 표지로 바꾸려면 한 권만 골라 찾아 주세요.");
                return;
            }
        }
        var search = new CoverSearchViewModel(finder, books);
        if (!main.AskCovers(search) || search.Chosen is not { Count: > 0 } chosen) return;
        Tell(await CoverImage.PickAsync([.. chosen.Select(x => ((IReadOnlyList<ScannedBook>)[.. x.Book.Files.Select(y => y.File)], x.Selected!.Cover.Image))]) is { Length: > 0 } problem ? problem : $"{chosen.Count:N0}권의 표지를 넣었습니다.");
    }

    // ── 다른 분류로 이동 (R83) ──

    public GenrePicker Picker { get; } = new();
    /// <summary>몇 권을 옮기게 되는지. 시리즈의 다른 권도 센다.</summary>
    [ObservableProperty] public partial string MoveScope { get; set; } = "";
    /// <summary>방금 옮긴 결과.</summary>
    [ObservableProperty] public partial string Notice { get; set; } = "";

    private void LoadPicker()
    {
        List<(string Genre, string SubGenre)> places = [.. _chosen.Select(x => (x.Book.Genre, x.Book.SubGenre)).Distinct()];
        Picker.Set(main.Settings.Genres, places is [var one] ? one.Genre : null, places.Count == 1 ? places[0].SubGenre : "");
        var (moving, chosen) = (Moving().Count, ChosenBooks.Count);
        MoveScope = moving > chosen ? $"고른 책 {chosen:N0}권과 같은 시리즈까지 모두 {moving:N0}권을 옮깁니다."
            : chosen > 1 ? $"고른 책 {chosen:N0}권을 옮깁니다." : "";
        MoveCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<ShelfBook> Moving() => _books is null || _chosen.Count == 0 ? [] : ShelfMove.WithSeries(ChosenBooks, _books);

    public void OnExecutionChanged()
    {
        MoveCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        MakeSeriesCommand.NotifyCanExecuteChanged();
        AddToSeriesCommand.NotifyCanExecuteChanged();
        UnbindSeriesCommand.NotifyCanExecuteChanged();
        UnbindOpenedCommand.NotifyCanExecuteChanged();
        FindCoverCommand.NotifyCanExecuteChanged();
        UndoMoveCommand.NotifyCanExecuteChanged();
    }

    private bool CanMove => _chosen.Count > 0 && Picker.IsComplete && main.Execution?.CanMoveShelved == true;

    [RelayCommand(CanExecute = nameof(CanMove))]
    private Task MoveAsync() => MoveToAsync(Moving(), Picker.Genre!.Name, Picker.Path);

    private Task MoveToAsync(IReadOnlyList<ShelfBook> books, string genre, string? sub) => RelocateAsync(books, x => ShelfMove.Plan(main.Planner, x, books, genre, sub), "고른 책을 옮길까요?", "이동",
        "이미 그 분류에 있습니다. 다른 장르를 골라 주세요.", () => main.RememberGenre(ShelfMove.Groups(books), genre, sub));

    // ── 끌어다 놓아 이동 (R92) ──

    private string? _dragRoot;
    private IReadOnlyList<ShelfBook> _dragged = [];
    private object? _dropTarget;

    /// <summary>끌고 있는 책 옆에 보여주는 말.</summary>
    [ObservableProperty] public partial string DragText { get; set; } = "";

    /// <summary>고르지 않은 책을 끌면 그 책만, 고른 책을 끌면 고른 책을 모두 끈다.</summary>
    public void BeginDrag(ShelfCell cell)
    {
        if (!_chosen.Contains(cell)) Choose([cell]);
        _dragged = Moving();
        _dragRoot = ShelfMove.FindRoot(Folder, main.Target, _dragged);
        PointAt(null);
    }

    /// <summary>놓을 곳을 가리킨다. 놓을 수 있으면 표시하고 true.</summary>
    /// <param name="target"><see cref="FolderNode"/>, <see cref="ShelfTab"/>, <see cref="ShelfSection"/>. 그 밖의 곳이면 null.</param>
    public bool PointAt(object? target)
    {
        var place = PlaceOf(target);
        var moving = place is null ? _dragged.Count : _dragged.Count(x => !place.Holds(x));
        var canDrop = place is not null && moving > 0 && main.Execution?.CanMoveShelved == true;
        // 끌기를 시작한 선반 위에서는 놓을 수 없다는 말 대신 놓을 곳을 알려준다.
        if (!canDrop && target is ShelfSection home && _dragged.All(x => x.Genre == home.Genre && x.SubGenre == home.SubGenre)) (target, place, moving) = (null, null, _dragged.Count);
        DragText = main.Execution?.CanMoveShelved != true ? "지금 하는 작업이 끝나면 옮길 수 있습니다"
            : _dragRoot is null ? "대상 폴더 밖의 책이 섞여 있어 옮길 수 없습니다"
            : place is null ? target is null ? $"{moving:N0}권 · 폴더, 장르 탭, 다른 선반에 놓으세요"
                : target is ShelfSection ? "이 선반에는 놓을 수 없습니다" : "장르 폴더가 아니어서 놓을 수 없습니다"
            : moving == 0 ? $"이미 {place.Name}에 있습니다" : $"{place.Name} · {moving:N0}권 이동";
        Mark(canDrop ? target : null);
        return canDrop;
    }

    /// <summary>끌기를 마친다. 놓은 곳이 있으면 한 번 더 묻고 옮긴다.</summary>
    public Task EndDragAsync(object? target)
    {
        var (books, place) = (_dragged, PlaceOf(target));
        Mark(null);
        _dragged = [];
        DragText = "";
        books = place is null ? [] : [.. books.Where(x => !place.Holds(x))];
        return books.Count == 0 || main.Execution?.CanMoveShelved != true ? Task.CompletedTask : MoveToAsync(books, place!.Genre, place.SubGenre);
    }

    private ShelfPlace? PlaceOf(object? target) => _dragRoot is null ? null : target switch
    {
        FolderNode node => ShelfMove.PlaceAt(Path.Combine(Folder, node.Path), _dragRoot, main.Settings.Genres),
        ShelfSection shelf => ShelfMove.PlaceOfShelf(shelf.Genre, shelf.SubGenre, main.Settings.Genres),
        ShelfTab { Genre: { } genre } when main.Settings.Genres.Any(x => x.Name == genre) => new ShelfPlace(genre, null),
        _ => null,
    };

    private void Mark(object? target)
    {
        if (ReferenceEquals(_dropTarget, target)) return;
        Set(_dropTarget, false);
        Set(_dropTarget = target, true);

        static void Set(object? x, bool value)
        {
            if (x is FolderNode node) node.IsDropTarget = value;
            if (x is ShelfTab tab) tab.IsDropTarget = value;
            if (x is ShelfSection shelf) shelf.IsDropTarget = value;
        }
    }

    // ── 시리즈로 묶기 (R90) ──

    /// <summary>같은 책의 여러 형식만으로는 시리즈가 되지 않는다.</summary>
    private bool CanMakeSeries => ChosenBooks.DistinctBy(x => x.Main.Key).Count() > 1 && main.Execution?.CanMoveShelved == true;

    /// <summary>고른 책을 시리즈 폴더 하나로 옮긴다. 이미 시리즈에 있는 책은 그 시리즈의 모든 권을 함께 묶는다.</summary>
    [RelayCommand(CanExecute = nameof(CanMakeSeries))]
    private async Task MakeSeriesAsync()
    {
        var (books, chosen) = (Moving(), ChosenBooks);
        var name = SeriesName.Suggest(chosen.Select(x => x.Series), [.. chosen.Select(x => new BookItem(x.Main.File))]);
        // 이미 있는 시리즈에 더하는 것이면 그 시리즈가 있는 곳, 아니면 고른 책이 가장 많은 곳에 둔다.
        var place = books.Where(x => main.Settings.Genres.Any(y => y.Name == x.Genre)).GroupBy(x => (x.Genre, x.SubGenre))
            .OrderByDescending(x => x.Any(y => y.Series == name)).ThenByDescending(x => x.Count()).FirstOrDefault()?.Key;
        var picker = new GenrePicker();
        picker.Set(main.Settings.Genres, place?.Genre, place?.SubGenre ?? "");
        var request = new SeriesRequest($"고른 책 {chosen.Count:N0}권을 시리즈로 묶습니다", [.. books.Select(x => x.TitleWithFormat)],
            (books.Count > chosen.Count ? $"같은 시리즈의 다른 권까지 모두 {books.Count:N0}권을 묶습니다. " : "") + "다음 창에서 옮길 위치를 한 번 더 확인합니다.", picker) { Name = name };
        if (!main.AskSeries(request) || !CanMakeSeries) return;
        var (genre, sub) = (picker.Genre!.Name, picker.Path);
        var bound = ShelfMove.Bind(books, request.Name, genre, sub);
        await RelocateAsync(bound, x => ShelfMove.Plan(main.Planner, x, bound, genre, sub), "시리즈로 묶을까요?", "묶기", "이미 그 시리즈로 묶여 있습니다.", () => main.RememberSeries(ShelfMove.Groups(bound), genre, sub));
    }

    // ── 있는 시리즈에 추가 (R93) ──

    private bool CanAddToSeries => _chosen.Count > 0 && main.Execution?.CanMoveShelved == true;

    /// <summary>고른 책을 이미 있는 시리즈의 폴더로 옮긴다. 다른 시리즈의 책이면 그 시리즈의 모든 권을 함께 넣는다.</summary>
    [RelayCommand(CanExecute = nameof(CanAddToSeries))]
    private async Task AddToSeriesAsync()
    {
        Notice = "";
        var books = Moving();
        if (books.Count == 0) return;
        var all = ShelfMove.SeriesFor(books, _books!, main.Settings.Genres);
        if (all.Count == 0)
        {
            CanUndoMove = false;
            Notice = "책장에 넣을 수 있는 다른 시리즈가 없습니다. 두 권 이상을 골라 [시리즈로 묶기]로 새 시리즈를 만들 수 있습니다.";
            return;
        }
        var request = new AddToSeriesRequest([.. books.Select(x => x.Title)],
            (books.Count > ChosenBooks.Count ? $"같은 시리즈의 다른 권까지 모두 {books.Count:N0}권을 넣습니다. " : "") + "다음 창에서 옮길 위치를 한 번 더 확인합니다.", all);
        if (!main.AskAddToSeries(request) || request.Selected is not { } series || !CanAddToSeries) return;
        var bound = ShelfMove.AddTo(series, books);
        await RelocateAsync(bound, x => ShelfMove.Plan(main.Planner, x, bound, series.Genre, series.SubGenre), $"'{series.Name}' 시리즈에 넣을까요?", "추가", "이미 그 시리즈에 있습니다.",
            () => main.RememberSeries(ShelfMove.Groups(bound), series.Genre, series.SubGenre));
    }

    // ── 시리즈 풀기 (R110) ──

    /// <summary>펼쳐 보고 있는 시리즈의 모든 권. 없으면 비어 있다.</summary>
    private IReadOnlyList<ShelfBook> OpenedVolumes => SelectedTab?.Series is { } key && _stacks.GetValueOrDefault(key) is { } stack ? stack.Volumes : [];
    /// <summary>모든 권을 푸는 단추를 보여줄지. 책을 골랐으면 책 정보의 단추로 고른 권만 푼다.</summary>
    public bool CanShowUnbindAll => OpenedVolumes.Count > 0 && _chosen.Count == 0;
    public bool HasSeriesChosen => ChosenBooks.Any(x => x.Series.Length > 0);
    private bool CanUnbind => HasSeriesChosen && main.Execution?.CanMoveShelved == true;
    private bool CanUnbindOpened => OpenedVolumes.Count > 0 && main.Execution?.CanMoveShelved == true;

    /// <summary>고른 권을 시리즈에서 뺀다. 모아 둔 시리즈를 골랐으면 모든 권이다.</summary>
    [RelayCommand(CanExecute = nameof(CanUnbind))]
    private Task UnbindSeriesAsync() => UnbindAsync(ChosenBooks);

    /// <summary>펼쳐 보고 있는 시리즈를 모두 푼다.</summary>
    [RelayCommand(CanExecute = nameof(CanUnbindOpened))]
    private Task UnbindOpenedAsync() => UnbindAsync(OpenedVolumes);

    private async Task UnbindAsync(IReadOnlyList<ShelfBook> chosen)
    {
        Notice = "";
        if (_books is not { } all) return;
        var books = ShelfMove.ToUnbind(chosen, all);
        var inFolder = books.Where(ShelfMove.IsInSeriesFolder).ToList();
        if (inFolder.Count == 0)
        {
            // 이름으로만 묶여 있던 책은 옮길 곳이 없으므로 푼 것만 기억한다.
            CanUndoMove = false;
            if (!await main.ChangeCorrectionsAsync(null, x => ShelfMove.RememberUnbound(x, books)))
            {
                Notice = main.Work.Message;
                return;
            }
            Notice = $"책 {books.Count:N0}권을 시리즈에서 풀었습니다. 시리즈 폴더에 있던 책이 아니어서 파일은 옮기지 않았습니다.";
            await LoadAsync(Folder);
            return;
        }
        var unbound = books.ToHashSet();
        var left = all.Where(x => !unbound.Contains(x) && inFolder.Any(y => y.SeriesKey == x.SeriesKey)).GroupBy(x => x.SeriesKey).Select(x => $"'{x.First().Series}' 시리즈에는 {x.Count():N0}권이 남습니다.");
        await RelocateAsync(inFolder, x => ShelfMove.Unbind(main.Planner, x, inFolder), "시리즈를 풀까요?", "풀기", "이미 시리즈 폴더 밖에 있습니다.",
            () => main.RememberUnbound(books), string.Join(Environment.NewLine, left));
    }

    /// <summary>옮길 위치를 보여주고 확인을 받은 뒤 옮긴다.</summary>
    /// <param name="note">확인 창에 더 적을 말.</param>
    private async Task RelocateAsync(IReadOnlyList<ShelfBook> books, Func<TargetLibrary, MovePlan> makePlan, string question, string action, string nothing, Action remember, string note = "")
    {
        Notice = "";
        if (ShelfMove.FindRoot(Folder, main.Target, books) is not { } root)
        {
            Notice = "대상 폴더 밖의 책이 섞여 있어 옮길 수 없습니다. 대상 폴더에 있는 책만 고르거나, 밖의 책은 [책 분류] 탭에서 정리해 주세요.";
            return;
        }
        MovePlan plan;
        try { plan = await Task.Run(() => makePlan(TargetLibrary.Read(root, null, main.Closing))); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"폴더를 확인하지 못했습니다. {e.Message}";
            return;
        }
        var moves = plan.Movable.ToList();
        if (moves.Count == 0)
        {
            Notice = plan.Moves.FirstOrDefault(x => x.Kind == MoveKind.Blocked)?.Note ?? nothing;
            return;
        }
        if (!await main.Confirm(question, Describe(books, plan, moves, root, note), action, "취소") || main.Execution?.CanMoveShelved != true) return;
        var (text, hasMoved) = await main.Execution.MoveShelvedAsync(plan, remember);
        Notice = text;
        CanUndoMove = hasMoved;
        if (!hasMoved) return;
        main.FillHashes();
        await main.Work.OnShelfMovedAsync(moves.Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private static string Describe(IReadOnlyList<ShelfBook> books, MovePlan plan, List<PlannedMove> moves, string root, string note)
    {
        // 이미 제자리에 있는 책은 빼고 보여준다.
        var moving = moves.Select(x => x.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        books = [.. books.Where(x => x.Files.Any(y => moving.Contains(y.File.FullPath)))];
        var lines = new List<string> { $"책 {books.Count:N0}권(파일 {moves.Count:N0}개)을 옮깁니다.", "" };
        lines.AddRange(books.Take(5).Select(x => $"· {x.TitleWithFormat}"));
        if (books.Count > 5) lines.Add($"외 {books.Count - 5:N0}권");
        var folders = moves.Select(x => x.ToFolder!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lines.AddRange(["", "옮길 위치", .. folders.Take(3).Select(x => Path.Combine(root, x))]);
        if (folders.Count > 3) lines.Add($"외 폴더 {folders.Count - 3:N0}개");
        lines.Add("");
        if (moves.Count(x => x.IsRenamed) is var renamed and > 0) lines.Add($"이름이 겹치는 {renamed:N0}개는 [2] 같은 번호를 붙입니다.");
        if (plan.Moves.Count(x => x.Kind == MoveKind.Blocked) is var blocked and > 0) lines.Add($"자리를 만들 수 없는 {blocked:N0}개는 그대로 둡니다.");
        if (note.Length > 0) lines.Add(note);
        lines.Add("끝난 뒤 [되돌리기]로 원래대로 돌릴 수 있습니다.");
        return string.Join(Environment.NewLine, lines);
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(UndoMoveCommand))] public partial bool CanUndoMove { get; set; }
    private bool CanUndoNow => CanUndoMove && main.Execution?.UndoCommand.CanExecute(null) == true;

    /// <summary>방금 옮긴 책을 되돌린다. 책 분류 탭의 [되돌리기]와 같다.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoNow))]
    private Task UndoMoveAsync() => main.Execution.UndoCommand.ExecuteAsync(null);

    // ── 고른 책 삭제 (R85) ──

    /// <summary>책 정보의 제목. 여러 권을 골랐으면 몇 권인지 보여준다.</summary>
    public string ChosenText => HasMany ? $"{ChosenBooks.Count:N0}권 고름" : "책 정보";
    public bool HasMany => ChosenBooks.Count > 1;
    public string RemoveText => HasMany ? $"고른 책 {ChosenBooks.Count:N0}권 삭제" : "이 책 삭제";

    private bool CanRemove => _chosen.Count > 0 && main.Execution?.CanRemoveDuplicates == true;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        Notice = "";
        var books = ChosenBooks;
        List<ScannedBook> files = [.. books.SelectMany(x => x.Files).Select(x => x.File)];
        var names = books.Take(5).Select(x => $"· {x.TitleWithFormat}").ToList();
        if (books.Count > names.Count) names.Add($"외 {books.Count - names.Count:N0}권");
        var text = $"""
            책 {books.Count:N0}권(파일 {files.Count:N0}개, {BookRow.FormatSize(files.Sum(x => x.Size))})을 지웁니다.

            {string.Join(Environment.NewLine, names)}

            [되돌리기]로는 되살릴 수 없습니다. 필요하면 Windows 휴지통에서 복원하세요.
            """;
        if (!await main.Confirm("고른 책을 휴지통으로 보낼까요?", text, "휴지통으로 보내기", "취소") || !CanRemove) return;
        var results = await main.Work.RemoveFilesAsync(files);
        CanUndoMove = false;
        Notice = $"파일 {results.Count(x => x.Reason is null):N0}개를 휴지통으로 보냈습니다. {BookListViewModel.DescribeKept(results)}".TrimEnd();
        await main.Work.ShowRemovedAsync(results);
    }

    /// <summary>독서대에서 연다(R98). 독서대가 읽지 못하는 형식은 기본 프로그램으로 연다.</summary>
    [RelayCommand]
    private async Task OpenFileAsync(ShelfCell? cell)
    {
        Message = "";
        if ((cell ?? Selected) is not { } book) return;
        var path = book.Book.Main.File.FullPath;
        if (book.IsSeries) OpenSeries(book);
        else if (!BookContent.CanRead(path) || !File.Exists(path)) Message = BookOpener.OpenFile(path);
        else await main.Desk.OpenAsync(path, book.Book.Title, book.Authors);
    }

    [RelayCommand]
    private void OpenOutside() => Message = Selected is { } book ? BookOpener.OpenFile(book.Book.Main.File.FullPath) : "";

    [RelayCommand]
    private void OpenFolder() => Message = Selected is { } book ? BookOpener.OpenFolder(book.Book.Main.File.FullPath) : "";
}
