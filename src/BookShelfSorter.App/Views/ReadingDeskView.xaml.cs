using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Reading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BookShelfSorter.App.Views;

/// <summary>독서대 탭(R98). 책은 WebView2 안에 그린다. 책 안의 스크립트와 외부 주소는 막는다(R103).</summary>
public partial class ReadingDeskView : UserControl
{
    private const string Host = "https://bookshelf.invalid/", Shell = Host + "app/";
    /// <summary>책의 글에서는 책 안의 자료만 쓰고 스크립트는 실행하지 않는다.</summary>
    private const string BookPolicy = "default-src 'none'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self' data:; media-src 'self' data:";
    private const string ShellPolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; frame-src 'self'; connect-src 'self'; img-src 'self' data:";
    /// <summary>주소를 찾지 못하게 해, 어떤 경우에도 인터넷에 연결되지 않게 한다.</summary>
    private const string Arguments = "--host-resolver-rules=\"MAP * ~NOTFOUND\" --disable-background-networking --disable-component-update --no-pings";

    private WebView2? _web;
    private TaskCompletionSource? _ready;

    public ReadingDeskView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not ReadingDeskViewModel model) return;
            model.Sent += Send;
            model.Shown += () => _web?.Focus(); // 바로 키보드로 넘길 수 있게 한다.
            model.PrepareScreen = PrepareAsync;
            model.IsWatching = () => IsVisible && Window.GetWindow(this) is { IsActive: true, WindowState: not WindowState.Minimized };
            model.PropertyChanged += (_, x) =>
            {
                if (x.PropertyName == nameof(ReadingDeskViewModel.Panel) && model.Panel == DeskPanel.Search) Dispatcher.BeginInvoke(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
                if (x.PropertyName == nameof(ReadingDeskViewModel.Panel) && model.Panel == DeskPanel.Headings && model.Headings.FirstOrDefault(y => y.IsCurrent) is { } row) HeadingList.ScrollIntoView(row);
            };
        };
    }

    private ReadingDeskViewModel Model => (ReadingDeskViewModel)DataContext;

    // ── 책 화면 ──

    private async Task<string?> PrepareAsync()
    {
        if (_web is not null) return null;
        var web = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Model.EngineFolder, AdditionalBrowserArguments = Arguments, IsInPrivateModeEnabled = true, Language = "ko-KR" },
            DefaultBackgroundColor = System.Drawing.Color.Transparent,
        };
        System.Windows.Automation.AutomationProperties.SetName(web, "책 화면");
        try
        {
            Screen.Child = web;
            // 보이지 않는 동안에는 창이 만들어지지 않아 준비가 끝나지 않는다.
            await web.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(30));
            var core = web.CoreWebView2;
            var settings = core.Settings;
            settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = settings.AreBrowserAcceleratorKeysEnabled = settings.IsZoomControlEnabled = settings.IsPinchZoomEnabled = false;
            settings.IsStatusBarEnabled = settings.IsGeneralAutofillEnabled = settings.IsPasswordAutosaveEnabled = settings.AreHostObjectsAllowed = settings.IsSwipeNavigationEnabled = false;
            settings.IsReputationCheckingRequired = false; // 연 주소를 Microsoft에 보내 확인하지 않는다. 책 안의 자료만 연다.
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnRequest;
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Shell, StringComparison.Ordinal);
            core.FrameNavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank" && !e.Uri.StartsWith(Host, StringComparison.Ordinal);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.ProcessFailed += OnFailed;
            core.WebMessageReceived += OnMessage;
            _ready = new TaskCompletionSource();
            core.Navigate(Shell + "reader.html");
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            _web = web;
            return null;
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or TimeoutException or System.Runtime.InteropServices.COMException or InvalidOperationException or IOException or DllNotFoundException)
        {
            Discard(web);
            return e is WebView2RuntimeNotFoundException ? "독서대에는 Microsoft Edge WebView2 런타임이 필요합니다. Microsoft 홈페이지에서 설치한 뒤 다시 열어 주세요." : $"책 화면을 준비하지 못했습니다. {e.Message}";
        }
    }

    private void Discard(WebView2 web)
    {
        Screen.Child = null;
        _web = null;
        web.Dispose();
    }

    private void OnFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
        Dispatcher.BeginInvoke(async () =>
        {
            if (_web is not { } web) return;
            Discard(web);
            await Model.OnScreenFailedAsync();
        });
    }

    /// <summary>모든 요청에 앱이 직접 답한다. 앱과 책의 자료가 아니면 주지 않는다.</summary>
    private async void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var core = (CoreWebView2)sender!;
        using var wait = e.GetDeferral();
        ReadResource? found = null;
        var isShell = false;
        if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var url))
        {
            var address = url.GetLeftPart(UriPartial.Path);
            isShell = address.StartsWith(Shell, StringComparison.Ordinal);
            var width = url.Query.StartsWith("?w=", StringComparison.Ordinal) && int.TryParse(url.Query.AsSpan(3), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var w) ? w : 1200;
            found = isShell ? ReadShell(address[Shell.Length..]) : await Model.GetAsync(address, width);
        }
        try
        {
            e.Response = found is null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(new MemoryStream(found.Data), 200, "OK", $"Content-Type: {found.Type}\nCache-Control: no-store\nContent-Security-Policy: {(isShell ? ShellPolicy : BookPolicy)}\nX-Content-Type-Options: nosniff");
        }
        catch (Exception x) when (x is InvalidOperationException or System.Runtime.InteropServices.COMException) { } // 그사이 화면이 없어졌다.
    }

    private static ReadResource? ReadShell(string name)
    {
        var type = name switch { "reader.html" => ReadResource.Html, "reader.js" => "text/javascript; charset=utf-8", "reader.css" => "text/css; charset=utf-8", _ => null };
        if (type is null) return null;
        using var stream = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Reader/{name}")).Stream;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return new ReadResource(buffer.ToArray(), type);
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Shell, StringComparison.Ordinal)) return;
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var root = message.RootElement.Clone();
        if (root.GetProperty("type").GetString() == "ready") _ready?.TrySetResult();
        else Model.Receive(root);
    }

    private void Send(object message)
    {
        _web?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    // ── 입력 ──

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!Model.IsOpen || e.OriginalSource is TextBox && e.Key != Key.Escape && e.Key != Key.F11 || e.OriginalSource is WebView2) return;
        var isControl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var key = e.Key switch
        {
            Key.F11 => "F11", Key.Escape => "Escape", Key.F when isControl => "Ctrl+f", Key.T when isControl => "Ctrl+t", Key.B or Key.D when isControl => "Ctrl+b",
            Key.H when isControl => "Ctrl+h", Key.P when isControl => "Ctrl+p", Key.Z when isControl => "Ctrl+z", Key.M when isControl => "Ctrl+m", Key.E when isControl => "Ctrl+e",
            Key.OemPlus or Key.Add => "+", Key.OemMinus or Key.Subtract => "-", Key.D0 when isControl => "Ctrl+0", _ => "",
        };
        if (key.Length > 0) e.Handled = Model.Press(key);
        else if (e.Key == Key.PageDown) (e.Handled, _) = (true, Run(Model.NextCommand));
        else if (e.Key == Key.PageUp) (e.Handled, _) = (true, Run(Model.PreviousCommand));

        static bool Run(ICommand command)
        {
            command.Execute(null);
            return true;
        }
    }

    private void OnSeek(object sender, MouseButtonEventArgs e) => Dispatcher.BeginInvoke(() => Model.Seek(Position.Value));

    private void OnSeekKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) Model.Seek(Position.Value);
    }

    /// <summary>고른 줄은 바로 풀어, 같은 줄을 다시 눌러도 그 자리로 가게 한다.</summary>
    private static T? Take<T>(object sender) where T : class
    {
        var list = (ListBox)sender;
        var row = list.SelectedItem as T;
        if (row is not null) list.Dispatcher.BeginInvoke(() => list.SelectedItem = null);
        return row;
    }

    private void OnHeading(object sender, SelectionChangedEventArgs e)
    {
        if (Take<HeadingRow>(sender) is { } row) Model.GoToHeadingCommand.Execute(row);
    }

    private void OnMark(object sender, SelectionChangedEventArgs e)
    {
        if (Take<MarkRow>(sender) is { } row) Model.GoToMarkCommand.Execute(row);
    }

    private void OnHit(object sender, SelectionChangedEventArgs e)
    {
        if (Take<HitRow>(sender) is { } row) Model.GoToHitCommand.Execute(row);
    }

    // ── 읽는 중과 이력 ──

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ReadingCard card) _ = card.ShowAsync(CancellationToken.None);
    }

    private void OnHistoryChosen(object sender, SelectionChangedEventArgs e) => Model.Chosen = [.. HistoryList.SelectedItems.OfType<ReadingCard>()];

    private void OnHistoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ReadingCard card) Model.ResumeCommand.Execute(card);
    }
}

/// <summary>0보다 크면 보인다.</summary>
public sealed class VisibleIfAny : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is > 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
