using System.IO;

namespace TimeRail;

/// <summary>
/// 稳定应用键（PLAN-REVIEW P0-4）：
/// - 独立程序：proc:&lt;小写进程名&gt;:&lt;文件大小&gt;（游戏更新/挪盘后靠 apps.exe_path 重映射或手动合并）
/// - 有平台归属：steam:&lt;appid&gt; / gog:&lt;id&gt;（M2 起使用）
/// - UWP/Game Pass：uwp:&lt;package_family_name&gt;（预留命名空间）
/// 完整 exe 路径不参与 key，只存 apps.exe_path 普通字段，路径变化时可迁移。
/// </summary>
internal static class AppKeys
{
    public static string FromExePath(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        long size = 0;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists) size = info.Length;
        }
        catch
        {
            // 读取失败（符号链接/权限等）：退化为仅进程名的 key
        }
        return $"proc:{name}:{size}";
    }
}

/// <summary>
/// 进程归并映射：前台窗口实际属于某应用的子进程/渲染进程时，归并到宿主应用（PLAN：不要出现多条）。
/// 例：Steam 新客户端界面由 steamwebhelper.exe（Chromium/CEF）渲染，浏览库/商店时前台窗口属于它
/// 而不是 steam.exe；两者统一计入 "Steam" 一条记录，key 固定为 proc:steam.exe（无大小后缀）。
/// </summary>
internal static class ProcessMerge
{
    public static readonly Dictionary<string, (string Key, string Name)> Map = new(StringComparer.Ordinal)
    {
        ["steam.exe"] = ("proc:steam.exe", "Steam"),
        ["steamwebhelper.exe"] = ("proc:steam.exe", "Steam"),
        // Wallpaper Engine：界面进程（wallpaperui）与主进程归入它的 Steam 条目（appid 431960）
        ["wallpaperui.exe"] = ("steam:431960", "Wallpaper Engine"),
        ["wallpaper64.exe"] = ("steam:431960", "Wallpaper Engine"),
        ["wallpaper32.exe"] = ("steam:431960", "Wallpaper Engine"),
    };
}
