using BookShelfSorter.App.ViewModels;
using Wpf.Ui.Controls;

namespace BookShelfSorter.App.Views;

public partial class WorkHistoryWindow : FluentWindow
{
    public WorkHistoryWindow(WorkHistoryViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        Loaded += async (_, _) => await model.LoadAsync();
    }
}
