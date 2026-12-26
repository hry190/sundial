using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TimeRail;

/// <summary>Steam 式游戏/应用详情页：封面横幅 + 时长统计 + 自定义（改名/别名/封面/游戏标记）。</summary>
public partial class GameDetailWindow : Window
{
    private readonly SessionStore _store;
    private readonly string _appKey;
    private readonly Action? _onChanged;

    public GameDetailWindow(SessionStore store, string appKey, Action? onChanged = null)
    {
        InitializeComponent();
        _store = store;
        _appKey = appKey;
        _onChanged = onChanged;
        Load();
    }

    private void Load()
    {
        var info = _store.GetAppInfo(_appKey);
        var name = info?.Name ?? _appKey;
        Title = $"{name} - 时轨 TimeRail";
        NameText.Text = name;
        NameBox.Text = name;

        var alias = info?.Alias;
        AliasBox.Text = alias ?? "";
        AliasText.Text = string.IsNullOrWhiteSpace(alias) ? "" : $"别名：{alias}";

        GameCheck.IsChecked = info?.IsGame ?? false;

        // 封面：有图显示图，无图显示占位文字
        if (SessionStore.LoadCover(info?.CoverPath) is { } img)
        {
            CoverImage.Source = img;
            CoverImage.Visibility = Visibility.Visible;
            CoverPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            CoverImage.Source = null;
            CoverImage.Visibility = Visibility.Collapsed;
            CoverPlaceholder.Visibility = Visibility.Visible;
            CoverPlaceholder.Text = name.Length > 16 ? name[..16] + "…" : name;
        }

        // 时长统计：总 / 今天 / 过去两周
        double total = 0, today = 0, twoWeeks = 0;
        var todayDate = DateTime.Today;
        var cutoff = DateTime.UtcNow.AddDays(-14);
        foreach (var s in _store.GetAppSessions(_appKey))
        {
            total += s.ActiveSeconds;
            if (s.StartUtc.ToLocalTime().Date == todayDate) today += s.ActiveSeconds;
            if (s.StartUtc >= cutoff) twoWeeks += s.ActiveSeconds;
        }
        TotalText.Text = SessionStore.FormatDuration(total);
        TodayText.Text = SessionStore.FormatDuration(today);
        TwoWeekText.Text = SessionStore.FormatDuration(twoWeeks);

        DailyGrid.ItemsSource = _store.GetDailyPlay(_appKey, 60);
        HintText.Text = "";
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
        _store.SetIsGame(_appKey, GameCheck.IsChecked == true);

        HintText.Text = "已保存";
        Load();
        _onChanged?.Invoke();
    }

    private void Cover_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择封面图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
        };
        if (dlg.ShowDialog(this) != true) return;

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
