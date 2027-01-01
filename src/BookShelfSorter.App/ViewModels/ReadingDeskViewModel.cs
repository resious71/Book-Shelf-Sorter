using System.Collections.ObjectModel;
using System.Data.Common;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BookShelfSorter.Core.Reading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

public enum DeskPanel { None, Headings, Marks, Search, View }

/// <summary>독서대의 읽기 도구(R118). 켜 둔 동안 글을 끌면 바로 적용한다.</summary>
public enum DeskTool { None, Pen, Ink, Memo, Eraser }

/// <summary>형광펜이나 펜의 색 하나.</summary>
public sealed record PenColor(string Key, string Name, string Tone)
{
    public static IReadOnlyList<PenColor> Highlights { get; } = [new("yellow", "노랑", "#FFE066"), new("green", "초록", "#A5E3A0"), new("blue", "파랑", "#A3D2FF"), new("pink", "분홍", "#FFB8D1")];
    public static IReadOnlyList<PenColor> Inks { get; } =
        [new("black", "검정", "#222222"), new("red", "빨강", "#D92D20"), new("blue", "파랑", "#1D5FD1"), new("green", "초록", "#1E8E3E"), new("orange", "주황", "#E8750A"), new("purple", "보라", "#8A3FD1")];
}

/// <summary>독서대 탭(R98~R103). 책 파일은 읽기만 하고, 읽던 곳과 표시는 앱의 데이터 폴더에 저장한다.</summary>
public sealed partial class ReadingDeskViewModel : ObservableObject
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(10), Idle = TimeSpan.FromMinutes(5);
    private readonly MainViewModel main;
    private readonly ReadingStore _store;
    private readonly DispatcherTimer _clock = new() { Interval = Tick }, _saving = new() { Interval = TimeSpan.FromSeconds(0.8) };
    private BookContent? _content;
    private ReadingBook? _book;
    private (string Place, double Progress)? _unsaved;
    private DateTime _lastTick, _lastActive;
    private double _progress, _from;
    private int _session;

    public ReadingDeskViewModel(MainViewModel main, string dataDirectory)
    {
        this.main = main;
        _store = new ReadingStore(dataDirectory);
        EngineFolder = Path.Combine(dataDirectory, "WebView");
        Prefs = main.Settings.Reader;
        Stats = new ReadingStatsViewModel(main);
        Goal = new ReadingGoalViewModel(main);
        _clock.Tick += (_, _) => CountTime();
        _saving.Tick += (_, _) => SavePlace();
        string[] wanted = ["맑은 고딕", "바탕", "돋움", "굴림", "궁서", "나눔고딕", "나눔명조", "나눔바른고딕", "나눔스퀘어", "KoPubWorld바탕체 Light", "KoPubWorld돋움체 Light", "KoPub바탕체 Light", "KoPub돋움체 Light", "본고딕", "본명조", "Noto Sans KR", "Noto Serif KR", "리디바탕", "마루 부리", "Pretendard"];
        var installed = System.Windows.Media.Fonts.SystemFontFamilies.SelectMany(x => x.FamilyNames.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FontNames = [BookFont, .. wanted.Where(installed.Contains)];
    }

    /// <summary>화면 엔진이 쓰는 폴더. 사생활 보호 모드로 열어 책의 내용은 남지 않는다.</summary>
    public string EngineFolder { get; }

    // ── 읽는 중과 이력 (R101, R102) ──

    [ObservableProperty] public partial IReadOnlyList<ReadingCard> Reading { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ReadingCard> History { get; set; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial ReadingCard? Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ReadingDayRow> Days { get; set; } = [];
    public IReadOnlyList<ReadingCard> Chosen { get; set; } = [];
    /// <summary>독서 통계(R108).</summary>
    public ReadingStatsViewModel Stats { get; }
    /// <summary>독서 목표(R113).</summary>
    public ReadingGoalViewModel Goal { get; }

    public void OnShown()
    {
        if (!IsOpen) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var (log, cards) = await Task.Run(() => _store.Log() is var x ? (x, (IReadOnlyList<ReadingCard>)[.. x.Books.Select(y => new ReadingCard(y))]) : default);
            var time = new TimeSpan(log.Days.SelectMany(x => x).Where(x => x.Day >= month).Sum(x => x.Time.Ticks));
            var selected = Selected?.Book.Id;
            History = cards;
            Reading = [.. cards.Where(x => x.Book.IsReading)];
            Selected = cards.FirstOrDefault(x => x.Book.Id == selected);
            Stats.Show(log);
            Goal.Show(log);
            var finished = cards.Count(x => x.Finished is { } day && day >= month);
            Summary = cards.Count == 0 ? "" : $"읽는 중 {Reading.Count:N0}권 · 다 읽은 책 {cards.Count(x => x.Finished is not null):N0}권 · 이번 달에 {(time > TimeSpan.Zero ? ReadingCard.FormatTime(time) : "0분")} 읽고 {finished:N0}권을 끝냈습니다";
        }
        catch (Exception e) when (IsStoreError(e)) { Message = $"독서 기록을 읽지 못했습니다. {e.Message}"; }
    }

    private static bool IsStoreError(Exception e) => e is DbException or IOException or UnauthorizedAccessException;

    async partial void OnSelectedChanged(ReadingCard? value)
    {
        Days = [];
        if (value is null) return;
        _ = value.ShowAsync(main.Closing);
        try
        {
            var days = await Task.Run(() => _store.Days(value.Book.Id));
            if (Selected == value) Days = [.. days.Select(x => new ReadingDayRow(x.Day.ToString(x.Day.Year == DateTime.Today.Year ? "MM-dd (ddd)" : "yyyy-MM-dd"), ReadingCard.FormatTime(x.Time), $"{x.From * 100:0}% → {x.To * 100:0}%"))];
        }
        catch (Exception e) when (IsStoreError(e)) { Message = $"독서 기록을 읽지 못했습니다. {e.Message}"; }
    }

    private async Task ChangeAsync(Action change)
    {
        try
        {
            await Task.Run(change);
            Message = "";
        }
        catch (Exception e) when (IsStoreError(e)) { Message = $"독서 기록을 저장하지 못했습니다. {e.Message}"; }
        await LoadAsync();
    }

    [RelayCommand]
    private Task ResumeAsync(ReadingCard? card) => (card ?? Selected) is { } x ? OpenAsync(x.Book.Path, x.Title, x.Authors) : Task.CompletedTask;

    [RelayCommand]
    private async Task RestartAsync(ReadingCard? card)
    {
        if ((card ?? Selected) is not { Exists: true } x) return;
        await ChangeAsync(() => _store.Restart(x.Book.Id));
        await OpenAsync(x.Book.Path, x.Title, x.Authors);
    }

    /// <summary>다 읽은 책과 읽는 중인 책을 서로 바꾼다.</summary>
    [RelayCommand]
    private Task ToggleFinishedAsync(ReadingCard? card) => (card ?? Selected) is { } x ? ChangeAsync(() => _store.SetFinished(x.Book.Id, x.Book.IsReading)) : Task.CompletedTask;

    [RelayCommand]
    private async Task ForgetAsync(ReadingCard? card)
    {
        IReadOnlyList<ReadingCard> cards = card is not null ? [card] : Chosen.Count > 0 ? Chosen : Selected is { } one ? [one] : [];
        if (cards.Count == 0) return;
        var names = string.Join(Environment.NewLine, cards.Take(5).Select(x => $"· {x.Title}")) + (cards.Count > 5 ? $"{Environment.NewLine}외 {cards.Count - 5:N0}권" : "");
        if (!await main.Confirm($"책 {cards.Count:N0}권의 독서 기록을 지울까요?", $"{names}{Environment.NewLine}{Environment.NewLine}읽던 곳, 책갈피, 형광펜, 메모, 읽은 시간이 모두 지워지고 되살릴 수 없습니다. 책 파일은 그대로 둡니다.", "기록 지우기", "취소")) return;
        await ChangeAsync(() => _store.Remove(cards.Select(x => x.Book.Id)));
    }

    // ── 책 펼치기 (R98) ──

    /// <summary>화면에 보낼 것. 화면이 준비되면 받는다.</summary>
    public event Action<object>? Sent;
    /// <summary>책을 펼친 뒤에 부른다.</summary>
    public event Action? Shown;
    /// <summary>책 화면을 준비한다. 할 수 없으면 이유를 돌려준다.</summary>
    public Func<Task<string?>>? PrepareScreen { get; set; }
    /// <summary>사용자가 독서대를 보고 있는지 알려 준다.</summary>
    public Func<bool> IsWatching { get; set; } = () => false;

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial bool IsFlow { get; set; }
    [ObservableProperty] public partial bool IsFullScreen { get; set; }
    /// <summary>읽는 중에 잠깐 알리는 말.</summary>
    private string Notice { set => Send(new { type = "notice", text = value }); }
    public string BaseAddress => $"https://bookshelf.invalid/b{_session}/";

    /// <summary>독서대 탭으로 옮겨 책을 읽던 곳에서 연다.</summary>
    public async Task OpenAsync(string path, string title, string authors)
    {
        if (IsLoading) return;
        main.SelectedTab = MainViewModel.DeskTab;
        await CloseBookAsync(reload: false);
        Message = "";
        if (!File.Exists(path))
        {
            Message = $"파일을 찾을 수 없습니다. {path}";
            await LoadAsync();
            return;
        }
        IsLoading = true;
        BookContent? content = null;
        try
        {
            content = await BookContent.OpenAsync(path, main.Closing);
            Title = title;
            IsOpen = true; // 화면은 보여야 준비된다.
            if (await (PrepareScreen?.Invoke() ?? Task.FromResult<string?>("책 화면이 없습니다.")) is { } problem) throw new UnreadableBookException(problem);
            var book = await Task.Run(() => _store.Open(path, title, authors));
            var (marks, inks) = await Task.Run(() => (_store.Marks(book.Id), _store.Inks(book.Id)));
            _content = content;
            _book = book;
            _session++;
            _progress = _from = book.Progress;
            _lastActive = _lastTick = DateTime.UtcNow;
            IsFlow = content.Kind == ReadKind.Flow;
            IsRightToLeft = book.IsRightToLeft ?? content.IsRightToLeft;
            Zoom = 1;
            PlaceText = "";
            Percent = _progress * 100;
            Panel = DeskPanel.None;
            Tool = DeskTool.None;
            Headings = [];
            (Hits, SearchText, SearchState) = ([], "", "");
            (BackCount, IsSpeaking, IsBookmarked) = (0, false, false);
            _here = [];
            _titles = [];
            (_marks, _inks) = (marks, inks);
            _lastInk = inks.Select(x => x.Id).DefaultIfEmpty().Max();
            ShowMarks();
            Send(new
            {
                type = "open", prefs = PrefsForScreen, marks = MarksForScreen, inks = InksForScreen, place = book.Place.Length > 0 ? JsonSerializer.Deserialize<JsonElement?>(book.Place) : null,
                book = new { @base = BaseAddress, kind = content.Kind.ToString(), rtl = IsRightToLeft, chapters = content.Chapters.Select(x => new { path = x.Path, weight = x.Weight }) },
            });
            Shown?.Invoke();
            _clock.Start();
            _ = LoadHeadingsAsync(content, _session);
        }
        catch (Exception e) when (e is UnreadableBookException || IsStoreError(e))
        {
            if (_content != content) content?.Dispose();
            IsOpen = _content is not null;
            Message = e is UnreadableBookException ? $"{e.Message} [기본 프로그램]으로는 열릴 수도 있습니다." : $"책을 열지 못했습니다. {e.Message}";
            _failed = path;
            OnPropertyChanged(nameof(CanOpenOutside));
            await LoadAsync();
        }
        catch (OperationCanceledException) { }
        finally { IsLoading = false; }
    }

    private string? _failed;
    /// <summary>독서대에서 열지 못한 책이 있는지 여부.</summary>
    public bool CanOpenOutside => _failed is not null && Message.Length > 0;
    partial void OnMessageChanged(string value)
    {
        if (value.Length == 0) _failed = null;
        OnPropertyChanged(nameof(CanOpenOutside));
    }

    [RelayCommand]
    private void OpenOutside()
    {
        if ((_book?.Path ?? _failed) is not { } path) return;
        var problem = BookOpener.OpenFile(path);
        if (IsOpen) Notice = problem; else Message = problem;
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (_book is not null) Notice = BookOpener.OpenFolder(_book.Path);
        else if (Selected is { } card) Message = BookOpener.OpenFolder(card.Book.Path);
    }

    [RelayCommand]
    private Task CloseAsync() => CloseBookAsync(reload: true);

    private async Task CloseBookAsync(bool reload)
    {
        if (_content is null) return;
        CountTime();
        SavePlace();
        _clock.Stop();
        Send(new { type = "close" });
        _content.Dispose();
        (_content, _book) = (null, null);
        _session++;
        IsFullScreen = IsOpen = false;
        if (reload) await LoadAsync();
    }

    /// <summary>앱을 닫기 전에 읽던 곳을 저장한다.</summary>
    public void OnClosing()
    {
        CountTime();
        SavePlace();
    }

    /// <summary>화면 엔진이 멈췄을 때.</summary>
    public async Task OnScreenFailedAsync()
    {
        await CloseBookAsync(reload: true);
        Message = "책 화면이 멈춰 책을 덮었습니다. 읽던 곳은 저장되어 있으니 다시 열어 주세요.";
    }

    /// <summary>화면이 달라는 책 안의 자료. 지난 책의 주소이면 주지 않는다.</summary>
    public async Task<ReadResource?> GetAsync(string address, int width)
    {
        if (_content is not { } content || !address.StartsWith(BaseAddress, StringComparison.Ordinal)) return null;
        try { return await content.GetAsync(Uri.UnescapeDataString(address[BaseAddress.Length..]), width, main.Closing); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; } // 한 장이 깨졌거나 그사이 책을 덮었다.
    }

    private void Send(object message) => Sent?.Invoke(message);

    // ── 읽던 곳과 읽은 시간 ──

    [ObservableProperty] public partial string PlaceText { get; set; } = "";
    /// <summary>진행 막대(%). 사용자가 움직이면 그 자리로 간다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PercentText))] public partial double Percent { get; set; }
    public string PercentText => $"{Percent:0.#}%";
    [ObservableProperty] public partial int BackCount { get; set; }

    public void Seek(double percent) => Send(new { type = "seek", ratio = Math.Clamp(percent / 100, 0, 1) });

    private void SavePlace()
    {
        _saving.Stop();
        if (_book is not { } book || _unsaved is not { } place) return;
        _unsaved = null;
        Store(() => _store.SavePlace(book.Id, place.Place, place.Progress, false));
    }

    private void Store(Action change)
    {
        try { change(); }
        catch (Exception e) when (IsStoreError(e)) { Notice = $"독서 기록을 저장하지 못했습니다. {e.Message}"; }
    }

    /// <summary>보고 있고 최근에 움직임이 있을 때만 읽은 시간으로 센다(R102).</summary>
    private void CountTime()
    {
        var now = DateTime.UtcNow;
        var passed = now - _lastTick;
        _lastTick = now;
        if (_book is not { } book || !IsWatching() || now - _lastActive > Idle) return;
        // PC가 잠들었다 깨면 간격이 길어진다.
        if (passed > Tick * 2) passed = Tick;
        if (passed.TotalSeconds < 1) return;
        var (from, to) = (_from, _progress);
        _from = _progress;
        Store(() => _store.AddTime(book.Id, passed, from, to, DateTime.Now));
    }

    // ── 화면에서 온 소식 ──

    private long[] _here = [];
    private string _snippet = "";
    private JsonElement _place;
    private double _pageFrom;

    public void Receive(JsonElement message)
    {
        if (_book is not { } book) return;
        string Text(string name) => message.TryGetProperty(name, out var x) ? x.GetString() ?? "" : "";
        double Number(string name) => message.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0;
        switch (Text("type"))
        {
            case "place":
                _lastActive = DateTime.UtcNow;
                _progress = Number("progress");
                _pageFrom = Number("from");
                _place = message;
                Percent = _progress * 100;
                PlaceText = Text("text");
                _snippet = Text("snippet");
                _here = [.. message.GetProperty("bookmarks").EnumerateArray().Select(x => x.GetInt64())];
                IsBookmarked = _here.Length > 0;
                var heading = (int)Number("heading");
                for (var i = 0; i < Headings.Count; i++) Headings[i].IsCurrent = i == heading;
                CurrentHeading = heading >= 0 && heading < Headings.Count ? Headings[heading].Title : "";
                _unsaved = (JsonSerializer.Serialize(new { c = (int)Number("c"), o = (int)Number("o"), f = Number("f") }), _progress);
                if (message.GetProperty("isEnd").GetBoolean())
                {
                    var place = _unsaved.Value;
                    _unsaved = null;
                    Store(() => _store.SavePlace(book.Id, place.Place, 1, true));
                    if (book.IsReading) Notice = "끝까지 읽었습니다. 다 읽은 책으로 옮겼습니다.";
                    _book = book with { IsReading = false };
                }
                else
                {
                    _saving.Stop();
                    _saving.Start();
                }
                break;
            case "active": _lastActive = DateTime.UtcNow; break;
            case "backs": BackCount = (int)Number("count"); break;
            case "edge": Notice = message.GetProperty("end").GetBoolean() ? "책의 마지막 쪽입니다." : "책의 첫 쪽입니다."; break;
            case "middle":
                if (IsFullScreen) IsBarHidden = !IsBarHidden;
                break;
            case "copy": Copy(Text("text")); break;
            case "mark":
                AddMark(new ReadingMark(0, MarkKind.Highlight, (int)Number("c"), (int)Number("s"), (int)Number("e"), Number("progress"), Text("text"), Text("memo"), Text("color"), default));
                break;
            case "change":
                Store(() => _store.ChangeMark((long)Number("id"), Text("color"), Text("memo")));
                ReloadMarks();
                break;
            case "unmark":
                Store(() => _store.RemoveMark((long)Number("id")));
                ReloadMarks();
                break;
            case "ink":
                Store(() => _store.AddInk(book.Id, new ReadingInk(0, (int)Number("c"), (int)Number("s"), Number("progress"), Text("text"), Text("color"), Text("path"), default)));
                ReloadInks();
                break;
            case "unink": RemoveInks([.. message.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64())]); break;
            case "hits": AddHits(message); break;
            case "voices":
                VoiceNames = [AutoVoice, .. message.GetProperty("names").EnumerateArray().Select(x => x.GetString()!)];
                OnPropertyChanged(nameof(Voice));
                break;
            case "speech":
                IsSpeaking = Text("state") == "on";
                if (Text("state") == "none") Notice = "이 PC에 설치된 음성이 없습니다. Windows 설정의 [시간 및 언어 > 음성]에서 한국어 음성을 추가해 주세요.";
                break;
            case "link": _ = FollowLinkAsync(Text("url")); break;
            case "key": Press(Text("key")); break;
            case "error": Notice = "이 쪽을 보여주지 못했습니다."; break;
        }
    }

    private void Copy(string text)
    {
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            Notice = "고른 글을 복사했습니다.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { Notice = "다른 프로그램이 클립보드를 쓰고 있어 복사하지 못했습니다."; }
    }

    private async Task FollowLinkAsync(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return;
        if (await main.Confirm("인터넷 주소를 열까요?", $"책에 적힌 주소를 기본 브라우저로 엽니다.{Environment.NewLine}{Environment.NewLine}{url.AbsoluteUri}", "브라우저로 열기", "취소"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>단축키. 책 화면에 있을 때와 단추에 있을 때 모두 여기로 온다.</summary>
    public bool Press(string key)
    {
        switch (key.ToLowerInvariant())
        {
            case "f11": IsFullScreen = !IsFullScreen; break;
            case "escape":
                if (IsSpeaking) SpeakCommand.Execute(null);
                else if (Tool != DeskTool.None) Tool = DeskTool.None;
                else if (IsFullScreen) IsFullScreen = false;
                else if (Panel != DeskPanel.None) Panel = DeskPanel.None;
                else return false;
                break;
            case "ctrl+f": Panel = DeskPanel.Search; break;
            case "ctrl+t": ShowPanelCommand.Execute(DeskPanel.Headings); break;
            case "ctrl+b" or "ctrl+d": ToggleBookmarkCommand.Execute(null); break;
            case "ctrl+h": UseToolCommand.Execute(DeskTool.Pen); break;
            case "ctrl+p": UseToolCommand.Execute(DeskTool.Ink); break;
            case "ctrl+z": UndoInk(); break;
            case "ctrl+m": UseToolCommand.Execute(DeskTool.Memo); break;
            case "ctrl+e": UseToolCommand.Execute(DeskTool.Eraser); break;
            case "+" or "=" or "ctrl++" or "ctrl+=": EnlargeCommand.Execute(null); break;
            case "-" or "ctrl+-": ShrinkCommand.Execute(null); break;
            case "ctrl+0": ResetSizeCommand.Execute(null); break;
            default: return false;
        }
        return true;
    }

    // ── 넘기기와 옆 판 ──

    [ObservableProperty] public partial DeskPanel Panel { get; set; }
    /// <summary>전체 화면에서 위아래 막대를 숨겼는지 여부.</summary>
    [ObservableProperty] public partial bool IsBarHidden { get; set; }
    partial void OnIsFullScreenChanged(bool value)
    {
        IsBarHidden = value;
        if (value) Notice = "Esc나 F11을 누르면 전체 화면을 끝냅니다. 화면 가운데를 누르면 막대가 나옵니다.";
    }

    [RelayCommand] private void Next() => Send(new { type = "next" });
    [RelayCommand] private void Previous() => Send(new { type = "previous" });
    [RelayCommand] private void Back() => Send(new { type = "back" });
    [RelayCommand] private void ToggleFullScreen() => IsFullScreen = !IsFullScreen;
    [RelayCommand] private void ShowPanel(DeskPanel panel) => Panel = Panel == panel ? DeskPanel.None : panel;

    [ObservableProperty] public partial IReadOnlyList<HeadingRow> Headings { get; set; } = [];
    [ObservableProperty] public partial string CurrentHeading { get; set; } = "";
    [ObservableProperty] public partial string HeadingsText { get; set; } = "";

    private async Task LoadHeadingsAsync(BookContent content, int session)
    {
        HeadingsText = "목차를 읽는 중";
        IReadOnlyList<ReadHeading> headings;
        try { headings = await content.GetHeadingsAsync(main.Closing); }
        catch (Exception e) when (e is not OutOfMemoryException) { headings = []; }
        if (session != _session) return;
        var chapters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < content.Chapters.Count; i++) chapters.TryAdd(content.Chapters[i].Path, i);
        int ChapterOf(ReadHeading x) => chapters.GetValueOrDefault(x.Path, -1);
        Headings = [.. headings.Select((x, i) => new HeadingRow(i, x, ChapterOf(x) >= 0))];
        _titles = [.. headings.Select(x => (x.Title, ChapterOf(x))).Where(x => x.Item2 >= 0)];
        HeadingsText = headings.Count == 0 ? "이 책에는 목차가 없습니다." : "";
        ShowMarks();
        Send(new { type = "headings", items = headings.Select(x => new { title = x.Title, c = ChapterOf(x), fragment = x.Fragment }) });
    }

    [RelayCommand]
    private void GoToHeading(HeadingRow? row)
    {
        if (row is { CanOpen: true }) Send(new { type = "heading", index = row.Index });
    }

    // ── 책갈피와 형광펜 ──

    [ObservableProperty] public partial IReadOnlyList<MarkRow> Marks { get; set; } = [];
    [ObservableProperty] public partial bool IsBookmarked { get; set; }

    private object MarksForScreen => _marks.Select(x => new { id = x.Id, kind = x.Kind.ToString(), c = x.Chapter, s = x.First, e = x.Last, color = x.Color, memo = x.Memo });
    private object InksForScreen => _inks.Select(x => new { id = x.Id, c = x.Chapter, s = x.First, color = x.Color, path = x.Path });

    private IReadOnlyList<ReadingMark> _marks = [];
    private IReadOnlyList<ReadingInk> _inks = [];
    /// <summary>책을 열었을 때 있던 마지막 획. 이보다 나중에 그은 획만 되돌린다.</summary>
    private long _lastInk;

    /// <summary>가까이 쓴 획은 같은 글자에 붙어 있으므로 한 줄로 묶는다.</summary>
    private void ShowMarks() => Marks = [.. _marks.Select(x => new MarkRow(x, HeadingAt(x.Chapter), []))
        .Concat(_inks.GroupBy(x => (x.Chapter, x.First)).Select(x => MarkRow.Of([.. x], HeadingAt(x.Key.Chapter))))
        .OrderBy(x => x.Mark.Chapter).ThenBy(x => x.Mark.First)];

    /// <summary>목차의 제목과 그 제목이 있는 장.</summary>
    private List<(string Title, int Chapter)> _titles = [];
    private string HeadingAt(int chapter) => _titles.FirstOrDefault(x => x.Chapter == chapter).Title ?? _titles.LastOrDefault(x => x.Chapter < chapter).Title ?? "";

    private void AddMark(ReadingMark mark)
    {
        if (_book is not { } book) return;
        Store(() => _store.AddMark(book.Id, mark));
        ReloadMarks();
    }

    private void ReloadMarks()
    {
        if (_book is not { } book) return;
        Store(() => _marks = _store.Marks(book.Id));
        ShowMarks();
        Send(new { type = "marks", items = MarksForScreen });
    }

    private void ReloadInks()
    {
        if (_book is not { } book) return;
        Store(() => _inks = _store.Inks(book.Id));
        ShowMarks();
        Send(new { type = "inks", items = InksForScreen });
    }

    private void RemoveInks(IReadOnlyList<long> ids)
    {
        Store(() => _store.RemoveInks(ids));
        ReloadInks();
    }

    /// <summary>이번에 책을 열고 나서 그은 마지막 획을 지운다.</summary>
    private void UndoInk()
    {
        if (_inks.MaxBy(x => x.Id) is { } last && last.Id > _lastInk) RemoveInks([last.Id]);
    }

    [RelayCommand]
    private void ToggleBookmark()
    {
        if (_book is null || _place.ValueKind != JsonValueKind.Object) return;
        if (_here.Length == 0) AddMark(new ReadingMark(0, MarkKind.Bookmark, _place.GetProperty("c").GetInt32(), _place.GetProperty("o").GetInt32(), 0, _pageFrom, _snippet, "", "", default));
        else
        {
            foreach (var id in _here) Store(() => _store.RemoveMark(id));
            ReloadMarks();
        }
    }

    // ── 읽기 도구 (R118) ──

    [ObservableProperty] public partial DeskTool Tool { get; set; }
    partial void OnToolChanged(DeskTool value) => SendTool();

    /// <summary>같은 도구를 다시 누르면 끈다.</summary>
    [RelayCommand] private void UseTool(DeskTool tool) => Tool = Tool == tool ? DeskTool.None : tool;

    public IReadOnlyList<PenColor> PenColors => PenColor.Highlights;
    public IReadOnlyList<PenColor> InkColors => PenColor.Inks;
    public PenColor PenColor
    {
        get => PenColors.FirstOrDefault(x => x.Key == Prefs.PenColor) ?? PenColors[0];
        set
        {
            if (value is null || value.Key == Prefs.PenColor) return;
            Prefs = Prefs with { PenColor = value.Key };
            main.SaveSettings(main.Settings with { Reader = Prefs });
            OnPropertyChanged();
            SendTool();
        }
    }

    /// <summary>펜의 색(R119).</summary>
    public PenColor InkColor
    {
        get => InkColors.FirstOrDefault(x => x.Key == Prefs.InkColor) ?? InkColors[0];
        set
        {
            if (value is null || value.Key == Prefs.InkColor) return;
            Prefs = Prefs with { InkColor = value.Key };
            main.SaveSettings(main.Settings with { Reader = Prefs });
            OnPropertyChanged();
            SendTool();
        }
    }

    private void SendTool() => Send(new { type = "tool", name = Tool.ToString(), color = PenColor.Key, ink = InkColor.Key });

    [RelayCommand]
    private void GoToMark(MarkRow? row)
    {
        if (row is not null) Send(new { type = "show", c = row.Mark.Chapter, s = row.Mark.First, e = row.Mark.Last, isHit = false, ink = row.Inks.Select(x => x.Id).FirstOrDefault() });
    }

    [RelayCommand]
    private void RemoveMark(MarkRow? row)
    {
        if (row is null) return;
        if (row.IsInk)
        {
            RemoveInks([.. row.Inks.Select(x => x.Id)]);
            return;
        }
        Store(() => _store.RemoveMark(row.Mark.Id));
        ReloadMarks();
    }

    // ── 찾기 ──

    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string SearchState { get; set; } = "";
    [ObservableProperty] public partial ObservableCollection<HitRow> Hits { get; set; } = [];

    [RelayCommand]
    private void Search()
    {
        Hits = [];
        SearchState = SearchText.Trim().Length > 0 ? "찾는 중" : "";
        Send(new { type = "search", words = SearchText.Trim() });
    }

    private void AddHits(JsonElement message)
    {
        if (message.GetProperty("words").GetString() != SearchText.Trim() && SearchState.Length == 0) return;
        foreach (var x in message.GetProperty("items").EnumerateArray())
        {
            string Text(string name) => x.GetProperty(name).GetString() ?? "";
            var title = Text("title");
            Hits.Add(new HitRow(x.GetProperty("c").GetInt32(), x.GetProperty("s").GetInt32(), x.GetProperty("e").GetInt32(), Text("before"), Text("text"), Text("after"),
                $"{x.GetProperty("progress").GetDouble() * 100:0}%{(title.Length > 0 ? $" · {title}" : "")}"));
        }
        var done = message.GetProperty("done").GetDouble();
        SearchState = done < 1 ? $"찾는 중 {done * 100:0}%  {Hits.Count:N0}곳" : Hits.Count == 0 ? "찾은 곳이 없습니다."
            : message.TryGetProperty("isLimited", out var limited) && limited.GetBoolean() ? $"앞에서부터 {Hits.Count:N0}곳만 보여줍니다." : $"{Hits.Count:N0}곳을 찾았습니다.";
    }

    [RelayCommand]
    private void GoToHit(HitRow? row)
    {
        if (row is not null) Send(new { type = "show", c = row.Chapter, s = row.First, e = row.Last, isHit = true });
    }

    // ── 소리 내어 읽기 ──

    [ObservableProperty] public partial bool IsSpeaking { get; set; }
    [RelayCommand] private void Speak() => Send(new { type = IsSpeaking ? "silence" : "speak" });

    // ── 보기 설정 (R99) ──

    public const string BookFont = "책에 정해진 글꼴", AutoVoice = "한국어 음성 자동";
    private const double MinZoom = 0.5, MaxZoom = 5;

    public ReaderSettings Prefs { get; private set; }
    private object PrefsForScreen => new
    {
        theme = Prefs.Theme.ToString(), font = Prefs.Font, fontSize = Prefs.FontSize, lineHeight = Prefs.LineHeight, margin = Prefs.Margin, layout = Prefs.Layout.ToString(),
        fitWidth = Prefs.FitWidth, turn = Prefs.TurnPages && SystemParameters.ClientAreaAnimation, voice = Prefs.Voice, voiceRate = Prefs.VoiceRate,
    };

    private void Change(ReaderSettings prefs)
    {
        if (prefs == Prefs) return;
        Prefs = prefs;
        main.SaveSettings(main.Settings with { Reader = prefs });
        OnPropertyChanged("");
        Send(new { type = "prefs", prefs = PrefsForScreen });
    }

    public IReadOnlyList<string> FontNames { get; }
    public string Font { get => FontNames.Contains(Prefs.Font) ? Prefs.Font : BookFont; set { if (value is not null) Change(Prefs with { Font = value == BookFont ? "" : value }); } }
    public string FontSizeText => $"{Prefs.FontSize}%";
    public IReadOnlyList<Choice<double>> LineHeights { get; } = [new("책에 정해진 간격", 0), new("좁게", 1.4), new("보통", 1.7), new("넓게", 2), new("아주 넓게", 2.4)];
    public double LineHeight { get => Prefs.LineHeight; set => Change(Prefs with { LineHeight = value }); }
    public IReadOnlyList<Choice<int>> Margins { get; } = [new("좁게", 0), new("보통", 1), new("넓게", 2)];
    public int Margin { get => Prefs.Margin; set => Change(Prefs with { Margin = value }); }
    public IReadOnlyList<Choice<ReaderTheme>> Themes { get; } = [new("밝게", ReaderTheme.Light), new("세피아", ReaderTheme.Sepia), new("어둡게", ReaderTheme.Dark)];
    public ReaderTheme Theme { get => Prefs.Theme; set => Change(Prefs with { Theme = value }); }
    public IReadOnlyList<Choice<ReaderLayout>> Layouts { get; } = [new("자동 (화면이 넓으면 두 쪽)", ReaderLayout.Auto), new("한 쪽", ReaderLayout.One), new("두 쪽", ReaderLayout.Two), new("스크롤", ReaderLayout.Scroll)];
    public ReaderLayout Layout { get => Prefs.Layout; set => Change(Prefs with { Layout = value }); }
    public IReadOnlyList<Choice<bool>> Fits { get; } = [new("쪽 전체 보기", false), new("너비 맞춤", true)];
    public bool FitWidth { get => Prefs.FitWidth; set => Change(Prefs with { FitWidth = value }); }
    public bool TurnPages { get => Prefs.TurnPages; set => Change(Prefs with { TurnPages = value }); }
    [ObservableProperty] public partial IReadOnlyList<string> VoiceNames { get; set; } = [AutoVoice];
    public string Voice { get => VoiceNames.Contains(Prefs.Voice) ? Prefs.Voice : AutoVoice; set { if (value is not null) Change(Prefs with { Voice = value == AutoVoice ? "" : value }); } }
    public IReadOnlyList<Choice<double>> Rates { get; } = [new("느리게", 0.8), new("보통", 1), new("빠르게", 1.3), new("아주 빠르게", 1.7)];
    public double VoiceRate { get => Prefs.VoiceRate; set => Change(Prefs with { VoiceRate = value }); }

    /// <summary>넘기는 방향은 책마다 따로 기억한다.</summary>
    [ObservableProperty] public partial bool IsRightToLeft { get; set; }
    [RelayCommand]
    private void ToggleDirection()
    {
        if (_book is not { } book) return;
        var isRightToLeft = IsRightToLeft;
        Store(() => _store.SetDirection(book.Id, isRightToLeft));
        Send(new { type = "direction", rtl = isRightToLeft });
    }

    /// <summary>쪽이 정해진 책의 확대. 1이면 고른 맞춤 그대로다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ZoomText))] public partial double Zoom { get; set; } = 1;
    public string ZoomText => $"{Zoom * 100:0}%";
    partial void OnZoomChanged(double value)
    {
        if (IsOpen) Send(new { type = "zoom", value });
    }

    [RelayCommand] private void Enlarge() => Resize(1);
    [RelayCommand] private void Shrink() => Resize(-1);
    [RelayCommand]
    private void ResetSize()
    {
        if (IsFlow) Change(Prefs with { FontSize = 100 }); else Zoom = 1;
    }

    private void Resize(int direction)
    {
        if (IsFlow) Change(Prefs with { FontSize = Math.Clamp(Prefs.FontSize + direction * 10, ReaderSettings.MinFont, ReaderSettings.MaxFont) });
        else Zoom = Math.Round(Math.Clamp(Zoom + direction * 0.25, MinZoom, MaxZoom), 2);
    }
}

public sealed record Choice<T>(string Name, T Value)
{
    public override string ToString() => Name;
}
