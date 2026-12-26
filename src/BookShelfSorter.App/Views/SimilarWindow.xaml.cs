using System.ComponentModel;
using System.Windows;
using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>유사 중복의 표지, 크기, 날짜를 비교해 고르는 창.</summary>
public partial class SimilarWindow : FluentWindow
{
    private readonly CancellationTokenSource _closing = new();

    public SimilarWindow(SimilarViewModel model)
    {
        DataContext = Model = model;
        InitializeComponent();
    }

    public SimilarViewModel Model { get; }

    /// <summary>화면에 보이는 책의 표지만 읽는다.</summary>
    private async void OnFileLoaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SimilarFile { Cover: null } file) return;
        try { await file.LoadCoverAsync(_closing.Token); }
        catch (OperationCanceledException) { }
    }

    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing.Cancel();
        base.OnClosing(e);
    }
}
