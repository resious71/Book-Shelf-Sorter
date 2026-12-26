using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>실행 전에 한 번 더 묻는 창.</summary>
public static class ConfirmBox
{
    public static async Task<bool> ShowAsync(Window owner, string title, string text, string action, string cancel = "취소")
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action, CloseButtonText = cancel, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        AutomationProperties.SetName(box, title);
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }
}
