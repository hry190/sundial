using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TimeRail;

/// <summary>Steam 库式主窗口：左侧应用栏 + 右侧详情区（无手动刷新；打开即为已结算数据）。</summary>
public partial class DashboardWindow : Window
{
    private readonly SessionStore _store;
    private List<StatRow> _all = new();

    public DashboardWindow(SessionStore store)
    {
        InitializeComponent();
        _store = store;
        AutoStartCheck.IsChecked = AutoStartManager.IsEnabled();
        Loaded += (_, _) => LoadStats();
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
        if (GameList is null) return; // XAML 解析期间触发
        LoadStats();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (GameList is null) return;
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyFilter();
    }

    private void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GameList.SelectedItem is StatRow row) Detail.ShowApp(row.AppKey, _store, LoadStats);
        // 清空选中时保留当前详情，避免重建列表时闪烁
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoStartCheck is null) return; // XAML 解析期间触发
        AutoStartManager.SetEnabled(AutoStartCheck.IsChecked == true);
    }

    private void LoadStats()
    {
        _all = _store.GetStats(SelectedDays);
        CountText.Text = $"全部 ({_all.Count})";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = (SearchBox.Text ?? "").Trim();
        IEnumerable<StatRow> rows = _all;
        if (query.Length > 0)
        {
            rows = rows.Where(r =>
                r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (r.Alias?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var view = rows.ToList();
        var previousKey = (GameList.SelectedItem as StatRow)?.AppKey ?? Detail.CurrentKey;
        GameList.ItemsSource = view;
        var selected = view.FirstOrDefault(r => r.AppKey == previousKey) ?? view.FirstOrDefault();
        GameList.SelectedItem = selected; // 触发 SelectionChanged → 更新右侧详情
        if (selected is null) Detail.ShowEmpty();
    }
}
