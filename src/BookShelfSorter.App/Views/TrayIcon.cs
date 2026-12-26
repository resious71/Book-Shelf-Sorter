using System.Windows;
using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;

namespace BookShelfSorter.App.Views;

/// <summary>알림 영역의 아이콘과 Windows 알림(R62, R67).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly Action _open;
    private readonly System.Drawing.Icon _image;
    private Action? _onClick;

    public TrayIcon(Action open, Action exit)
    {
        _open = open;
        using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico")).Stream) _image = new System.Drawing.Icon(stream);
        var menu = new ContextMenu();
        Add("열기", open);
        menu.Items.Add(new Separator());
        Add("완전히 종료", exit);
        _icon = new TaskbarIcon { Icon = _image, ToolTipText = App.ProductName, ContextMenu = menu, LeftClickCommand = new RelayCommand(open), NoLeftClickDelay = true };
        _icon.TrayBalloonTipClicked += (_, _) => OnNoticeClicked();
        _icon.ForceCreate(enablesEfficiencyMode: false); // 숨어 있어도 분류와 이동이 느려지지 않게 한다.

        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    /// <summary>Windows는 아이콘 설명을 127자까지만 받는다.</summary>
    public void SetText(string text)
    {
        var full = text.Length == 0 ? App.ProductName : $"{App.ProductName}{Environment.NewLine}{text}";
        _icon.ToolTipText = full.Length > 120 ? full[..120] + "…" : full;
    }

    public void Show(AppNotice notice)
    {
        _onClick = notice.OnClick;
        try { _icon.ShowNotification(Cut(notice.Title, 60), Cut(notice.Text, 250), NotificationIcon.None); }
        catch (InvalidOperationException) { } // 탐색기가 다시 시작하는 중이면 알림을 보낼 수 없다. 화면의 안내는 그대로 남는다.
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private void OnNoticeClicked()
    {
        _open();
        var action = _onClick;
        _onClick = null;
        action?.Invoke();
    }

    public void Dispose()
    {
        _icon.Dispose();
        _image.Dispose();
    }
}
