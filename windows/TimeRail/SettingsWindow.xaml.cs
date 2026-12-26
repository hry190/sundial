using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TimeRail;

/// <summary>Steam 式设置窗口：左侧分类导航 + 右侧内容（常规 / 计时 / 数据）。</summary>
public partial class SettingsWindow : Window
{
    private readonly SessionStore _store;
    private bool _loading = true;

    public SettingsWindow(SessionStore store)
    {
        InitializeComponent();
        _store = store;
        DarkTitle.Enable(this);

        AutoStartCheck.IsChecked = AutoStartManager.IsEnabled();

        var idle = 5;
        if (int.TryParse(_store.GetMeta("idle_minutes"), out var saved)) idle = saved;
        foreach (ComboBoxItem item in IdleCombo.Items)
        {
            if ((string)item.Tag == idle.ToString())
            {
                item.IsSelected = true;
                break;
            }
        }

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TimeRail");
        DataPathText.Text = dataDir;
        try
        {
            var mb = new FileInfo(Path.Combine(dataDir, "timetrail.db")).Length / 1024.0 / 1024.0;
            DbSizeText.Text = $"当前占用：{mb:0.0} MB";
        }
        catch
        {
            DbSizeText.Text = "";
        }

        SteamIdBox.Text = _store.GetMeta("steam_id") ?? "";
        SteamProxyBox.Text = _store.GetMeta("steam_proxy") ?? "";
        RefreshSteamAccounts();
        RefreshHiddenApps();
        RefreshIgnoredApps();
        RefreshAutoMerges();

        SyncUrlBox.Text = _store.GetMeta("sync_url") ?? "";
        SyncUserBox.Text = _store.GetMeta("sync_user") ?? "";
        SyncAutoCheck.IsChecked = SyncService.IsEnabled(_store);
        if (_store.GetMeta("sync_pass_enc") is not null)
            SyncStatusText2.Text = "已保存过同步配置：密码留空直接点“保存并立即同步”即可";

        _loading = false;
    }

    private void RefreshAutoMerges()
    {
        AutoMergesPanel.Children.Clear();
        var merges = _store.GetAutoMerges();
        if (merges.Count == 0)
        {
            AutoMergesPanel.Children.Add(new TextBlock
            {
                Text = "（无——发现同目录的子程序时会自动学习并显示在这里）",
                Foreground = new SolidColorBrush(Color.FromRgb(0x56, 0x70, 0x7F)),
                FontSize = 12,
            });
            return;
        }

        foreach (var (procName, target) in merges.OrderBy(kv => kv.Key))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock
            {
                Text = $"{procName}  →  {target.Name}",
                Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0xDE, 0xDF)),
                FontSize = 12,
                Width = 340,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var undo = new Button
            {
                Content = "取消归并",
                Style = (Style)FindResource("GhostBtn"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            var p = procName;
            undo.Click += (_, _) =>
            {
                _store.RemoveAutoMerge(p);
                TrackerService.Active?.ReloadAutoMerges();
                RefreshAutoMerges();
            };
            row.Children.Add(undo);
            AutoMergesPanel.Children.Add(row);
        }
    }

