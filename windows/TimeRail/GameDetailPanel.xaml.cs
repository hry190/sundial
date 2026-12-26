using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TimeRail;

/// <summary>Steam 式详情区（嵌入主窗口右侧）：Hero 头图 + 时长统计 + 自定义 + 按天游玩记录。</summary>
public partial class GameDetailPanel : UserControl
{
    private SessionStore? _store;
    private string? _appKey;
    private Action? _onChanged;
    private bool _isFavorite;
    private string? _exePath;
    private bool _hasCover;

    public GameDetailPanel()
    {
        InitializeComponent();
        ShowEmpty();
    }

    public string? CurrentKey => _appKey;

    public void ShowEmpty()
    {
        _appKey = null;
        EmptyState.Visibility = Visibility.Visible;
        ContentRoot.Visibility = Visibility.Collapsed;
    }

    public void ShowApp(string appKey, SessionStore store, Action? onChanged)
    {
        // 选中联动重复触发时避免整页重载闪烁
        if (_appKey == appKey && ContentRoot.Visibility == Visibility.Visible)
        {
            _onChanged = onChanged;
            return;
        }

        _store = store;
        _appKey = appKey;
        _onChanged = onChanged;
        EmptyState.Visibility = Visibility.Collapsed;
        ContentRoot.Visibility = Visibility.Visible;
        Load();
    }

    private void Load()
    {
        if (_store is null || _appKey is null) return;

        var info = _store.GetAppInfo(_appKey);
        var name = info?.Name ?? _appKey;
        NameText.Text = name;
        NameBox.Text = name;
        AliasBox.Text = info?.Alias ?? "";
        _isFavorite = info?.IsFavorite ?? false;
        FavStar.IsChecked = _isFavorite;
        _exePath = info?.ExePath;
        _hasCover = !string.IsNullOrEmpty(info?.CoverPath);

        // 封面：Hero 铺底 + 横幅；无图时只显示占位横幅
        var cover = SessionStore.LoadCover(info?.CoverPath);
        HeroImage.Source = cover;
        CapsuleImage.Source = cover;
        if (cover is null)
        {
            HeroImage.Visibility = Visibility.Collapsed;
            CapsuleImage.Visibility = Visibility.Collapsed;
            CapsulePlaceholder.Visibility = Visibility.Visible;
            CapsulePlaceholder.Text = name.Length > 20 ? name[..20] + "…" : name;
        }
        else
        {
            HeroImage.Visibility = Visibility.Visible;
            CapsuleImage.Visibility = Visibility.Visible;
            CapsulePlaceholder.Visibility = Visibility.Collapsed;
        }

        // 时长统计：总 / 今天 / 过去两周
        double total = 0, today = 0, twoWeeks = 0;
        DateTime? lastUtc = null;
        var todayDate = DateTime.Today;
        var cutoff = DateTime.UtcNow.AddDays(-14);
        foreach (var s in _store.GetAppSessions(_appKey))
        {
            total += s.ActiveSeconds;
            if (lastUtc is null || s.StartUtc > lastUtc) lastUtc = s.StartUtc;
            if (s.StartUtc.ToLocalTime().Date == todayDate) today += s.ActiveSeconds;
            if (s.StartUtc >= cutoff) twoWeeks += s.ActiveSeconds;
        }

        TotalText.Text = SessionStore.FormatDuration(total);
        TodayText.Text = SessionStore.FormatDuration(today);
        TwoWeekText.Text = SessionStore.FormatDuration(twoWeeks);
        var lastText = lastUtc is null ? "从未" : lastUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        MetaText.Text = $"上次游玩：{lastText}　·　总时长：{SessionStore.FormatDuration(total)}";

        DailyGrid.ItemsSource = _store.GetDailyPlay(_appKey, 60);
        LoadCategoryChips();
        HintText.Text = "";
    }

    /// <summary>分类多选归属：每个分类一枚可勾选标签（选中=蓝底，Steam 收藏夹风格）。</summary>
    private void LoadCategoryChips()
    {
        PanelCategoryChips.Children.Clear();
        var categories = _store.GetCategories();
        if (categories.Count == 0)
        {
            PanelCategoryChips.Children.Add(new TextBlock
            {
                Text = "尚无分类——点击左侧“＋ 新建分类”创建",
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x92, 0x9A)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        var memberIds = new HashSet<long>(_store.GetAppCategoryIds(_appKey));
        foreach (var c in categories)
        {
            var chip = new ToggleButton
            {
                Content = c.Name,
                Tag = c.Id,
                IsChecked = memberIds.Contains(c.Id),
                Margin = new Thickness(0, 0, 8, 8),
                Style = (Style)FindResource("CatToggle"),
            };
            PanelCategoryChips.Children.Add(chip);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _appKey is null) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            HintText.Text = "名称不能为空";
            return;
        }

        _store.RenameApp(_appKey, name);
        var alias = AliasBox.Text.Trim();
        _store.SetAlias(_appKey, alias.Length == 0 ? null : alias);
        var checkedIds = PanelCategoryChips.Children.OfType<ToggleButton>()
            .Where(b => b.IsChecked == true && b.Tag is long)
            .Select(b => (long)b.Tag)
            .ToList();
        _store.SetAppCategories(_appKey, checkedIds);

        HintText.Text = "已保存";
        Load();
        _onChanged?.Invoke();
    }

    // ---------- 收藏与管理菜单（学 Steam 游戏页） ----------

    private void FavStar_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _appKey is null)
        {
            FavStar.IsChecked = _isFavorite;
            return;
        }
        ToggleFavorite();
    }

    private void ToggleFavorite()
    {
        _isFavorite = !_isFavorite;
        _store!.SetFavorite(_appKey!, _isFavorite);
        FavStar.IsChecked = _isFavorite;
        _onChanged?.Invoke();
    }

    private void Gear_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _appKey is null) return;

        var menu = new ContextMenu();

        var cover = new MenuItem { Header = "更换封面图片" };
        cover.Click += (_, _) => PickCover();
        menu.Items.Add(cover);

        var clearCover = new MenuItem { Header = "清除自定义封面", IsEnabled = _hasCover };
        clearCover.Click += (_, _) =>
        {
            var info = _store.GetAppInfo(_appKey);
            if (info?.CoverPath is string path && File.Exists(path))
            {
                try { File.Delete(path); } catch { /* 尽力而为 */ }
            }
            _store.SetCover(_appKey, null);
            HintText.Text = "已恢复默认封面";
            Load();
            _onChanged?.Invoke();
        };
        menu.Items.Add(clearCover);
        menu.Items.Add(new Separator());

        var fav = new MenuItem { Header = _isFavorite ? "取消收藏" : "加入收藏" };
        fav.Click += (_, _) => ToggleFavorite();
        menu.Items.Add(fav);

        var openDir = new MenuItem { Header = "打开安装目录", IsEnabled = !string.IsNullOrEmpty(_exePath) };
        openDir.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_exePath}\"");
            }
            catch
            {
                // 目录可能已不存在，忽略
            }
        };
        menu.Items.Add(openDir);

        menu.PlacementTarget = GearButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void PickCover()
    {
        if (_store is null || _appKey is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择封面图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Directory.CreateDirectory(SessionStore.CoversDir);
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(_appKey)));
            var dest = Path.Combine(SessionStore.CoversDir, hash + ext);
            File.Copy(dlg.FileName, dest, overwrite: true);
            _store.SetCover(_appKey, dest);

            HintText.Text = "封面已更新";
            Load();
            _onChanged?.Invoke();
        }
        catch (Exception ex)
        {
            HintText.Text = "封面更新失败：" + ex.Message;
        }
    }
}
