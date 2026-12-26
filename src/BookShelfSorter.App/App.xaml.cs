using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.App.Views;
using BookShelfSorter.Core.Storage;
using Wpf.Ui.Appearance;

namespace BookShelfSorter.App;

public partial class App : Application
{
    public const string ProductName = "Book Shelf Sorter";
    private string _dataDirectory = SettingsStore.DefaultDirectory;
    private SingleInstance? _instance;

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        var korean = CultureInfo.GetCultureInfo("ko-KR");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = korean;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(korean.IetfLanguageTag)));

        var index = Array.IndexOf(e.Args, "--data-dir");
        if (index >= 0 && index + 1 < e.Args.Length) _dataDirectory = Path.GetFullPath(e.Args[index + 1]);

        // 알림 영역에 숨어 있을 때 다시 실행하면, 하나 더 띄우지 않고 그 창을 보여준다.
        _instance = new SingleInstance(_dataDirectory);
        if (!_instance.IsFirst)
        {
            _instance.ShowFirst();
            Shutdown();
            return;
        }

        ApplicationThemeManager.ApplySystemTheme();
        ApplyPastel(ApplicationThemeManager.GetAppTheme());
        var window = new MainWindow { DataContext = new MainViewModel(new SettingsStore(_dataDirectory)) };
        MainWindow = window;
        SessionEnding += (_, _) => window.OnSessionEnding();
        window.Show();
        _instance.Listen(() => Dispatcher.InvokeAsync(window.ShowInFront));
    }

    /// <summary>파스텔 색을 테마에 맞춘다. 밝은 테마의 색은 App.xaml에 들어 있다.</summary>
    private void ApplyPastel(ApplicationTheme theme)
    {
        if (theme is ApplicationTheme.Light or ApplicationTheme.Unknown) return;
        var name = theme == ApplicationTheme.HighContrast ? "HighContrast" : "Dark";
        var colors = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/Pastel.{name}.xaml") };
        Resources.MergedDictionaries.Add(colors);
        // 라이브러리가 강조색을 앱에 직접 넣어 두므로, 고대비에서는 같은 자리에 다시 넣는다.
        if (theme == ApplicationTheme.HighContrast) foreach (var key in colors.Keys) Resources[key] = colors[key];
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var note = "";
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            var log = Path.Combine(_dataDirectory, "error.log");
            File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
            note = $"{Environment.NewLine}{Environment.NewLine}자세한 내용: {log}";
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { }
        MessageBox.Show($"예상하지 못한 오류가 발생했습니다.{Environment.NewLine}{e.Exception.Message}{note}", ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        if (MainWindow is { IsLoaded: true }) e.Handled = true;
    }
}
