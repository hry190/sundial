using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TimeRail;

/// <summary>
/// Steam 游戏图片本地资源：
/// - 封面缓存（covers/steam/，从 CDN 下载）：详情页 Hero 用 library_hero.jpg，回退 header.jpg；
/// - 图标：Steam 客户端本地 librarycache/&lt;appid&gt;/ 里的 32x32 图标（免联网），用于侧栏列表。
/// </summary>
internal static class SteamArt
{
    public static readonly string Dir = Path.Combine(SessionStore.CoversDir, "steam");

    // 缓存键 → 图片（未命中的不缓存，之后可重试）
    private static readonly Dictionary<string, ImageSource?> Cache = new();

    private static string? _steamRoot;
    private static bool _steamRootResolved;

    public static string HeaderPath(string appId) => Path.Combine(Dir, appId + "_header.jpg");

    public static string HeroPath(string appId) => Path.Combine(Dir, appId + "_hero.jpg");

    /// <summary>Steam 客户端本地库里的 32x32 游戏图标（librarycache 哈希名小 jpg）；无则 null。</summary>
    public static ImageSource? Icon(string appKey)
    {
        if (!appKey.StartsWith("steam:", StringComparison.Ordinal)) return null;
        var id = appKey[6..];
        var cacheKey = "icon:" + id;
        if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            var root = SteamRoot();
            if (root is not null)
            {
                var dir = Path.Combine(root, "appcache", "librarycache", id);
                if (Directory.Exists(dir))
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.jpg"))
                    {
                        var n = Path.GetFileName(file).ToLowerInvariant();
                        if (n.StartsWith("header") || n.StartsWith("library") || n.StartsWith("logo")) continue;
                        if (new FileInfo(file).Length > 20000) continue;
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(file);
                        bmp.EndInit();
                        bmp.Freeze();
                        if (bmp.PixelWidth == 32 && bmp.PixelHeight == 32)
                        {
                            result = bmp;
                            break;
                        }
                    }
                }
            }
        }
        catch
        {
            result = null;
        }

        if (result is not null) Cache[cacheKey] = result; // 未找到不缓存（游戏装好/客户端缓存后即可见）
        return result;
    }

    private static string? SteamRoot()
    {
        if (_steamRootResolved) return _steamRoot;
        _steamRootResolved = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string p && Directory.Exists(Path.Combine(p, "appcache")))
                _steamRoot = p.Replace('/', '\\');
        }
        catch
        {
            // 读注册表失败走常见路径兜底
        }
        if (_steamRoot is null)
        {
            foreach (var cand in new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam", @"D:\Steam" })
            {
                if (Directory.Exists(Path.Combine(cand, "appcache")))
                {
                    _steamRoot = cand;
                    break;
                }
            }
        }
        return _steamRoot;
    }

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
