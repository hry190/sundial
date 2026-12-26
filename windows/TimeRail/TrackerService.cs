using System.Diagnostics;
using System.IO;

namespace TimeRail;

/// <summary>一个正在累计的使用会话（不可变，字段更新用 with 表达式）。</summary>
public sealed record ActiveSession(
    string SessionId,
    string AppKey,
    string ExePath,
    string Title,
    DateTime StartUtc,
    double ActiveSeconds,
    double IdleSeconds,
    string SourceDevice);

/// <summary>
/// 后台轮询采集器：每秒读一次前台窗口，切换应用/空闲/跨零点/休眠恢复时切分会话，
/// 每 10 秒落盘一次（崩溃最多丢 10 秒）。
/// </summary>
internal sealed class TrackerService : IDisposable
{
    private readonly SessionStore _store;
    private readonly TimeSpan _maxTickGap = TimeSpan.FromSeconds(30);

    /// <summary>空闲判定阈值（设置页可调，存 meta 表）。</summary>
    public TimeSpan IdleThreshold { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>当前运行的采集器实例（设置页用它调整空闲阈值）。</summary>
    public static TrackerService? Active { get; private set; }
    private const int PollMs = 1000;
    private const int FlushEveryTicks = 10;

    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private ActiveSession? _current;
    private DateTime _lastTickUtc = DateTime.MinValue;
    private int _ticksSinceFlush;
    private bool _disposed;

    // 自身进程的 app_key：前台是 TimeRail 自己时不记录
    private readonly string? _selfKey = Environment.ProcessPath is string p
        ? AppKeys.FromExePath(p)
        : null;

    // 系统组件不计入：资源管理器、截图工具、搜索/开始菜单/输入法宿主等
    // （用户要求；后续发现新的系统进程可继续加入，匹配的是小写进程名）
    private static readonly HashSet<string> SkippedProcesses = new(StringComparer.Ordinal)
    {
        "explorer.exe",
        "snippingtool.exe",          // 截图工具（旧版）
        "screensketch.exe",          // Snip & Sketch / Win11 截图工具
        "screencliphost.exe",        // 截图覆盖层
        "searchapp.exe",             // 搜索
        "searchhost.exe",            // 搜索（Win11）
        "shellexperiencehost.exe",   // 开始菜单/操作中心宿主
        "startmenuexperiencehost.exe",
        "textinputhost.exe",         // 输入法体验宿主
        "applicationframehost.exe",  // UWP 窗口宿主
        "systemsettings.exe",        // Windows 设置
        "credentialuibroker.exe",    // Windows 凭据对话框宿主
        "openwith.exe",              // “打开方式”选择器
        "vmware-tray.exe",           // VMware 托盘后台
        "epicgameslauncher.exe",     // Epic 启动器本体（启动器不是游戏；其启动的游戏进程会单独计入）
    };

    private static bool IsSkipped(string? exePath)
    {
        if (exePath is null) return false;
        return SkippedProcesses.Contains(Path.GetFileName(exePath).ToLowerInvariant());
    }

    private readonly object _gate = new();

    // exe 路径 → app 键的锚定缓存（P0-4 补强）：游戏更新改变文件大小产生新键时，
    // 只要 exe 路径未变就沿用库里已有的键，避免同一游戏裂成多条
    private readonly Dictionary<string, string> _anchorCache = new();

    private string KeyForExe(string path)
    {
        var procName = Path.GetFileName(path).ToLowerInvariant();
        if (ProcessMerge.Map.TryGetValue(procName, out var merged)) return merged.Key;
        if (_anchorCache.TryGetValue(path, out var cached)) return cached;
        var key = _store.FindKeyByExePath(path) ?? AppKeys.FromExePath(path);
        _anchorCache[path] = key;
        return key;
    }

    public TrackerService(SessionStore store)
    {
        _store = store;
        _deviceId = store.GetDeviceId();
        ReloadIgnored();
        if (int.TryParse(store.GetMeta("idle_minutes"), out var minutes) && minutes is >= 1 and <= 60)
            IdleThreshold = TimeSpan.FromMinutes(minutes);
    }

    private readonly string _deviceId;

    // “永久删除”黑名单：proc=小写 exe 文件名；key=完整应用键
    private volatile HashSet<string> _ignoredProcs = new(StringComparer.Ordinal);
    private volatile HashSet<string> _ignoredKeys = new(StringComparer.Ordinal);

    /// <summary>重新加载黑名单（用户永久删除/恢复/手动添加后调用）。</summary>
    public void ReloadIgnored()
    {
        var (procs, keys) = _store.GetIgnoredSets();
        _ignoredProcs = procs;
        _ignoredKeys = keys;
    }

    public void Start()
    {
        Active = this;
        _cts = new CancellationTokenSource();
        _thread = new Thread(() => Loop(_cts.Token))
        {
            IsBackground = true,
            Name = "TimeRail.Tracker",
        };
        _thread.Start();
    }

    private void Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TimeRail] tick error: {ex}");
            }

            // WaitOne 返回 true 表示收到取消信号
            if (ct.WaitHandle.WaitOne(PollMs)) break;
        }

        try
        {
            FinalizeCurrent(DateTime.UtcNow);
        }
        catch
        {
            // 退出收尾尽力而为
        }
    }

    /// <summary>
    /// 电源事件（PLAN-REVIEW P0-2）：系统挂起时立即切断当前会话，
    /// 唤醒后下一次 Tick 因心跳间隔超阈值自动开新会话，睡眠时间不计入时长。
    /// </summary>
    public void OnPowerEvent(bool suspending)
    {
        lock (_gate)
        {
            if (!suspending) return;
            try
            {
                FinalizeCurrent(DateTime.UtcNow);
            }
            catch
            {
                // 挂起前收尾尽力而为
            }
        }
    }

    private void Tick()
    {
        lock (_gate)
        {
            TickCore();
        }
    }

    private void TickCore()
    {
        var nowUtc = DateTime.UtcNow;
        var gap = _lastTickUtc == DateTime.MinValue ? TimeSpan.Zero : nowUtc - _lastTickUtc;

        var idle = NativeMethods.GetIdleTime();
        var exePath = NativeMethods.GetForegroundWindowImagePath();
        var title = NativeMethods.GetForegroundWindowTitle();
        var appKey = exePath is null ? "title:" + title : KeyForExe(exePath);
        var isSelf = _selfKey is not null && appKey == _selfKey;
        var isIgnored = _ignoredKeys.Contains(appKey) ||
                        (exePath is not null && _ignoredProcs.Contains(Path.GetFileName(exePath).ToLowerInvariant()));
        var isIdle = idle >= IdleThreshold;

        // 休眠/挂起恢复：距上次心跳过久，说明中间系统没在运行，上个会话按上次心跳时间收尾
        if (_current is not null && gap > _maxTickGap)
        {
            FinalizeCurrent(_lastTickUtc);
        }

        if (isIdle)
        {
            _current = _current?.With(idleDelta: 1);
        }
        else if (_current is not null && _current.AppKey == appKey)
        {
            _current = _current.With(activeDelta: 1, title: title);
        }
        else if (isSelf || IsSkipped(exePath) || isIgnored || (exePath is null && string.IsNullOrWhiteSpace(title)))
        {
            // 前台是自身/系统组件/永久删除黑名单/完全无法识别的无标题窗口：
            // 结束当前会话，且不为它们开新会话
            FinalizeCurrent(nowUtc);
        }
        else
        {
            FinalizeCurrent(nowUtc);
            _current = new ActiveSession(Guid.NewGuid().ToString("N"), appKey, exePath ?? "", title, nowUtc, 1, 0, _deviceId);
            _store.UpsertApp(appKey, DisplayName(appKey, exePath, title), exePath);
            _store.UpsertSession(_current, nowUtc);
            _ticksSinceFlush = 0;
        }

        // 跨本地零点切分，保证按日统计准确
        if (_current is not null && nowUtc.ToLocalTime().Date > _current.StartUtc.ToLocalTime().Date)
        {
            var midnightUtc = _current.StartUtc.ToLocalTime().Date.AddDays(1).ToUniversalTime();
            _store.UpsertSession(_current, midnightUtc);
            _current = _current.With(newSessionId: true, startUtc: midnightUtc, resetCounters: true);
            _store.UpsertSession(_current, midnightUtc);
            _ticksSinceFlush = 0;
        }

        _ticksSinceFlush++;
        if (_current is not null && _ticksSinceFlush >= FlushEveryTicks)
        {
            _store.UpsertSession(_current, nowUtc);
            _ticksSinceFlush = 0;
        }

        _lastTickUtc = nowUtc;
    }

    private void FinalizeCurrent(DateTime endUtc)
    {
        if (_current is null) return;
        _store.UpsertSession(_current, endUtc);
        _current = null;
    }

    private static string DisplayName(string appKey, string? exePath, string title)
    {
        if (exePath is not null)
        {
            var procName = Path.GetFileName(exePath).ToLowerInvariant();
            if (ProcessMerge.Map.TryGetValue(procName, out var merged)) return merged.Name;
            return Path.GetFileNameWithoutExtension(exePath);
        }
        return string.IsNullOrWhiteSpace(title) ? "未知程序" : title;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        try
        {
            _thread?.Join(3000);
        }
        catch
        {
            // 线程已退出等情况忽略
        }
        _cts?.Dispose();
    }
}

internal static class ActiveSessionExtensions
{
    public static ActiveSession With(this ActiveSession s,
        double? activeDelta = null,
        double? idleDelta = null,
        string? title = null,
        bool newSessionId = false,
        DateTime? startUtc = null,
        bool resetCounters = false) => s with
    {
        ActiveSeconds = resetCounters ? 0 : s.ActiveSeconds + (activeDelta ?? 0),
        IdleSeconds = resetCounters ? 0 : s.IdleSeconds + (idleDelta ?? 0),
        Title = title ?? s.Title,
        SessionId = newSessionId ? Guid.NewGuid().ToString("N") : s.SessionId,
        StartUtc = startUtc ?? s.StartUtc,
    };
}
