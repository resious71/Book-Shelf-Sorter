using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace BookShelfSorter.App.Views;

/// <summary>기능별 사용법을 화면 사진과 함께 보여준다(R70).</summary>
public partial class HelpView : UserControl
{
    private IReadOnlyList<HelpTopic> _topics = [];

    public HelpView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _topics.Count == 0) Load();
        };
    }

    private void Load()
    {
        _topics = HelpContent.Load();
        var view = new ListCollectionView(_topics.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HelpTopic.Group)));
        Topics.ItemsSource = view;
        Topics.SelectedIndex = 0;
    }

    private void OnTopicChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = Topics.SelectedIndex;
        if (index < 0) return;
        Page.ScrollToTop();
        Show(Previous, index - 1, "이전");
        Show(Next, index + 1, "다음");
        Topics.ScrollIntoView(Topics.SelectedItem);
    }

    private void Show(Wpf.Ui.Controls.Button button, int index, string text)
    {
        button.Visibility = index >= 0 && index < _topics.Count ? Visibility.Visible : Visibility.Hidden;
        if (button.IsVisible || button.Visibility == Visibility.Visible) button.Content = $"{text}: {_topics[index].Title}";
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => Topics.SelectedIndex--;
    private void OnNext(object sender, RoutedEventArgs e) => Topics.SelectedIndex++;

    private void OnPicture(object sender, RoutedEventArgs e) =>
        new HelpPictureWindow((HelpPicture)((FrameworkElement)sender).DataContext) { Owner = Window.GetWindow(this) }.ShowDialog();
}
