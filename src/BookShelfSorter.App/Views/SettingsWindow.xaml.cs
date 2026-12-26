using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Storage;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

public partial class SettingsWindow : FluentWindow
{
    private readonly MainViewModel _main;
    private readonly OnlineAccess _online;
    private readonly AiAccess _ai;
    private bool _hasConsent;
    private bool _hasAiConsent;
    private bool _isAsking;
    private bool _isRestored;

    public SettingsWindow(MainViewModel main, bool showGenres = false)
    {
        _main = main;
        var (settings, online, ai) = (main.Settings with { Source = main.Source.Trim() }, main.Online, main.Ai);
        _ai = ai;
        _online = online;
        InitializeComponent();
        DataContext = Model = new SettingsViewModel(settings, online, ai);
        GenreTab.IsSelected = showGenres;
        _hasConsent = settings.UseOnline;
        _hasAiConsent = settings.UseAi;
        Model.PropertyChanged += OnModelChanged;
        Closed += (_, _) =>
        {
            foreach (var row in Model.Providers) row.CheckCommand.Cancel();
            Model.AiKey.CheckCommand.Cancel();
        };
    }

    public SettingsViewModel Model { get; }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var folder = FolderBar.Browse("제외할 폴더 선택", Model.Result.Source);
        if (folder is not null && !Model.ExcludedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) Model.ExcludedFolders.Add(folder);
    }

    private void OnRemoveFolder(object sender, RoutedEventArgs e)
    {
        foreach (var folder in Excluded.SelectedItems.Cast<string>().ToList()) Model.ExcludedFolders.Remove(folder);
    }

    /// <summary>켜기 전에 외부로 보내는 정보를 안내하고 동의를 받는다(R9). 접근성 도구로 켜도 묻도록 클릭이 아니라 값의 변화를 본다.</summary>
    private async void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.UseOnline) && Model.UseOnline && !_hasConsent)
            await AskAsync(x => Model.UseOnline = x, x => _hasConsent = x, OnlineAccess.ConsentTitle, OnlineAccess.ConsentText);
        else if (e.PropertyName == nameof(SettingsViewModel.UseAi) && Model.UseAi && !_hasAiConsent)
            await AskAsync(x => Model.UseAi = x, x => _hasAiConsent = x, AiAccess.ConsentTitle, AiAccess.ConsentText);
    }

    private async Task AskAsync(Action<bool> turn, Action<bool> agree, string title, string text)
    {
        await System.Windows.Threading.Dispatcher.Yield(); // 스위치가 켜지는 처리를 마친 뒤에 되돌린다.
        turn(false);
        if (_isAsking) return;
        _isAsking = true;
        var agreed = await ConfirmBox.ShowAsync(this, title, text, "동의하고 사용");
        _isAsking = false;
        agree(agreed);
        turn(agreed);
    }

    private void OnKeySite(object sender, RoutedEventArgs e) => Open(((ProviderRow)((FrameworkElement)sender).DataContext).Info.KeyUrl);
    private void OnAiKeySite(object sender, RoutedEventArgs e) => Open(AiAccess.KeyUrl);
    private static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

    private async void OnSaveBackup(object sender, RoutedEventArgs e)
    {
        if (Model.IsBackingUp) return;
        var dialog = new SaveFileDialog { Title = "백업 저장", Filter = "백업 파일|*.json", DefaultExt = ".json", FileName = BackupService.FileName(DateTime.Now) };
        if (dialog.ShowDialog(this) == true) await SaveBackupAsync(dialog.FileName);
    }

    private async Task SaveBackupAsync(string path)
    {
        Model.IsBackingUp = true;
        try
        {
            var settings = _main.Settings;
            await Task.Run(() => _main.Backups.Save(path, settings));
            Model.ShowBackup($"백업을 저장했습니다. {path}", isError: false);
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Model.ShowBackup($"백업을 저장하지 못했습니다. {e.Message}", isError: true);
        }
        finally
        {
            Model.IsBackingUp = false;
        }
    }

    private async void OnLoadBackup(object sender, RoutedEventArgs e)
    {
        if (Model.IsBackingUp) return;
        var dialog = new OpenFileDialog { Title = "백업 불러오기", Filter = "백업 파일|*.json|모든 파일|*.*" };
        if (dialog.ShowDialog(this) == true) await LoadBackupAsync(dialog.FileName);
    }

    /// <summary>내용을 보여주고 동의하면 복원한다(R65). 실패하면 지금 설정이 그대로 남는다.</summary>
    private async Task LoadBackupAsync(string path)
    {
        Model.IsBackingUp = true;
        try
        {
            var backup = await Task.Run(() => BackupService.Load(path));
            var text = BackupService.Describe(backup, _main.Settings, await _main.CountCorrectionsAsync());
            if (!await ConfirmBox.ShowAsync(this, "이 백업으로 복원할까요?", $"{text}{Environment.NewLine}이 창에서 아직 저장하지 않은 변경은 사라집니다.", "복원")) return;
            if (_main.IsBusy)
            {
                Model.ShowBackup("분류하거나 옮기는 중에는 복원할 수 없습니다. 작업이 끝난 뒤 다시 해 주세요.", isError: true);
                return;
            }
            var savedAs = await _main.RestoreAsync(backup);
            await ConfirmBox.ShowAsync(this, "복원했습니다", $"장르 목록, 규칙, 직접 고친 분류를 백업한 내용으로 바꿨습니다.{Environment.NewLine}{Environment.NewLine}복원하기 전의 내용은 여기에 저장했습니다. 되돌리려면 이 파일을 불러오세요.{Environment.NewLine}{savedAs}", "확인", "닫기");
            _isRestored = true;
            DialogResult = false; // 이미 적용했으므로 이 창의 이전 내용으로 덮어쓰지 않는다.
        }
        catch (Exception e) when (e is BackupException or DbException or IOException or UnauthorizedAccessException)
        {
            Model.ShowBackup($"{e.Message} 지금 설정은 바뀌지 않았습니다.", isError: true);
        }
        finally
        {
            Model.IsBackingUp = false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = Model.IsBackingUp && !_isRestored;
        base.OnClosing(e);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Model.IsBackingUp || _isAsking || Model.UseOnline && !_hasConsent || Model.UseAi && !_hasAiConsent) return;
        if (!Model.SaveKeys(_online)) OnlineTab.IsSelected = true;
        else if (!Model.SaveAiKey(_ai)) AiTab.IsSelected = true;
        else DialogResult = true;
    }
}
