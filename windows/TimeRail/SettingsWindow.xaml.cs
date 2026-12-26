using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;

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
        if (_store.GetMeta("steam_api_key_enc") is not null)
            SteamStatusText.Text = "已保存过 Key：直接点“保存并同步”即可刷新官方时长";

        _loading = false;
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

    // ---------- Steam 官方时长同步 ----------

    private async void SteamSync_Click(object sender, RoutedEventArgs e)
    {
        var steamId = SteamIdBox.Text.Trim();
        if (steamId.Length == 0)
        {
            SteamStatusText.Text = "请填写 SteamID64";
            return;
        }

        var key = SteamKeyBox.Text.Trim();
        if (key.Length == 0) key = UnprotectKey(_store.GetMeta("steam_api_key_enc")) ?? "";
        if (key.Length == 0)
        {
            SteamStatusText.Text = "请填写 Steam Web API Key";
            return;
        }

        try
        {
            SteamSyncButton.IsEnabled = false;
            SteamStatusText.Text = "正在从 Steam 拉取官方时长…";
            var games = await SteamService.GetOwnedGamesAsync(key, steamId);
            _store.SetMeta("steam_api_key_enc", ProtectKey(key));
            _store.SetMeta("steam_id", steamId);
            _store.UpsertSteamGames(games, DateTime.UtcNow);
            var hours = games.Sum(g => g.TotalMinutes) / 60.0;
            SteamStatusText.Text = $"同步成功：共 {games.Count} 款游戏，合计约 {hours:0.0} 小时，已加入左侧列表";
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
