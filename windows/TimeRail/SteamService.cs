using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace TimeRail;

/// <summary>Steam 官方时长条目（GetOwnedGames 返回的单款游戏）。</summary>
public sealed record SteamGame(long AppId, string Name, long TotalMinutes, long TwoWeekMinutes, long? LastPlayedUnix);

/// <summary>
/// Steam Web API 接入（计划 §5.2，评审 P1-2 已遵循：include_played_free_games=true；
/// 自账号查询可取全字段；分系统时长缺失时由展示层回退 playtime_forever）。
/// 网络说明：国内网络常直连不通 api.steampowered.com，支持可选的 HTTP 代理。
/// </summary>
public static class SteamService
{
    private static readonly HttpClient Direct = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>拉取账号内全部游戏（含免费游戏）的官方时长（分钟）。proxyUrl 形如 http://127.0.0.1:7890。</summary>
    public static async Task<List<SteamGame>> GetOwnedGamesAsync(string apiKey, string steamId, string? proxyUrl = null)
    {
        var url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/" +
                  $"?key={Uri.EscapeDataString(apiKey)}" +
                  $"&steamid={Uri.EscapeDataString(steamId)}" +
                  "&include_appinfo=true&include_played_free_games=true";

        using var proxied = string.IsNullOrWhiteSpace(proxyUrl) ? null : CreateProxiedClient(proxyUrl.Trim());
        var client = proxied ?? Direct;

        string body;
        HttpResponseMessage resp;
        try
        {
            resp = await client.GetAsync(url);
            body = await resp.Content.ReadAsStringAsync();
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(
                "请求超时：当前网络无法访问 Steam API（api.steampowered.com）。" +
                "可开启代理/加速器，或在“网络代理”填写本机代理地址（如 http://127.0.0.1:7890）后重试");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                "网络错误：无法连接 Steam API（可能被当前网络屏蔽）。请开启代理/加速器或填写代理地址。" +
                $"（{ex.Message}）");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    (int)resp.StatusCode switch
                    {
                        401 or 403 => "Steam 返回 401/403：API Key 无效或与 SteamID 不匹配",
                        429 => "Steam 返回 429：请求过于频繁，请稍后再试",
                        500 => "Steam 返回 500：SteamID 可能不正确",
                        _ => $"Steam API 返回 {(int)resp.StatusCode}",
                    });
            }
        }

        using var doc = System.Text.Json.JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("response", out var response))
            throw new InvalidOperationException("Steam 返回数据缺少 response 字段");

        var list = new List<SteamGame>();
        if (response.TryGetProperty("games", out var games))
        {
            foreach (var g in games.EnumerateArray())
            {
                list.Add(new SteamGame(
                    g.GetProperty("appid").GetInt64(),
                    g.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    g.GetProperty("playtime_forever").GetInt64(),
                    g.TryGetProperty("playtime_2weeks", out var tw) ? tw.GetInt64() : 0,
                    g.TryGetProperty("rtime_last_played", out var rp) ? rp.GetInt64() : (long?)null));
            }
        }
        return list;
    }

    private static HttpClient CreateProxiedClient(string proxyUrl)
    {
        var handler = new HttpClientHandler
        {
            Proxy = new WebProxy(proxyUrl),
            UseProxy = true,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>
    /// 为 Steam 游戏下载并缓存封面（header.jpg + library_hero.jpg），已存在的跳过；
    /// 单张失败忽略（下次同步重试）。CDN 不通时同样走已配置的代理。
    /// </summary>
    public static async Task EnsureCoversAsync(IEnumerable<long> appIds, string? proxyUrl)
    {
        Directory.CreateDirectory(SteamArt.Dir);
        using var proxied = string.IsNullOrWhiteSpace(proxyUrl) ? null : CreateProxiedClient(proxyUrl.Trim());
        var client = proxied ?? Direct;
        using var gate = new SemaphoreSlim(4);
        var tasks = new List<Task>();
        foreach (var id in appIds)
        {
            var appId = id;
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    await TryDownloadAsync(client,
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg",
                        SteamArt.HeaderPath(appId.ToString()));
                    await TryDownloadAsync(client,
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero.jpg",
                        SteamArt.HeroPath(appId.ToString()));
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        await Task.WhenAll(tasks);
    }

    private static async Task TryDownloadAsync(HttpClient http, string url, string dest)
    {
        try
        {
            if (File.Exists(dest) && new FileInfo(dest).Length > 1000) return;
            using var resp = await http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return;
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            if (bytes.Length < 1000) return;
            await File.WriteAllBytesAsync(dest, bytes);
        }
        catch
        {
            // 单张封面失败忽略（下次同步会重试）
        }
    }
}
