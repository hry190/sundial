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

    /// <summary>重新加载当前显示的数据（外部菜单修改封面/名称后调用）。</summary>
    public void Refresh()
    {
        if (_store is not null && _appKey is not null) Load();
    }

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
        _isFavorite = info?.IsFavorite ?? false;
        FavStar.IsChecked = _isFavorite;
        _exePath = info?.ExePath;
        _hasCover = !string.IsNullOrEmpty(info?.CoverPath);

        // 封面：自定义封面 > Steam 官方大图 hero > Steam header；都没有时显示深色底 + 标志文字
        var cover = SessionStore.LoadCover(info?.CoverPath)
                    ?? SteamArt.Load(_appKey, hero: true)
                    ?? SteamArt.Load(_appKey, hero: false);
        HeroImage.Source = cover;
        HeroImage.Visibility = cover is null ? Visibility.Collapsed : Visibility.Visible;

        var appIcon = SessionStore.LoadFileIcon(_exePath);
        LogoIcon.Source = appIcon;
        LogoIcon.Visibility = appIcon is null ? Visibility.Collapsed : Visibility.Visible;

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

        // Steam 官方时长快照（L1）：有官方数据时总时长/最后运行日期优先采用官方值
        var snap = _store.GetSnapshot(_appKey);
        TotalLabel.Text = snap is null ? "总时长" : "总时长（Steam 官方）";
        var totalSeconds = total;
        DateTime? lastRun = lastUtc?.ToLocalTime();
        if (snap is not null)
        {
            var officialSeconds = snap.TotalMinutes * 60.0;
            if (officialSeconds > totalSeconds) totalSeconds = officialSeconds;
            if (snap.LastPlayedUtc is { } steamLast)
            {
                var steamLocal = steamLast.ToLocalTime();
                if (lastRun is null || steamLocal > lastRun) lastRun = steamLocal;
            }
            TwoWeekText.Text = snap.RecentMinutes > 0
                ? SessionStore.FormatDuration(snap.RecentMinutes * 60.0)
                : SessionStore.FormatDuration(twoWeeks);
        }
        else
        {
            TwoWeekText.Text = SessionStore.FormatDuration(twoWeeks);
        }
        TotalBarText.Text = SessionStore.FormatDuration(totalSeconds);

        // 最后运行日期（学 Steam）：今天启动过就显示“今天”
        var lastDate = lastRun?.Date;
        var lastText = lastDate is null
            ? "从未"
            : lastDate == todayDate ? "今天" : lastDate.Value.ToString("yyyy-MM-dd");
        LastRunText.Text = lastText;

        DailyGrid.ItemsSource = _store.GetDailyPlay(_appKey, 60);
        UpdateStartButton();
    }

    // ---------- 启动程序（学 Steam 的“开始”按钮） ----------

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        // Steam 游戏：通过 Steam 协议启动（steam://rungameid/<appid>）
        if (_appKey is not null && _appKey.StartsWith("steam:", StringComparison.Ordinal))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = $"steam://rungameid/{_appKey[6..]}",
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this)!,
                    $"启动失败：{ex.Message}\n请确认 Steam 客户端已安装并登录。", "无法启动",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        if (string.IsNullOrEmpty(_exePath)) return;

        if (!File.Exists(_exePath))
        {
            MessageBox.Show(Window.GetWindow(this)!,
                $"找不到程序文件：\n{_exePath}", "无法启动",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _exePath,
                WorkingDirectory = Path.GetDirectoryName(_exePath) ?? "",
                UseShellExecute = true,
            });
            UpdateStartButton();
            _onChanged?.Invoke();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!,
                $"启动失败：{ex.Message}", "无法启动",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>程序正在运行时显示“运行中”并禁用按钮（学 Steam）；Steam 游戏通过协议启动，始终可点。</summary>
    private void UpdateStartButton()
    {
        var isSteamGame = _appKey is not null && _appKey.StartsWith("steam:", StringComparison.Ordinal);
        if (isSteamGame)
        {
            StartButton.IsEnabled = true;
            StartButton.Content = "开始";
            return;
        }

        var procName = Path.GetFileNameWithoutExtension(_exePath ?? "");
        var running = false;
        if (procName.Length > 0)
        {
            try
            {
                running = System.Diagnostics.Process.GetProcessesByName(procName).Length > 0;
            }
            catch
            {
                running = false;
            }
        }

        StartButton.IsEnabled = !string.IsNullOrEmpty(_exePath) && !running;
        StartButton.Content = running ? "运行中" : "开始";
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

        var rename = new MenuItem { Header = "重命名" };
        rename.Click += (_, _) =>
        {
            var current = _store.GetAppInfo(_appKey)?.Name ?? _appKey;
            var name = InputDialog.Show(Window.GetWindow(this)!, "重命名", "新的名称：", current);
            if (string.IsNullOrWhiteSpace(name) || name == current) return;
            _store.RenameApp(_appKey, name);
            Load();
            _onChanged?.Invoke();
        };
        menu.Items.Add(rename);

        var edit = new MenuItem { Header = "编辑分类" };
        edit.Click += (_, _) =>
        {
            if (EditInfoDialog.Show(Window.GetWindow(this)!, _store, _appKey))
            {
                Load();
                _onChanged?.Invoke();
            }
        };
        menu.Items.Add(edit);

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

            Load();
            _onChanged?.Invoke();
        }
        catch
        {
            // 封面更新失败（文件被占用等）：静默忽略
        }
    }

    private void Info_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _appKey is null) return;
        var info = _store.GetAppInfo(_appKey);
        var sessions = _store.GetAppSessions(_appKey);
        var first = sessions.Count > 0
            ? sessions.Min(s => s.StartUtc).ToLocalTime().ToString("yyyy-MM-dd")
            : "-";
        var total = sessions.Sum(s => s.ActiveSeconds);
        MessageBox.Show(Window.GetWindow(this)!,
            $"名称：{info?.Name ?? _appKey}\n" +
            $"程序：{(string.IsNullOrEmpty(_exePath) ? "未知" : _exePath)}\n" +
            $"首次记录：{first}\n" +
            $"总时长：{SessionStore.FormatDuration(total)}",
            "应用信息", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
