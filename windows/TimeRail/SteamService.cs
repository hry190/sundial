using System.Net.Http;

namespace TimeRail;

/// <summary>Steam 官方时长条目（GetOwnedGames 返回的单款游戏）。</summary>
public sealed record SteamGame(long AppId, string Name, long TotalMinutes, long TwoWeekMinutes, long? LastPlayedUnix);

/// <summary>
/// Steam Web API 接入（计划 §5.2，评审 P1-2 已遵循：include_played_free_games=true；
/// 自账号查询可取全字段；分系统时长缺失时由展示层回退 playtime_forever）。
/// </summary>
public static class SteamService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>拉取账号内全部游戏（含免费游戏）的官方时长（分钟）。</summary>
    public static async Task<List<SteamGame>> GetOwnedGamesAsync(string apiKey, string steamId)
    {
        var url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/" +
                  $"?key={Uri.EscapeDataString(apiKey)}" +
                  $"&steamid={Uri.EscapeDataString(steamId)}" +
                  "&include_appinfo=true&include_played_free_games=true";

        using var resp = await Http.GetAsync(url);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                (int)resp.StatusCode switch
                {
                    401 or 403 => "Steam 返回 401/403：API Key 无效或与 SteamID 不匹配",
                    429 => "Steam 返回 429：请求过于频繁，请稍后再试",
                    500 => "Steam 返回 500：SteamID 可能不正确",
                    _ => $"Steam API 返回 {(int)resp.StatusCode}（也可能是网络问题）",
                });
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
}
