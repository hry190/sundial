using System.Windows;
using System.Windows.Controls;

namespace TimeRail;

public partial class DashboardWindow : Window
{
    private readonly SessionStore _store;

    public DashboardWindow(SessionStore store)
    {
        InitializeComponent();
        _store = store;
        AutoStartCheck.IsChecked = AutoStartManager.IsEnabled();
        Loaded += (_, _) => Refresh();
    }

    private int? SelectedDays => RangeCombo.SelectedIndex switch
    {
        0 => 1,
        1 => 7,
        2 => 30,
        _ => null,
    };

    private void RangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GameList is null) return; // XAML 解析期间触发，控件尚未就绪
        Refresh();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoStartCheck is null) return; // XAML 解析期间触发
        AutoStartManager.SetEnabled(AutoStartCheck.IsChecked == true);
    }

    private void Refresh()
    {
        GameList.ItemsSource = _store.GetStats(SelectedDays);
    }

    private void GameList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (GameList.SelectedItem is StatRow row)
        {
            var detail = new GameDetailWindow(_store, row.AppKey, Refresh);
            detail.Show();
            detail.Activate();
        }
    }
}
