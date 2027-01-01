using System.Data.Common;
using System.IO;
using System.Windows.Media;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Library;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Progress;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

public enum StatScreen { Simulation, Work, Library }

public sealed record StatScreenItem(StatScreen Kind, string Name, int Count = 1);

/// <summary>실행 결과 통계에서 고를 작업.</summary>
public sealed record StatJob(WorkJob Job)
{
    public string Name => $"{Job.StartedAt:yyyy-MM-dd HH:mm}  {(Job.Source.Equals(Job.Target, StringComparison.OrdinalIgnoreCase) ? "재분류" : Job.IsCopy ? "복사" : "이동")} {Job.Done:N0}개";
}

/// <summary>통계 탭(R50~R54, R66, R68). 파일은 읽기만 한다.</summary>
public sealed partial class StatisticsViewModel : ObservableObject
{
    public const string AllGenres = "모든 장르", AllFormats = "모든 형식";
    private readonly MainViewModel _main;
    private readonly LibraryStore _library;
    private CancellationTokenSource? _build, _filter, _refresh, _coverLoad;
    private bool _isReplacing;

    public StatisticsViewModel(MainViewModel main, string dataDirectory)
    {
        _main = main;
        _library = new LibraryStore(dataDirectory);
        CoverImage.Changed += x =>
        {
            if (SelectedBook is { } book && x.Any(y => CoverTurnStore.IsSame(book.File, y))) _ = LoadCoverAsync(book, isTurned: true);
        };
        SelectedScreen = Screens[0];
        // 시뮬레이션에서 장르를 고치면 통계도 바로 바뀐다(R47).
        main.Simulation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(BookListViewModel.Plan) or nameof(BookListViewModel.IsStale) && IsShown && Screen == StatScreen.Simulation) _ = ShowAsync();
        };
    }

    public IReadOnlyList<StatScreenItem> Screens { get; } = [new(StatScreen.Simulation, "시뮬레이션"), new(StatScreen.Work, "실행 결과"), new(StatScreen.Library, "서재")];
    public JobViewModel Job { get; } = new("서재 확인");
    private StatScreen Screen => SelectedScreen.Kind;
    private bool IsShown => _main.SelectedTab == MainViewModel.StatisticsTab;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWork), nameof(IsLibrary))] public partial StatScreenItem SelectedScreen { get; set; }
    public bool IsWork => Screen == StatScreen.Work;
    public bool IsLibrary => Screen == StatScreen.Library;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReport)), NotifyCanExecuteChangedFor(nameof(ShowAllCommand))] public partial StatReport? Report { get; set; }
    public bool HasReport => Report is not null;
    /// <summary>통계가 없을 때의 안내.</summary>
    [ObservableProperty] public partial string EmptyText { get; set; } = "";
    /// <summary>통계는 보이지만 함께 알려야 할 내용.</summary>
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SummaryItem> Summary { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<StatJob> Jobs { get; set; } = [];
    [ObservableProperty] public partial StatJob? SelectedJob { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMissing))] public partial IReadOnlyList<StatTable> Tables { get; set; } = [];
    public bool HasMissing => Tables.Any(x => x.HasMissing);
    [ObservableProperty] public partial StatTable? SelectedTable { get; set; }
    [ObservableProperty] public partial IReadOnlyList<StatRow> Rows { get; set; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ShowAllCommand))] public partial StatRow? SelectedRow { get; set; }
    /// <summary>차트에 권수 대신 용량을 그린다.</summary>
    [ObservableProperty] public partial bool ShowSize { get; set; }
    [ObservableProperty] public partial bool OnlyMissing { get; set; }

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Genres { get; set; } = [AllGenres];
    [ObservableProperty] public partial IReadOnlyList<string> Formats { get; set; } = [AllFormats];
    [ObservableProperty] public partial string? Genre { get; set; } = AllGenres;
    [ObservableProperty] public partial string? Format { get; set; } = AllFormats;
    [ObservableProperty] public partial IReadOnlyList<StatBook> Books { get; set; } = [];
    [ObservableProperty] public partial string ListTitle { get; set; } = "";
    [ObservableProperty] public partial string ListCount { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedSize)), NotifyCanExecuteChangedFor(nameof(OpenFileCommand), nameof(OpenFolderCommand))] public partial StatBook? SelectedBook { get; set; }
    public string SelectedSize => SelectedBook is { } book ? $"{book.Format}  ·  {BookRow.FormatSize(book.Size)}" : "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TurnCoverCommand))] public partial ImageSource? Cover { get; set; }

    // ── 화면 고르기 ──

    /// <summary>통계 탭을 열 때마다 최신 상태로 맞춘다.</summary>
    public void OnShown() => _ = ShowAsync();

    partial void OnSelectedScreenChanged(StatScreenItem value)
    {
        if (_library is null) return; // 만드는 중
        Clear();
        OnlyMissing = false;
        Search = "";
        _ = ShowAsync();
    }

    /// <summary>실제 작업이나 시뮬레이션이 시작되면 서재를 읽지 않고, 끝나면 바뀐 내용을 반영한다.</summary>
    public void OnBusyChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        if (_main.IsBusy) _refresh?.Cancel();
        else if (IsShown && Screen != StatScreen.Simulation) _ = ShowAsync();
    }

    /// <summary>방금 끝난 작업의 통계를 연다(R32).</summary>
    public async Task ShowJobAsync(long id)
    {
        SelectedJob = null;
        _wantedJob = id;
        SelectedScreen = Screens[1];
        _main.SelectedTab = MainViewModel.StatisticsTab;
        await ShowAsync();
    }

    private long? _wantedJob;

    private Task ShowAsync() => Screen switch
    {
        StatScreen.Simulation => ShowSimulationAsync(),
        StatScreen.Work => ShowJobsAsync(),
        _ => ShowLibraryAsync(),
    };

    private void Clear(string emptyText = "")
    {
        _build?.Cancel();
        Report = null;
        Tables = [];
        SelectedTable = null;
        Rows = [];
        SelectedRow = null;
        Summary = [];
        Books = [];
        SelectedBook = null;
        Message = "";
        EmptyText = emptyText;
    }

    private async Task ShowSimulationAsync()
    {
        if (_main.Simulation.Plan is not { } plan)
        {
            Clear("분류 시뮬레이션 탭에서 [시뮬레이션 시작]을 누르거나 저장한 결과를 불러오면 예상 통계가 나옵니다.");
            return;
        }
        if (await BuildAsync(() => SimulationStats.Build(plan)) is not { } report) return;
        var summary = report[SimulationStats.Summary].Rows.ToDictionary(x => x.Name);
        SummaryItem Item(string name, string tone, bool size = false) => new(name, $"{summary[name].Books:N0}권{(size ? $" ({BookRow.FormatSize(summary[name].Size)})" : "")}", summary[name].Books == 0 ? "Normal" : tone);
        Summary =
        [
            Item("전체", "Source", true), Item("장르 폴더로 정리", "Target"), new("시리즈", $"{report["시리즈"].Rows.Count:N0}개", "Series"),
            Item("중복", "Caution", true), Item("미분류", "Bad"), Item("확인 필요", "Caution"), Item("제외", "Normal"),
        ];
        Message = _main.Simulation.IsStale ? "폴더나 설정이 바뀌어 지금 상태와 다를 수 있습니다. 시뮬레이션을 다시 실행해 주세요." : "";
    }

    private async Task ShowJobsAsync()
    {
        try
        {
            var jobs = await Task.Run(() => _main.Execution.Journal.List().Select(x => new StatJob(x)).ToList());
            if (Screen != StatScreen.Work) return;
            var id = _wantedJob ?? SelectedJob?.Job.Id;
            _wantedJob = null;
            _isReplacing = true;
            Jobs = jobs;
            SelectedJob = jobs.FirstOrDefault(x => x.Job.Id == id) ?? jobs.FirstOrDefault();
            _isReplacing = false;
        }
        catch (Exception e) when (IsStorageError(e))
        {
            Clear($"작업 기록을 읽지 못했습니다. {e.Message}");
            return;
        }
        await ShowJobAsync();
    }

    partial void OnSelectedJobChanged(StatJob? value)
    {
        if (!_isReplacing && value is not null) _ = ShowJobAsync();
    }

    private async Task ShowJobAsync()
    {
        if (SelectedJob?.Job is not { } job)
        {
            Clear("아직 실행한 작업이 없습니다. 책 분류 탭에서 책을 정리하면 예상과 실제 결과를 비교할 수 있습니다.");
            return;
        }
        if (await BuildAsync(() => WorkStats.Build(job, _main.Execution.Journal.Items(job.Id))) is not { } report) return;
        List<SummaryItem> summary = [new("소요 시간", WorkStats.Duration(job) is { } time ? FormatTime(time) : "끝나지 않음", "Source")];
        summary.AddRange(report[WorkStats.Results].Rows.Where(x => x.Books > 0).Select(x => new SummaryItem(x.Name, $"{x.Books:N0}권", x.Name switch { "성공" => "Good", "실패" or "확인 필요" => "Bad", "중복" or "미분류" => "Caution", _ => "Normal" })));
        Summary = summary;
        Message = job.Undo is not null ? "되돌린 작업입니다. 실제 권수는 되돌린 뒤의 상태입니다." : "";
    }

    private static string FormatTime(TimeSpan time) => time switch
    {
        { TotalSeconds: < 1 } => "1초 미만",
        { TotalMinutes: < 1 } => $"{time.Seconds}초",
        { TotalHours: < 1 } => $"{time.Minutes}분 {time.Seconds}초",
        _ => $"{(int)time.TotalHours}시간 {time.Minutes}분",
    };

    // ── 서재 ──

    /// <summary>저장해 둔 현황을 먼저 보여주고, 대상 폴더에서 바뀐 부분만 다시 읽는다(R52).</summary>
    private async Task ShowLibraryAsync()
    {
        var target = _main.Target.Trim();
        if (target.Length == 0 || !Path.IsPathFullyQualified(target))
        {
            Clear("책 분류 탭에서 대상 폴더를 지정하면 정리된 책의 현황이 나옵니다.");
            return;
        }
        if (Report is null || _shownTarget != target) await LoadLibraryAsync(target);
        if (Screen == StatScreen.Library && RefreshCommand.CanExecute(null)) await RefreshCommand.ExecuteAsync(null);
    }

    private string? _shownTarget;

    private async Task LoadLibraryAsync(string target)
    {
        var genres = _main.Settings.Genres;
        DateTime? checkedAt = null;
        var report = await BuildAsync(() =>
        {
            var saved = _library.Load(target);
            checkedAt = saved.CheckedAt;
            return LibraryStats.Build(saved, genres);
        }, x => x.Books.Count > 0 || checkedAt is not null);
        if (report is null) return;
        _shownTarget = target;
        var all = report[LibraryStats.Summary].Rows[0];
        var series = report[LibraryStats.SeriesTable].Rows;
        Summary =
        [
            new("전체", $"{all.Books:N0}권 ({BookRow.FormatSize(all.Size)})", "Target"), new("시리즈", $"{series.Count:N0}개", "Series"),
            new("빠진 권이 있는 시리즈", $"{series.Count(x => x.Missing.Length > 0):N0}개", series.Any(x => x.Missing.Length > 0) ? "Caution" : "Normal"),
            new("마지막 확인", checkedAt is { } time ? $"{time:yyyy-MM-dd HH:mm}" : "아직 끝나지 않음", "Normal"),
        ];
    }

    private bool CanRefresh => !_main.IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        var target = _main.Target.Trim();
        if (target.Length == 0 || !Path.IsPathFullyQualified(target)) return;
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(_main.Closing);
        _refresh = refresh;
        Job.Start();
        _main.ActiveJob = Job;
        var text = "서재 확인을 멈췄습니다";
        var problem = "";
        try
        {
            var progress = new Progress<JobProgress>(Job.Update);
            var change = await Task.Run(() => _library.RefreshAsync(target, progress, refresh.Token));
            text = change is { Read: 0, Removed: 0 } ? "서재가 최신 상태입니다" : $"서재를 갱신했습니다  새로 읽은 파일 {change.Read:N0}개, 없어진 파일 {change.Removed:N0}개";
            if (change.SkippedFolders.Count > 0) problem = $"열지 못한 폴더가 {change.SkippedFolders.Count:N0}개 있어 저장된 정보를 그대로 보여줍니다. {change.SkippedFolders[0]}";
        }
        catch (OperationCanceledException) { problem = _main.IsBusy ? "다른 작업이 끝나면 서재를 다시 확인합니다." : ""; }
        catch (DirectoryNotFoundException) { problem = "대상 폴더를 찾을 수 없어 마지막으로 저장한 현황을 보여줍니다."; }
        catch (Exception e) when (IsStorageError(e)) { problem = $"서재를 확인하지 못했습니다. {e.Message}"; }
        _refresh = null;
        Job.Finish(text, completed: problem.Length == 0);
        if (Screen != StatScreen.Library || _main.Closing.IsCancellationRequested) return;
        await LoadLibraryAsync(target);
        if (Report is null) EmptyText = problem.Length > 0 ? problem : "대상 폴더에 책이 없습니다.";
        else Message = problem;
    }

    public void OnSettingsChanged()
    {
        if (IsLibrary) Report = null; // 장르 목록이 바뀌면 폴더의 뜻도 달라진다.
    }

    // ── 표와 책 목록 ──

    /// <summary>뒤에서 통계를 만들어 보여준다. 그사이 다른 화면을 골랐으면 버리고 null을 돌려준다.</summary>
    private async Task<StatReport?> BuildAsync(Func<StatReport> build, Func<StatReport, bool>? hasContent = null)
    {
        _build?.Cancel();
        var mine = _build = new CancellationTokenSource();
        try
        {
            var report = await Task.Run(build);
            if (mine.IsCancellationRequested) return null;
            if (hasContent?.Invoke(report) == false)
            {
                Clear("서재를 확인하는 중입니다.");
                return null;
            }
            Show(report);
            return report;
        }
        catch (Exception e) when (IsStorageError(e))
        {
            if (!mine.IsCancellationRequested) Clear($"통계를 만들지 못했습니다. {e.Message}");
            return null;
        }
    }

    private static bool IsStorageError(Exception e) => e is DbException or IOException or UnauthorizedAccessException;

    /// <summary>숫자만 바뀌었을 때는 보고 있던 표와 항목을 그대로 둔다.</summary>
    private void Show(StatReport report)
    {
        var (table, row, book) = (SelectedTable?.Name, SelectedRow?.Name, SelectedBook?.File.FullPath);
        _isReplacing = true;
        Report = report;
        EmptyText = Message = "";
        Tables = [.. report.Tables.Where(x => x.Rows.Count > 0)];
        SelectedTable = Tables.FirstOrDefault(x => x.Name == table) ?? Tables.FirstOrDefault(x => x.Name == "장르") ?? Tables.FirstOrDefault();
        ApplyRows();
        SelectedRow = row is null || SelectedTable?.Name != table ? null : Rows.FirstOrDefault(x => x.Name == row);
        Genres = [AllGenres, .. report.Books.Select(x => x.Genre).Where(x => x.Length > 0).Distinct().Order(StringComparer.CurrentCulture)];
        Formats = [AllFormats, .. report.Books.Select(x => x.Format).Distinct().Order(StringComparer.Ordinal)];
        if (Genre is null || !Genres.Contains(Genre)) Genre = AllGenres;
        if (Format is null || !Formats.Contains(Format)) Format = AllFormats;
        _isReplacing = false;
        _ = FilterAsync(TimeSpan.Zero, book);
    }

    private void ApplyRows() => Rows = SelectedTable is null ? [] : OnlyMissing && SelectedTable.HasMissing ? [.. SelectedTable.Rows.Where(x => x.Missing.Length > 0)] : SelectedTable.Rows;

    partial void OnSelectedTableChanged(StatTable? value)
    {
        if (_isReplacing) return;
        if (value?.HasMissing != true) OnlyMissing = false;
        SelectedRow = null;
        ApplyRows();
    }

    partial void OnOnlyMissingChanged(bool value)
    {
        if (_isReplacing) return;
        if (value && Tables.FirstOrDefault(x => x.HasMissing) is { } series) SelectedTable = series;
        SelectedRow = null;
        ApplyRows();
    }

    partial void OnSelectedRowChanged(StatRow? value) { if (!_isReplacing) _ = FilterAsync(TimeSpan.Zero); }
    partial void OnSearchChanged(string value) { if (!_isReplacing) _ = FilterAsync(TimeSpan.FromMilliseconds(150)); }
    partial void OnGenreChanged(string? value) { if (!_isReplacing) _ = FilterAsync(TimeSpan.Zero); }
    partial void OnFormatChanged(string? value) { if (!_isReplacing) _ = FilterAsync(TimeSpan.Zero); }

    private bool CanShowAll => SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanShowAll))]
    private void ShowAll() => SelectedRow = null;

    private async Task FilterAsync(TimeSpan delay, string? selected = null)
    {
        _filter?.Cancel();
        var mine = _filter = new CancellationTokenSource();
        if (Report is not { } report) return;
        var (row, search, genre, format) = (SelectedRow, Search, IsLibrary ? Genre : null, IsLibrary ? Format : null);
        if (delay > TimeSpan.Zero) await Task.Delay(delay);
        if (mine.IsCancellationRequested) return;
        var source = row?.Items ?? report.Books;
        var (books, count) = await Task.Run(() =>
        {
            var query = new TextSearch.Query(search);
            List<StatBook> found = [.. source.Where(x => (genre is null or AllGenres || x.Genre == genre) && (format is null or AllFormats || x.Format == format) && x.Search.Matches(query))];
            return (found, StatRow.CountBooks(found));
        });
        if (mine.IsCancellationRequested) return;
        Books = books;
        ListTitle = row is null ? "모든 책" : $"{SelectedTable?.Name} › {row.Name}";
        ListCount = $"{count:N0}권{(count == books.Count ? "" : $" (파일 {books.Count:N0}개)")}";
        SelectedBook = selected is null ? null : books.FirstOrDefault(x => x.File.FullPath == selected);
    }

    public async Task ExportCsvAsync(string path)
    {
        if (Report is not { } report) return;
        try
        {
            await Task.Run(() =>
            {
                using var stream = File.Create(path);
                report.WriteCsv(stream);
            });
            Message = $"CSV로 저장했습니다. {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = $"CSV 파일을 저장하지 못했습니다. Excel에서 열려 있으면 닫고 다시 시도해 주세요. {e.Message}";
        }
    }

    // ── 표지와 열기 (R61) ──

    partial void OnSelectedBookChanged(StatBook? value) => _ = LoadCoverAsync(value);

    /// <param name="isTurned">보고 있는 표지를 돌렸는지 여부. 새 그림이 나올 때까지 지금 그림을 둔다.</param>
    private async Task LoadCoverAsync(StatBook? value, bool isTurned = false)
    {
        _coverLoad?.Cancel();
        if (!isTurned) Cover = null;
        if (value is null) return;
        var load = _coverLoad = new CancellationTokenSource();
        try
        {
            if (!isTurned) await Task.Delay(120, load.Token);
            // 정리한 뒤에 클라우드로 올라간 파일은 열면 내려받게 되므로 다시 확인한다.
            var isReadable = await Task.Run(() => new FileInfo(value.File.FullPath) is { Exists: true } file && !BookScanner.IsCloudOnly(file.Attributes), load.Token);
            var image = isReadable ? await CoverImage.LoadAsync(value.File, load.Token) : null;
            if (!load.IsCancellationRequested) Cover = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>누운 표지를 90도 돌린다(R109). 책 파일은 고치지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanTurnCover))]
    private async Task TurnCoverAsync()
    {
        if (SelectedBook is { } book && await CoverImage.TurnAsync(book.File) is { Length: > 0 } problem) Message = problem;
    }

    private bool CanTurnCover => Cover is not null;

    private bool CanOpen => SelectedBook is not null;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenFile() => Message = BookOpener.OpenFile(SelectedBook!.File.FullPath);

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenFolder() => Message = BookOpener.OpenFolder(SelectedBook!.File.FullPath);
}
