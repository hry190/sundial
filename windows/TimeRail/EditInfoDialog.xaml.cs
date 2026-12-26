using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TimeRail;

/// <summary>
/// 编辑分类小窗（⚙ 设置菜单 → 编辑分类）。
/// 保存按钮在勾选发生实际改动后才出现。
/// </summary>
public partial class EditInfoDialog : Window
{
    private readonly SessionStore _store;
    private readonly string _appKey;
    private readonly HashSet<long> _originalCategoryIds;
    private bool _loading = true;

    private EditInfoDialog(Window owner, SessionStore store, string appKey)
    {
        Owner = owner;
        _store = store;
        _appKey = appKey;
        DarkTitle.Enable(this);
        InitializeComponent();

        _originalCategoryIds = new HashSet<long>(_store.GetAppCategoryIds(_appKey));

        var categories = _store.GetCategories();
        if (categories.Count == 0)
        {
            CategoryChips.Children.Add(new TextBlock
            {
                Text = "尚无分类——在主窗口左侧“＋ 新建分类”创建",
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x92, 0x9A)),
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }
        foreach (var c in categories)
        {
            var chip = new ToggleButton
            {
                Content = c.Name,
                Tag = c.Id,
                IsChecked = _originalCategoryIds.Contains(c.Id),
                Margin = new Thickness(0, 0, 8, 8),
                Style = (Style)FindResource("CatToggle"),
            };
            chip.Click += (_, _) => CheckDirty();
            CategoryChips.Children.Add(chip);
        }

        _loading = false;
    }

    public static bool Show(Window owner, SessionStore store, string appKey)
        => new EditInfoDialog(owner, store, appKey).ShowDialog() == true;

    private void CheckDirty()
    {
        if (_loading) return;
        SaveButton.Visibility = IsDirty() ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsDirty()
    {
        var current = new HashSet<long>(CategoryChips.Children.OfType<ToggleButton>()
            .Where(b => b.IsChecked == true && b.Tag is long)
            .Select(b => (long)b.Tag));
        return !current.SetEquals(_originalCategoryIds);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var ids = CategoryChips.Children.OfType<ToggleButton>()
            .Where(b => b.IsChecked == true && b.Tag is long)
            .Select(b => (long)b.Tag)
            .ToList();
        _store.SetAppCategories(_appKey, ids);
        DialogResult = true;
    }
}
