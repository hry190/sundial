using System.IO;
using System.Windows.Media;

namespace TimeRail;

/// <summary>
/// Steam 游戏封面本地缓存（从 Steam 公开 CDN 下载到 %APPDATA%\TimeRail\covers\steam\）：
/// 侧栏缩略图用 header.jpg，详情页 Hero 优先 library_hero.jpg。
/// </summary>
internal static class SteamArt
{
    public static readonly string Dir = Path.Combine(SessionStore.CoversDir, "steam");

    // 文件路径 → 图片缓存（未命中不缓存，下载完成后即可见）
    private static readonly Dictionary<string, ImageSource?> Cache = new();

    public static string HeaderPath(string appId) => Path.Combine(Dir, appId + "_header.jpg");

    public static string HeroPath(string appId) => Path.Combine(Dir, appId + "_hero.jpg");

    /// <summary>按 app_key（steam:&lt;appid&gt;）加载本地缓存封面；未下载或无图返回 null。</summary>
    public static ImageSource? Load(string appKey, bool hero)
    {
        if (!appKey.StartsWith("steam:", StringComparison.Ordinal)) return null;
        var id = appKey[6..];
        var file = hero ? HeroPath(id) : HeaderPath(id);
        // 部分新作没有 header.jpg，缩略图回退用 hero 大图
        if (!hero && !File.Exists(file)) file = HeroPath(id);
        if (!File.Exists(file)) return null;
        if (Cache.TryGetValue(file, out var cached)) return cached;
        var img = SessionStore.LoadCover(file);
        if (img is not null) Cache[file] = img; // 解码失败不缓存，之后可重试
        return img;
    }
}
