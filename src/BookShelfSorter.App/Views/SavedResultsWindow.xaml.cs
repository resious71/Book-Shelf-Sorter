using System.Data.Common;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BookShelfSorter.Core.Storage;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

/// <summary>저장한 시뮬레이션 결과를 고른다.</summary>
public partial class SavedResultsWindow : FluentWindow
{
    private readonly SimulationStore _store;

    public SavedResultsWindow(SimulationStore store)
    {
        _store = store;
        InitializeComponent();
        Try(Reload);
    }

    public long? SelectedId => (Results.SelectedItem as SimulationEntry)?.Id;

    private void Reload()
    {
        Results.ItemsSource = _store.List();
        if (Results.Items.Count > 0) Results.SelectedIndex = 0;
        Empty.Visibility = Results.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Try(Action action)
    {
        try
        {
            action();
            Error.Text = "";
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Error.Text = $"저장한 결과를 다루지 못했습니다. {e.Message}";
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => OpenButton.IsEnabled = DeleteButton.IsEnabled = SelectedId is not null;

    private void OnOpen(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedId is not null) DialogResult = true;
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (SelectedId is not { } id) return;
        Try(() =>
        {
            _store.Delete(id);
            Reload();
        });
    }
}
