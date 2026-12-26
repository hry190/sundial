using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Hardcodet.Wpf.TaskbarNotification;
using Microsoft.Win32;

namespace TimeRail;

public partial class App : Application
{
    private static readonly Mutex SingleInstance = new(false, "Local\\TimeRail.SingleInstance");

    private TrackerService? _tracker;
    private SessionStore? _store;
    private TaskbarIcon? _tray;
    private DashboardWindow? _dashboard;
    private System.Windows.Threading.DispatcherTimer? _syncTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 全局兜底：界面线程未处理异常不再直接闪退，写入 crash.log 并提示
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TimeRail");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}\n\n");
            }
            catch
            {
                // 日志写不进去也不能再崩
            }
            MessageBox.Show("出现了一个错误，已记录到 crash.log，程序会继续运行。\n" + args.Exception.Message,
                "时轨 Timerail", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        bool firstInstance;
        try
        {
            firstInstance = SingleInstance.WaitOne(0, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            firstInstance = true;
        }

        if (!firstInstance)
        {
            MessageBox.Show("时轨已经在运行了（请看系统托盘图标）。", "时轨 Timerail");
            Shutdown();
            return;
        }

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TimeRail");
        _store = new SessionStore(Path.Combine(dataDir, "timetrail.db"));
        _tracker = new TrackerService(_store);
        _tracker.Start();

        // WebDAV 自动同步：启动时一次 + 每 30 分钟一次（静默）
        if (SyncService.IsEnabled(_store) && SyncService.LoadConfig(_store) is not null)
        {
            _syncTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
            _syncTimer.Tick += (_, _) => _ = Task.Run(() => SyncService.SyncAsync(_store));
            _syncTimer.Start();
            _ = Task.Run(() => SyncService.SyncAsync(_store));
        }

        // 系统关机/注销时把当前会话落库
        SystemEvents.SessionEnding += (_, _) => _tracker.Dispose();
        // 系统挂起（睡眠/休眠）时切断会话，唤醒后自动开新会话，睡眠时间不计入（P0-2）
        SystemEvents.PowerModeChanged += (_, e) => _tracker.OnPowerEvent(e.Mode == PowerModes.Suspend);

        InitTray();

        // 品牌名改为 Timerail 后，刷新开机自启注册表里的 exe 路径
        if (AutoStartManager.IsEnabled()) AutoStartManager.SetEnabled(true);

        if (e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
        {
            _tray?.ShowBalloonTip("时轨 Timerail", "已在后台开始记录应用使用时长。", BalloonIcon.Info);
        }
        else
        {
            ShowDashboard();
        }
    }

    private void InitTray()
    {
        _tray = new TaskbarIcon
        {
            ToolTipText = "时轨 Timerail —— 正在记录",
            IconSource = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico")),
            ContextMenu = BuildTrayMenu(),
        };
        _tray.TrayMouseDoubleClick += (_, _) => ShowDashboard();
    }

    private ContextMenu BuildTrayMenu()
    {
        var open = new MenuItem { Header = "打开仪表盘" };
        open.Click += (_, _) => ShowDashboard();

        var autoStart = new MenuItem
        {
            Header = "开机自动启动",
            IsCheckable = true,
            IsChecked = AutoStartManager.IsEnabled(),
        };
        autoStart.Click += (_, _) => AutoStartManager.SetEnabled(autoStart.IsChecked);

        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(autoStart);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    private void ShowDashboard()
    {
        if (_dashboard is { IsLoaded: true })
        {
            _dashboard.Activate();
            return;
        }

        _dashboard = new DashboardWindow(_store!);
        _dashboard.Closed += (_, _) => _dashboard = null;
        _dashboard.Show();
        _dashboard.Activate();
    }

    private void ExitApp()
    {
        _tray?.Dispose();
        _tracker?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _tracker?.Dispose();
        base.OnExit(e);
    }
}
