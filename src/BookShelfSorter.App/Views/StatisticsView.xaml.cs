using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BookShelfSorter.App.ViewModels;
using Microsoft.Win32;

namespace BookShelfSorter.App.Views;

/// <summary>바이트를 읽기 쉬운 크기로 바꾼다.</summary>
public sealed class SizeText : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is long size ? BookRow.FormatSize(size) : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>통계 탭. 파일을 옮기는 단추는 두지 않는다(R56).</summary>
public partial class StatisticsView : UserControl
{
    public StatisticsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old) old.PropertyChanged -= OnModelChanged;
            if (e.NewValue is INotifyPropertyChanged model) model.PropertyChanged += OnModelChanged;
        };
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 작업 기록에는 저자를 남기지 않는다.
        if (e.PropertyName == nameof(StatisticsViewModel.IsWork)) AuthorColumn.Visibility = Visible(!((StatisticsViewModel)sender!).IsWork);
        if (e.PropertyName != nameof(StatisticsViewModel.SelectedTable) || ((StatisticsViewModel)sender!).SelectedTable is not { } table) return;
        ExpectedColumn.Visibility = DifferenceColumn.Visibility = Visible(table.HasExpected);
        ShareColumn.Visibility = Visible(!table.HasExpected);
        MissingColumn.Visibility = Visible(table.HasMissing);
        BooksColumn.Header = table.HasExpected ? "실제" : "권수";

        static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnExportCsv(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "통계를 CSV로 내보내기", Filter = "CSV 파일|*.csv", DefaultExt = ".csv", FileName = $"BookShelfSorter_통계_{DateTime.Now:yyyyMMdd_HHmm}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await ((StatisticsViewModel)DataContext).ExportCsvAsync(dialog.FileName);
    }
}
