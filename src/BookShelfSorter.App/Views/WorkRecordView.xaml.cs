using System.Windows;
using System.Windows.Controls;
using BookShelfSorter.App.ViewModels;
using Microsoft.Win32;

namespace BookShelfSorter.App.Views;

public partial class WorkRecordView : UserControl
{
    public WorkRecordView() => InitializeComponent();

    private async void OnExportCsv(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WorkRecordViewModel record) return;
        var dialog = new SaveFileDialog { Title = "작업 기록을 CSV로 내보내기", Filter = "CSV 파일|*.csv", DefaultExt = ".csv", FileName = record.CsvName };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await record.ExportCsvAsync(dialog.FileName);
    }
}
