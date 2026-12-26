using System.Diagnostics;
using System.IO;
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

        _loading = false;
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList is null) return;
        var index = NavList.SelectedIndex;
        PageGeneral.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageTiming.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageData.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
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
}
