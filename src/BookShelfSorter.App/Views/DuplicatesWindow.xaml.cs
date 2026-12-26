using System.Windows;
using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>내용이 같은 책 가운데 지울 것을 고르고, 한 번 더 묻는 창(R78).</summary>
public partial class DuplicatesWindow : FluentWindow
{
    public DuplicatesWindow(DuplicatesViewModel model)
    {
        DataContext = Model = model;
        InitializeComponent();
    }

    public DuplicatesViewModel Model { get; }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var text = $"{Model.ChosenText}.{Environment.NewLine}지우기 직전에 남는 책과 내용이 같은지 다시 확인합니다.{Environment.NewLine}{Environment.NewLine}[되돌리기]로는 되살릴 수 없습니다. 필요하면 Windows 휴지통에서 복원하세요.";
        if (await ConfirmBox.ShowAsync(this, "고른 중복을 휴지통으로 보낼까요?", text, "휴지통으로 보내기")) DialogResult = true;
    }
}
