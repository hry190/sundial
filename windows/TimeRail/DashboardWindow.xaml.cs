using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        DarkTitle.Enable(this);
        // 右键菜单：先用空菜单占位，ContextMenuOpening 时按选中项动态构建（学 Steam 库右键）
        GameList.ContextMenu = new ContextMenu();
        GameList.ContextMenuOpening += GameList_ContextMenuOpening;
        GameList.PreviewMouseRightButtonDown += GameList_PreviewMouseRightButtonDown;
        Loaded += (_, _) => LoadStats();
    }

    // ---------- 侧栏右键菜单（学 Steam 库） ----------

    private void GameList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 右键时先选中鼠标下的条目（Steam 同款行为）
        if (ItemsControl.ContainerFromElement(GameList, (DependencyObject)e.OriginalSource) is ListBoxItem item)
            GameList.SelectedItem = item.DataContext;
    }

    private void GameList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (GameList.SelectedItem is StatRow row)
            GameList.ContextMenu = BuildItemMenu(row);
        else
            e.Handled = true;
    }

    private ContextMenu BuildItemMenu(StatRow row)
    {
        var key = row.AppKey;
        var info = _store.GetAppInfo(key);
        var exePath = info?.ExePath;
        var isSteam = key.StartsWith("steam:", StringComparison.Ordinal);
        var menu = new ContextMenu();

        // 开始（对应 Steam 菜单顶部的“安装/游玩”）
        var start = new MenuItem
        {
            Header = "开始",
            FontWeight = FontWeights.SemiBold,
            IsEnabled = isSteam || (!string.IsNullOrEmpty(exePath) && File.Exists(exePath)),
        };
        start.Click += (_, _) => LaunchFromMenu(key, exePath);
        menu.Items.Add(start);

        // 收藏
        var fav = new MenuItem { Header = row.IsFavorite ? "从收藏夹移除" : "添加至收藏夹" };
        fav.Click += (_, _) =>
        {
            _store.SetFavorite(key, !row.IsFavorite);
            LoadStats();
            Detail.Refresh();
        };
        menu.Items.Add(fav);

        // 添加至 ›（自定义分类，带勾选）
        var addTo = new MenuItem { Header = "添加至" };
        var categories = _store.GetCategories();
        if (categories.Count == 0)
        {
            addTo.Items.Add(new MenuItem { Header = "（尚无分类，可在左侧新建）", IsEnabled = false });
        }
        var memberIds = new HashSet<long>(_store.GetAppCategoryIds(key));
        foreach (var c in categories)
        {
            var item = new MenuItem
            {
                Header = c.Name,
                IsCheckable = true,
                IsChecked = memberIds.Contains(c.Id),
            };
            var cid = c.Id;
            item.Click += (_, _) =>
            {
                var current = new HashSet<long>(_store.GetAppCategoryIds(key));
                if (!current.Remove(cid)) current.Add(cid);
                _store.SetAppCategories(key, current.ToList());
                LoadStats();
            };
            addTo.Items.Add(item);
        }
        menu.Items.Add(addTo);

        // 管理 ›
        var manage = new MenuItem { Header = "管理" };
        var openDir = new MenuItem
        {
            Header = "打开安装目录",
            IsEnabled = !string.IsNullOrEmpty(exePath) && File.Exists(exePath),
        };
        openDir.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{exePath}\"");
            }
            catch
            {
                // 忽略
            }
        };
        manage.Items.Add(openDir);

        var rename = new MenuItem { Header = "重命名" };
        rename.Click += (_, _) =>
        {
            var current = _store.GetAppInfo(key)?.Name ?? key;
            var name = InputDialog.Show(this, "重命名", "新的名称：", current);
            if (string.IsNullOrWhiteSpace(name) || name == current) return;
            _store.RenameApp(key, name);
            LoadStats();
            Detail.Refresh();
        };
        manage.Items.Add(rename);

        var changeCover = new MenuItem { Header = "更换封面图片" };
        changeCover.Click += (_, _) => PickCoverFor(key);
        manage.Items.Add(changeCover);

        var clearCover = new MenuItem
        {
            Header = "清除自定义封面",
            IsEnabled = !string.IsNullOrEmpty(info?.CoverPath),
        };
        clearCover.Click += (_, _) =>
        {
            var current = _store.GetAppInfo(key);
            if (current?.CoverPath is string path && File.Exists(path))
            {
                try { File.Delete(path); } catch { /* 尽力而为 */ }
            }
            _store.SetCover(key, null);
            LoadStats();
            Detail.Refresh();
        };
        manage.Items.Add(clearCover);
        manage.Items.Add(new Separator());

        var removeGame = new MenuItem { Header = "移除游戏" };
        removeGame.Click += (_, _) =>
        {
            if (MessageBox.Show(this,
                    $"从时轨中移除“{row.Name}”？\n记录会被隐藏（不会删除），可在 设置 → 数据 中恢复；Steam 游戏下次同步也不会再显示。",
                    "移除游戏", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _store.SetAppHidden(key, true);
            LoadStats();
        };
        manage.Items.Add(removeGame);

        var permaDelete = new MenuItem { Header = "永久删除（不再计入）" };
        permaDelete.Click += (_, _) =>
        {
            if (MessageBox.Show(this,
                    $"永久删除“{row.Name}”？\n\n• 它的全部记录会被删除；\n• 之后自动计时不会再计入它（重装/更新后也不会）；\n• 只有以后用“＋ 添加游戏”主动加入它、或在 设置 → 数据 里恢复才会重新出现。",
                    "永久删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _store.PermanentlyDeleteApp(key, row.Name);
            TrackerService.Active?.ReloadIgnored();
            LoadStats();
        };
        manage.Items.Add(permaDelete);
        menu.Items.Add(manage);

        menu.Items.Add(new Separator());

        // 属性…（分类勾选对话框）
        var props = new MenuItem { Header = "属性..." };
        props.Click += (_, _) =>
        {
            if (EditInfoDialog.Show(this, _store, key))
            {
                LoadStats();
                Detail.Refresh();
            }
        };
        menu.Items.Add(props);

        return menu;
    }

    private void LaunchFromMenu(string appKey, string? exePath)
    {
        try
        {
            if (appKey.StartsWith("steam:", StringComparison.Ordinal))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = $"steam://rungameid/{appKey[6..]}",
                    UseShellExecute = true,
                });
                return;
            }
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "启动失败：" + ex.Message, "时轨 Sundial",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PickCoverFor(string appKey)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择封面图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Directory.CreateDirectory(SessionStore.CoversDir);
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
                System.Text.Encoding.UTF8.GetBytes(appKey)));
            var dest = Path.Combine(SessionStore.CoversDir, hash + ext);
            File.Copy(dlg.FileName, dest, overwrite: true);
            _store.SetCover(appKey, dest);
            LoadStats();
            Detail.Refresh();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "封面更新失败：" + ex.Message, "时轨 Sundial",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        LoadStats(); // 同步 Steam 等设置变更后立即刷新列表
    }

    /// <summary>手动添加游戏：选 exe → 读文件版本信息作默认名 → 确认 → 进列表。</summary>
    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择游戏程序",
            Filter = "程序|*.exe",
        };
        if (dlg.ShowDialog(this) != true) return;
        var exe = dlg.FileName;

        var defaultName = Path.GetFileNameWithoutExtension(exe);
        try
        {
            var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            if (!string.IsNullOrWhiteSpace(vi.FileDescription)) defaultName = vi.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(vi.ProductName)) defaultName = vi.ProductName.Trim();
        }
        catch
        {
            // 读不到版本信息就用文件名
        }

        var name = InputDialog.Show(this, "添加游戏", "游戏名称（可自定义，之后也能改）：", defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        var key = _store.FindKeyByExePath(exe) ?? AppKeys.FromExePath(exe);
        _store.AddManualApp(key, name.Trim(), exe);
        _store.RestoreIgnoredForExe(exe, key); // 用户主动加入 → 解除“永久删除”的拉黑
        TrackerService.Active?.ReloadIgnored();
        LoadStats();
        if (_all.FirstOrDefault(r => r.AppKey == key) is { } added)
            GameList.SelectedItem = added; // 若被搜索/分类过滤掉则不会选中，属正常
    }

    private void LoadStats()
    {
        _all = _store.GetStats();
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
            rows = rows.Where(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var view = rows.ToList();
        var previousKey = (GameList.SelectedItem as StatRow)?.AppKey ?? Detail.CurrentKey;
        GameList.ItemsSource = view;
        var selected = view.FirstOrDefault(r => r.AppKey == previousKey) ?? view.FirstOrDefault();
        GameList.SelectedItem = selected; // 触发 SelectionChanged → 更新右侧详情
        if (selected is null) Detail.ShowEmpty();
    }
}
