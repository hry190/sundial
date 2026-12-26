using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TimeRail;

/// <summary>
/// WebDAV 自动同步（计划 M4）：每台设备在 WebDAV 上只写自己的加密数据包
/// （TimeRail/sync/&lt;deviceId&gt;.timerail.enc），再拉取其他设备的包解密并导入合并。
/// 内容 gzip + AES-GCM 端到端加密（密钥由“同步密码”PBKDF2 派生），服务商看不到明文。
/// </summary>
public static class SyncService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("TRSYNC01");

    public sealed record SyncConfig(string Url, string User, string Password, string Passphrase);

    public sealed record SyncResult(bool Ok, string Message);

    public static SyncConfig? LoadConfig(SessionStore store)
    {
        var url = store.GetMeta("sync_url");
        var user = store.GetMeta("sync_user");
        var pass = Unprotect(store.GetMeta("sync_pass_enc"));
        var phrase = Unprotect(store.GetMeta("sync_phrase_enc"));
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(user) ||
            string.IsNullOrEmpty(pass) || string.IsNullOrEmpty(phrase))
            return null;
        return new SyncConfig(url.Trim().TrimEnd('/'), user, pass, phrase);
    }

    public static void SaveConfig(SessionStore store, SyncConfig cfg)
    {
        store.SetMeta("sync_url", cfg.Url.Trim().TrimEnd('/'));
        store.SetMeta("sync_user", cfg.User);
        store.SetMeta("sync_pass_enc", Protect(cfg.Password));
        store.SetMeta("sync_phrase_enc", Protect(cfg.Passphrase));
        store.SetMeta("sync_enabled", "1");
    }

    public static bool IsEnabled(SessionStore store) => store.GetMeta("sync_enabled") == "1";

    public static void SetEnabled(SessionStore store, bool enabled) =>
        store.SetMeta("sync_enabled", enabled ? "1" : "0");

    /// <summary>执行一次完整同步：上传本机数据包 → 拉取其他设备的数据包并合并。</summary>
    public static async Task<SyncResult> SyncAsync(SessionStore store, CancellationToken ct = default)
    {
        var cfg = LoadConfig(store);
        if (cfg is null) return new SyncResult(false, "尚未配置 WebDAV 同步");

        try
        {
            var root = cfg.Url;
            var dir = root + "/TimeRail/sync";

            // 确保目录存在（已存在时 WebDAV 通常返回 405，忽略）
            var mkcol = new HttpMethod("MKCOL");
            await DavAsync(mkcol, root + "/TimeRail", cfg, ct);
            await DavAsync(mkcol, dir, cfg, ct);

            var deviceId = store.GetDeviceId();

            // 1) 上传本机数据包（gzip + AES-GCM）
            var bundle = store.ExportBundle(DateTime.UtcNow);
            var plain = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(bundle);
            byte[] gz;
            using (var ms = new MemoryStream())
            {
                using (var gs = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gs.Write(plain);
                gz = ms.ToArray();
            }
            var encrypted = Encrypt(gz, cfg.Passphrase);

            using (var putReq = new HttpRequestMessage(HttpMethod.Put, $"{dir}/{deviceId}.timerail.enc")
                   { Content = new ByteArrayContent(encrypted) })
            {
                AddAuth(putReq, cfg);
                using var putResp = await Http.SendAsync(putReq, ct);
                if (!putResp.IsSuccessStatusCode)
                    return new SyncResult(false, $"上传失败：WebDAV 返回 {(int)putResp.StatusCode}（检查地址/账号/应用密码）");
            }

            // 2) 列出目录里的设备文件
            var files = new List<string>();
            using (var listReq = new HttpRequestMessage(new HttpMethod("PROPFIND"), dir + "/"))
            {
                listReq.Headers.Add("Depth", "1");
                AddAuth(listReq, cfg);
                using var listResp = await Http.SendAsync(listReq, ct);
                if (!listResp.IsSuccessStatusCode)
                    return new SyncResult(false, $"列目录失败：WebDAV 返回 {(int)listResp.StatusCode}");
                var xml = await listResp.Content.ReadAsStringAsync(ct);
                foreach (Match m in Regex.Matches(xml, @"<[^>]*href[^>]*>([^<]+\.timerail\.enc)</[^>]*>", RegexOptions.IgnoreCase))
                    files.Add(Uri.UnescapeDataString(m.Groups[1].Value));
            }

            // 3) 逐个下载其他设备的数据包并导入（幂等，重复导入安全）
            var added = 0;
            var devices = 0;
            var baseUri = new Uri(root);
            foreach (var href in files.Distinct())
            {
                var name = href[(href.LastIndexOf('/') + 1)..];
                if (name == deviceId + ".timerail.enc") continue;

                var full = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : new Uri(baseUri, href).ToString();

                byte[] blob;
                using (var getReq = new HttpRequestMessage(HttpMethod.Get, full))
                {
                    AddAuth(getReq, cfg);
                    using var getResp = await Http.SendAsync(getReq, ct);
                    if (!getResp.IsSuccessStatusCode) continue;
                    blob = await getResp.Content.ReadAsByteArrayAsync(ct);
                }

                byte[] decrypted;
                try
                {
                    decrypted = Decrypt(blob, cfg.Passphrase);
                }
                catch (CryptographicException)
                {
                    return new SyncResult(false, $"解密 {name} 失败：各台电脑的“同步密码”必须完全一致");
                }

                byte[] json;
                using (var ms2 = new MemoryStream(decrypted))
                using (var gs2 = new GZipStream(ms2, CompressionMode.Decompress))
                using (var outMs = new MemoryStream())
                {
                    gs2.CopyTo(outMs);
                    json = outMs.ToArray();
                }

                var other = System.Text.Json.JsonSerializer.Deserialize<ExportBundle>(json);
                if (other is null || other.Magic != "TimeRailExport") continue;
                var (a, _) = store.ImportBundle(other, DateTime.UtcNow);
                added += a;
                devices++;
            }

            return new SyncResult(true,
                $"同步完成：已上传本机 {bundle.Sessions.Count} 条会话；从 {devices} 台设备合并新增 {added} 条");
        }
        catch (OperationCanceledException)
        {
            return new SyncResult(false, "同步超时：无法连接 WebDAV 服务器（检查网络与地址）");
        }
        catch (HttpRequestException ex)
        {
            return new SyncResult(false, "网络错误：" + ex.Message);
        }
        catch (Exception ex)
        {
            return new SyncResult(false, "同步失败：" + ex.Message);
        }
    }

    private static async Task DavAsync(HttpMethod method, string url, SyncConfig cfg, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url);
            AddAuth(req, cfg);
            using var resp = await Http.SendAsync(req, ct);
        }
        catch
        {
            // MKCOL 失败不阻断（目录已存在/权限细节）
        }
    }

    private static void AddAuth(HttpRequestMessage req, SyncConfig cfg)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cfg.User}:{cfg.Password}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    // ---------- 加解密：magic(8) + nonce(12) + tag(16) + ciphertext ----------

    private static byte[] DeriveKey(string passphrase)
    {
        using var kdf = new Rfc2898DeriveBytes(passphrase, Encoding.UTF8.GetBytes("TimeRail.Sync.v1"), 100_000, HashAlgorithmName.SHA256);
        return kdf.GetBytes(32);
    }

    private static byte[] Encrypt(byte[] data, string passphrase)
    {
        var key = DeriveKey(passphrase);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, data, cipher, tag);
        var result = new byte[Magic.Length + 12 + 16 + cipher.Length];
        Magic.CopyTo(result, 0);
        nonce.CopyTo(result, Magic.Length);
        tag.CopyTo(result, Magic.Length + 12);
        cipher.CopyTo(result, Magic.Length + 28);
        return result;
    }

    private static byte[] Decrypt(byte[] blob, string passphrase)
    {
        if (blob.Length < Magic.Length + 28 || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new CryptographicException("数据包格式不符");
        var key = DeriveKey(passphrase);
        var nonce = blob.AsSpan(Magic.Length, 12).ToArray();
        var tag = blob.AsSpan(Magic.Length + 12, 16).ToArray();
        var cipher = blob.AsSpan(Magic.Length + 28).ToArray();
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    private static string Protect(string s) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? s)
    {
        if (s is null) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }
}