    private void RefreshIgnoredApps()
    {
        IgnoredAppsPanel.Children.Clear();
        var ignored = _store.GetIgnoredApps();
        if (ignored.Count == 0)
        {
            IgnoredAppsPanel.Children.Add(new TextBlock
            {
                Text = "（无）",
                Foreground = new SolidColorBrush(Color.FromRgb(0x56, 0x70, 0x7F)),
                FontSize = 12,
            });
            return;
        }

        foreach (var item in ignored)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var label = string.IsNullOrEmpty(item.Name) ? item.Value : item.Name;
            if (item.Kind == "proc") label += "（按程序名）";
            row.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0xDE, 0xDF)),
                FontSize = 12,
                Width = 300,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var restore = new Button
            {
                Content = "恢复",
                Style = (Style)FindResource("GhostBtn"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            var kind = item.Kind;
            var value = item.Value;
            restore.Click += (_, _) =>
            {
                _store.RemoveIgnored(kind, value);
                TrackerService.Active?.ReloadIgnored();
                RefreshIgnoredApps();
            };
            row.Children.Add(restore);
            IgnoredAppsPanel.Children.Add(row);
        }
    }

    private void RefreshHiddenApps()
    {
        HiddenAppsPanel.Children.Clear();
        var hidden = _store.GetHiddenApps();
        if (hidden.Count == 0)
        {
            HiddenAppsPanel.Children.Add(new TextBlock
            {
                Text = "（无）",
                Foreground = new SolidColorBrush(Color.FromRgb(0x56, 0x70, 0x7F)),
                FontSize = 12,
            });
            return;
        }

        foreach (var (appKey, name) in hidden)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock
            {
                Text = name,
                Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0xDE, 0xDF)),
                FontSize = 12,
                Width = 300,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var restore = new Button
            {
                Content = "恢复",
                Style = (Style)FindResource("GhostBtn"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            var k = appKey;
            restore.Click += (_, _) =>
            {
                _store.SetAppHidden(k, false);
                RefreshHiddenApps();
            };
            row.Children.Add(restore);
            HiddenAppsPanel.Children.Add(row);
        }
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // XAML 解析期间（第一个导航项 IsSelected=True 时）事件就会触发，此时右侧页面控件尚未创建
        if (NavList is null || PageGeneral is null || PageTiming is null || PageData is null || PageSteam is null)
            return;
        var index = NavList.SelectedIndex;
        PageGeneral.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageTiming.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageData.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageSteam.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageSync.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || AutoStartCheck is null) return;
        AutoStartManager.SetEnabled(AutoStartCheck.IsChecked == true);
    }

    private void Idle_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (IdleCombo.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse((string)item.Tag, out var minutes)) return;

        _store.SetMeta("idle_minutes", minutes.ToString());
        if (TrackerService.Active is { } tracker)
            tracker.IdleThreshold = TimeSpan.FromMinutes(minutes);
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start("explorer.exe", DataPathText.Text);
        }
        catch
        {
            // 打开失败忽略
        }
    }

    // ---------- Steam 官方时长同步（多账户） ----------

    private void RefreshSteamAccounts()
    {
        SteamAccountsPanel.Children.Clear();
        var accounts = _store.GetSteamAccounts();
        if (accounts.Count == 0)
        {
            SteamAccountsPanel.Children.Add(new TextBlock
            {
                Text = "还没有账户——在下方填入 SteamID64 和 API Key 添加",
                Foreground = new SolidColorBrush(Color.FromRgb(0x56, 0x70, 0x7F)),
                FontSize = 12,
            });
            return;
        }

        foreach (var a in accounts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock
            {
                Text = a.SteamId + (a.LastSyncUtc is { } t ? $"　上次同步 {t.ToLocalTime():MM-dd HH:mm}" : "　尚未同步"),
                Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0xDE, 0xDF)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 300,
            });

            var sid = a.SteamId;
            var sync = new Button
            {
                Content = "同步",
                Style = (Style)FindResource("GhostBtn"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            sync.Click += async (_, _) => await SyncExistingAccountAsync(sid);
            row.Children.Add(sync);

            var remove = new Button
            {
                Content = "移除",
                Style = (Style)FindResource("GhostBtn"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            remove.Click += (_, _) => RemoveSteamAccount(sid);
            row.Children.Add(remove);

            SteamAccountsPanel.Children.Add(row);
        }
    }

    private async Task SyncExistingAccountAsync(string steamId)
    {
        var account = _store.GetSteamAccounts().FirstOrDefault(a => a.SteamId == steamId);
        if (account is null) return;
        var key = UnprotectKey(account.KeyEnc);
        if (key is null)
        {
            SteamStatusText.Text = "该账户的 Key 无法解密，请重新填写 Key 后点“保存并同步”";
            return;
        }
        await SyncAccountCoreAsync(steamId, key);
    }

    private async void SteamSync_Click(object sender, RoutedEventArgs e)
    {
        var steamId = SteamIdBox.Text.Trim();
        var key = SteamKeyBox.Text.Trim();
        if (steamId.Length == 0)
        {
            SteamStatusText.Text = "请填写 SteamID64";
            return;
        }
        if (key.Length == 0)
        {
            SteamStatusText.Text = "请填写 Steam Web API Key（已有账户请点该行“同步”）";
            return;
        }
        await SyncAccountCoreAsync(steamId, key);
    }

    private async Task SyncAccountCoreAsync(string steamId, string key)
    {
        try
        {
            SteamSyncButton.IsEnabled = false;
            SteamStatusText.Text = "正在从 Steam 拉取官方时长…";
            var proxy = SteamProxyBox.Text.Trim();
            var games = await SteamService.GetOwnedGamesAsync(key, steamId, proxy.Length == 0 ? null : proxy);
            _store.UpsertSteamGames(games, steamId, DateTime.UtcNow);
            _store.UpsertSteamAccount(steamId, ProtectKey(key));
            _store.SetSteamAccountSynced(steamId, DateTime.UtcNow);
            _store.SetMeta("steam_id", steamId);
            _store.SetMeta("steam_proxy", proxy);
            SteamKeyBox.Text = "";
            var hours = games.Sum(g => g.TotalMinutes) / 60.0;
            SteamStatusText.Text = $"同步成功（{steamId}）：共 {games.Count} 款游戏，约 {hours:0.0} 小时；封面后台下载中…";
            // 后台下载/缓存封面（header + hero），失败的忽略、下次同步重试
            var coverProxy = proxy.Length == 0 ? null : proxy;
            var appIds = games.Select(g => g.AppId).ToList();
            _ = Task.Run(() => SteamService.EnsureCoversAsync(appIds, coverProxy));
            RefreshSteamAccounts();
        }
        catch (Exception ex)
        {
            SteamStatusText.Text = "同步失败：" + ex.Message;
        }
        finally
        {
            SteamSyncButton.IsEnabled = true;
        }
    }

    private void RemoveSteamAccount(string steamId)
    {
        if (MessageBox.Show(this, $"移除 Steam 账户 {steamId}？\n该账户的官方时长快照将被删除（本地自测记录不受影响）。",
                "移除账户", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _store.RemoveSteamAccount(steamId);
        SteamStatusText.Text = "已移除账户 " + steamId;
        RefreshSteamAccounts();
    }

    // ---------- 多电脑同步：导出 / 导入 ----------

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出记录",
            Filter = "时轨记录文件|*.timerail.json|JSON|*.json",
            FileName = $"Sundial_{Environment.MachineName}_{DateTime.Now:yyyyMMdd_HHmm}.timerail.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var bundle = _store.ExportBundle(DateTime.UtcNow);
            var json = System.Text.Json.JsonSerializer.Serialize(bundle);
            File.WriteAllText(dlg.FileName, json);
            SyncStatusText.Text = $"已导出 {bundle.Sessions.Count} 条会话 → {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = "导出失败：" + ex.Message;
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入记录",
            Filter = "时轨记录文件|*.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var bundle = System.Text.Json.JsonSerializer.Deserialize<ExportBundle>(File.ReadAllText(dlg.FileName));
            if (bundle is null || bundle.Magic != "TimeRailExport")
            {
                SyncStatusText.Text = "不是有效的时轨记录文件";
                return;
            }
            var (added, total) = _store.ImportBundle(bundle, DateTime.UtcNow);
            SyncStatusText.Text = $"导入完成：新增 {added} 条会话（文件共 {total} 条，其余为重复已跳过），来自设备 {bundle.DeviceName}";
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = "导入失败：" + ex.Message;
        }
    }

    // ---------- WebDAV 自动同步 ----------

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        var url = SyncUrlBox.Text.Trim();
        var user = SyncUserBox.Text.Trim();
        var pass = SyncPassBox.Text;
        var phrase = SyncPhraseBox.Text;
        var existing = SyncService.LoadConfig(_store);
        if (pass.Length == 0 && existing is not null) pass = existing.Password;
        if (phrase.Length == 0 && existing is not null) phrase = existing.Passphrase;

        if (url.Length == 0 || user.Length == 0 || pass.Length == 0 || phrase.Length == 0)
        {
            SyncStatusText2.Text = "请完整填写 WebDAV 地址、账号、应用密码和同步密码";
            return;
        }

        SyncService.SaveConfig(_store, new SyncService.SyncConfig(url, user, pass, phrase));
        SyncNowButton.IsEnabled = false;
        SyncStatusText2.Text = "正在同步…";
        try
        {
            var result = await SyncService.SyncAsync(_store);
            SyncStatusText2.Text = result.Message;
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
        }
    }

    private void SyncAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || SyncAutoCheck is null) return;
        SyncService.SetEnabled(_store, SyncAutoCheck.IsChecked == true);
    }

    private static string ProtectKey(string key) =>
        Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));

    private static string? UnprotectKey(string? stored)
    {
        if (stored is null) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }
}
