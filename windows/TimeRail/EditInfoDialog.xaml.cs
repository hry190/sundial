using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TimeRail;

/// <summary>
/// 编辑信息小窗（⚙ 设置菜单 → 编辑信息）。
/// 保存按钮在内容发生实际改动后才出现；未改动时点取消/关闭直接返回。
/// </summary>
public partial class EditInfoDialog : Window
{
    private readonly SessionStore _store;
    private readonly string _appKey;
    private readonly string _originalName;
    private readonly string _originalAlias;
    private readonly HashSet<long> _originalCategoryIds;
    private bool _loading = true;

    private EditInfoDialog(Window owner, SessionStore store, string appKey)
    {
        Owner = owner;
        _store = store;
        _appKey = appKey;
        InitializeComponent();

        var info = _store.GetAppInfo(_appKey);
        _originalName = info?.Name ?? _appKey;
        _originalAlias = info?.Alias ?? "";
        _originalCategoryIds = new HashSet<long>(_store.GetAppCategoryIds(_appKey));

        NameBox.Text = _originalName;
        AliasBox.Text = _originalAlias;
        NameBox.TextChanged += (_, _) => CheckDirty();
        AliasBox.TextChanged += (_, _) => CheckDirty();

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

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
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
        if (NameBox.Text.Trim() != _originalName) return true;
        if (AliasBox.Text.Trim() != _originalAlias) return true;

        var current = new HashSet<long>(CategoryChips.Children.OfType<ToggleButton>()
            .Where(b => b.IsChecked == true && b.Tag is long)
            .Select(b => (long)b.Tag));
        return !current.SetEquals(_originalCategoryIds);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            HintText.Text = "名称不能为空";
            return;
        }

        _store.RenameApp(_appKey, name);
        var alias = AliasBox.Text.Trim();
        _store.SetAlias(_appKey, alias.Length == 0 ? null : alias);
        var ids = CategoryChips.Children.OfType<ToggleButton>()
            .Where(b => b.IsChecked == true && b.Tag is long)
            .Select(b => (long)b.Tag)
            .ToList();
        _store.SetAppCategories(_appKey, ids);
        DialogResult = true;
    }
}
