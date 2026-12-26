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
