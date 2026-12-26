using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TimeRail;

/// <summary>Steam 库式主窗口：左侧应用栏 + 右侧详情区（无手动刷新；打开即为已结算数据）。</summary>
public partial class DashboardWindow : Window
{
    private readonly SessionStore _store;
    private List<StatRow> _all = new();
    private long? _filterCategoryId;

    public DashboardWindow(SessionStore store)
    {
        InitializeComponent();
        _store = store;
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

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        new SettingsWindow(_store) { Owner = this }.ShowDialog();
    }

    private void LoadStats()
    {
        _all = _store.GetStats(SelectedDays);
        CountText.Text = $"全部 ({_all.Count})";
        LoadCategoryChips();
        ApplyFilter();
    }

    // ---------- 自定义分类 ----------

    private void LoadCategoryChips()
    {
        CategoryChips.Children.Clear();
        AddChip($"★ 收藏 ({_all.Count(r => r.IsFavorite)})", -1, _filterCategoryId == -1);
        AddChip("全部", null, _filterCategoryId is null);
        foreach (var c in _store.GetCategories())
            AddChip($"{c.Name} ({c.Count})", c.Id, _filterCategoryId == c.Id);
    }

    private void AddChip(string label, long? categoryId, bool selected)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Background = selected
                ? new SolidColorBrush(Color.FromRgb(0x1A, 0x9F, 0xFF))
                : new SolidColorBrush(Color.FromRgb(0x1A, 0x1F, 0x29)),
            BorderBrush = selected
                ? new SolidColorBrush(Color.FromRgb(0x1A, 0x9F, 0xFF))
                : new SolidColorBrush(Color.FromRgb(0x3D, 0x44, 0x50)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        chip.Child = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = selected
                ? Brushes.White
                : new SolidColorBrush(Color.FromRgb(0xC7, 0xD5, 0xE0)),
        };
        chip.MouseLeftButtonDown += (_, _) =>
        {
            _filterCategoryId = categoryId;
            LoadStats();
        };

        if (categoryId is long id && id > 0)
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "重命名" };
            rename.Click += (_, _) => RenameCategory(id);
            var delete = new MenuItem { Header = "删除分类" };
            delete.Click += (_, _) => DeleteCategory(id);
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            chip.ContextMenu = menu;
        }

        CategoryChips.Children.Add(chip);
    }

    private void NewCategory_Click(object sender, RoutedEventArgs e)
    {
        var name = InputDialog.Show(this, "新建分类", "分类名称（自己定义，如：开放世界、睡前玩玩）：");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (_store.CategoryExists(name))
        {
            MessageBox.Show(this, "已有同名分类。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _store.CreateCategory(name);
        LoadStats();
    }

    private void RenameCategory(long id)
    {
        var current = _store.GetCategories().FirstOrDefault(c => c.Id == id);
        var name = InputDialog.Show(this, "重命名分类", "新的分类名称：", current?.Name ?? "");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (current?.Name != name && _store.CategoryExists(name))
        {
            MessageBox.Show(this, "已有同名分类。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _store.RenameCategory(id, name);
        LoadStats();
    }

    private void DeleteCategory(long id)
    {
        var current = _store.GetCategories().FirstOrDefault(c => c.Id == id);
        if (MessageBox.Show(this, $"删除分类“{current?.Name}”？\n已归入的应用不会被删除，仅移除归类。",
                "删除分类", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _store.DeleteCategory(id);
        if (_filterCategoryId == id) _filterCategoryId = null;
        LoadStats();
    }

    private void ApplyFilter()
    {
        var query = (SearchBox.Text ?? "").Trim();
        IEnumerable<StatRow> rows = _all;
        if (_filterCategoryId == -1)
        {
            rows = rows.Where(r => r.IsFavorite);
        }
        else if (_filterCategoryId is long filterId)
        {
            var members = new HashSet<string>(_store.GetAppKeysInCategory(filterId));
            rows = rows.Where(r => members.Contains(r.AppKey));
        }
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
