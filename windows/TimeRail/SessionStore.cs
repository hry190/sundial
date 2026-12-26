using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace TimeRail;

/// <summary>
/// 本地 SQLite 存储（WAL 模式）。所有会话按 UUID 幂等写入，
/// 便于以后的双端同步（M4/M5）直接复用。
/// </summary>
public sealed class SessionStore
{
    /// <summary>用户上传封面的存放目录。</summary>
    public static readonly string CoversDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TimeRail", "covers");

    private readonly string _connectionString;

    public SessionStore(string dbPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        using var con = Open();
        con.Execute("PRAGMA journal_mode=WAL;");
        EnsureSchema(con);
        MigrateLegacyPathKeys(con); // v0.1 早期数据用的 exe 全路径 key，迁移到稳定 key（P0-4）
        MigrateProcessMerges(con);  // steamwebhelper 等子进程历史数据归并进宿主应用
    }

    private SqliteConnection Open()
    {
        var con = new SqliteConnection(_connectionString);
        con.Open();
        return con;
    }

    private static void EnsureSchema(SqliteConnection con)
    {
        con.Execute("""
            CREATE TABLE IF NOT EXISTS apps(
                app_key TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                is_game INTEGER NOT NULL DEFAULT 0,
                source TEXT NOT NULL DEFAULT 'auto',
                updated_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions(
                id TEXT PRIMARY KEY,
                app_key TEXT NOT NULL,
                exe_path TEXT,
                window_title TEXT,
                start_utc TEXT NOT NULL,
                end_utc TEXT NOT NULL,
                active_seconds REAL NOT NULL DEFAULT 0,
                idle_seconds REAL NOT NULL DEFAULT 0,
                schema_version INTEGER NOT NULL DEFAULT 1);
            CREATE INDEX IF NOT EXISTS idx_sessions_start ON sessions(start_utc);
            CREATE INDEX IF NOT EXISTS idx_sessions_app ON sessions(app_key);
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS categories(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                sort INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS app_category(
                app_key TEXT NOT NULL,
                category_id INTEGER NOT NULL,
                PRIMARY KEY(app_key, category_id));
            CREATE TABLE IF NOT EXISTS platform_snapshot(
                platform TEXT NOT NULL,
                account TEXT NOT NULL DEFAULT '',
                app_key TEXT NOT NULL,
                name TEXT NOT NULL,
                total_minutes INTEGER NOT NULL,
                recent_minutes INTEGER NOT NULL,
                last_played_utc TEXT,
                fetched_utc TEXT NOT NULL,
                PRIMARY KEY(platform, account, app_key));
            CREATE TABLE IF NOT EXISTS steam_accounts(
                steam_id TEXT PRIMARY KEY,
                key_enc TEXT NOT NULL,
                label TEXT,
                last_sync_utc TEXT);
            CREATE TABLE IF NOT EXISTS ignored_apps(
                kind TEXT NOT NULL,
                value TEXT NOT NULL,
                name TEXT NOT NULL DEFAULT '',
                created_utc TEXT NOT NULL,
                PRIMARY KEY(kind, value));
            CREATE TABLE IF NOT EXISTS auto_merges(
                proc_name TEXT PRIMARY KEY,
                target_key TEXT NOT NULL,
                target_name TEXT NOT NULL,
                created_utc TEXT NOT NULL);
            """);

        // 轻量迁移：为旧库补充新增列（列名是代码内置常量，可安全拼接）
        if (!HasColumn(con, "apps", "alias"))
            con.Execute("ALTER TABLE apps ADD COLUMN alias TEXT");
        if (!HasColumn(con, "apps", "cover_path"))
            con.Execute("ALTER TABLE apps ADD COLUMN cover_path TEXT");
        if (!HasColumn(con, "apps", "exe_path"))
            con.Execute("ALTER TABLE apps ADD COLUMN exe_path TEXT");
        if (!HasColumn(con, "sessions", "anomaly"))
            con.Execute("ALTER TABLE sessions ADD COLUMN anomaly INTEGER NOT NULL DEFAULT 0");
        if (!HasColumn(con, "apps", "is_favorite"))
            con.Execute("ALTER TABLE apps ADD COLUMN is_favorite INTEGER NOT NULL DEFAULT 0");
        if (!HasColumn(con, "apps", "is_hidden"))
            con.Execute("ALTER TABLE apps ADD COLUMN is_hidden INTEGER NOT NULL DEFAULT 0");
        if (!HasColumn(con, "sessions", "source_device"))
            con.Execute("ALTER TABLE sessions ADD COLUMN source_device TEXT");

        // 多账户迁移：旧版 platform_snapshot（主键无 account）重建为新结构
        if (!HasColumn(con, "platform_snapshot", "account"))
        {
            con.Execute("ALTER TABLE platform_snapshot RENAME TO platform_snapshot_legacy");
            con.Execute("""
                CREATE TABLE platform_snapshot(
                    platform TEXT NOT NULL,
                    account TEXT NOT NULL DEFAULT '',
                    app_key TEXT NOT NULL,
                    name TEXT NOT NULL,
                    total_minutes INTEGER NOT NULL,
                    recent_minutes INTEGER NOT NULL,
                    last_played_utc TEXT,
                    fetched_utc TEXT NOT NULL,
                    PRIMARY KEY(platform, account, app_key));
                """);
            con.Execute("""
                INSERT OR IGNORE INTO platform_snapshot(platform, account, app_key, name, total_minutes, recent_minutes, last_played_utc, fetched_utc)
                SELECT platform, COALESCE((SELECT value FROM meta WHERE key = 'steam_id'), 'legacy'),
                       app_key, name, total_minutes, recent_minutes, last_played_utc, fetched_utc
                FROM platform_snapshot_legacy
                """);
            con.Execute("DROP TABLE platform_snapshot_legacy");
        }
        // 旧版单账户 meta → 多账户表（有 Key 时自动迁移）
        con.Execute("""
            INSERT OR IGNORE INTO steam_accounts(steam_id, key_enc)
            SELECT (SELECT value FROM meta WHERE key = 'steam_id'), (SELECT value FROM meta WHERE key = 'steam_api_key_enc')
            WHERE (SELECT value FROM meta WHERE key = 'steam_id') IS NOT NULL
              AND (SELECT value FROM meta WHERE key = 'steam_api_key_enc') IS NOT NULL
            """);
    }

    /// <summary>
    /// 把 v0.1 早期 "exe:&lt;完整路径&gt;" 形式的 app_key 迁移为稳定键 proc:&lt;进程名&gt;:&lt;大小&gt;（P0-4）。
    /// </summary>
    private static void MigrateLegacyPathKeys(SqliteConnection con)
    {
        var rows = con.Query(
            "SELECT DISTINCT app_key, exe_path FROM sessions WHERE app_key LIKE 'exe:%' AND exe_path IS NOT NULL",
            r => (OldKey: r.GetString(0), Path: r.GetString(1)));

        foreach (var (oldKey, path) in rows)
        {
            var newKey = AppKeys.FromExePath(path);
            if (newKey == oldKey) continue;

            con.Execute("UPDATE sessions SET app_key = $n WHERE app_key = $o",
                new() { ["$n"] = newKey, ["$o"] = oldKey });
            // 主键可能已存在同键行（覆盖封面/别名那行），IGNORE 保留既有行，稍后清理孤儿
            con.Execute("UPDATE OR IGNORE apps SET app_key = $n, updated_utc = $u WHERE app_key = $o",
                new() { ["$n"] = newKey, ["$u"] = DateTime.UtcNow.ToString("O"), ["$o"] = oldKey });
            con.Execute(
                "DELETE FROM apps WHERE app_key = $o AND NOT EXISTS (SELECT 1 FROM sessions WHERE app_key = $o)",
                new() { ["$o"] = oldKey });
        }
    }

    private static bool HasColumn(SqliteConnection con, string table, string column)
    {
        var rows = con.Query(
            $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'",
            r => r.GetInt64(0));
        return rows.Count > 0 && rows[0] > 0;
    }

    public void UpsertApp(string appKey, string name, string? exePath = null)
    {
        using var con = Open();
        con.Execute(
            "INSERT INTO apps(app_key, name, exe_path, updated_utc) VALUES($k, $n, $e, $u) " +
            "ON CONFLICT(app_key) DO UPDATE SET updated_utc = excluded.updated_utc, " +
            "exe_path = COALESCE($e, exe_path)",
            new() { ["$k"] = appKey, ["$n"] = name, ["$e"] = (object?)exePath ?? DBNull.Value, ["$u"] = DateTime.UtcNow.ToString("O") });
    }

    public void UpsertSession(ActiveSession s, DateTime endUtc)
    {
        // 系统时间被手动改动/时区跳变的兜底校验（P0-2）
        if (endUtc < s.StartUtc) endUtc = s.StartUtc;
        // 超长且无空闲切分的会话标记为异常，展示层可过滤（P0-2）
        var anomaly = (endUtc - s.StartUtc).TotalHours > 4 && s.IdleSeconds == 0 ? 1 : 0;

        using var con = Open();
        con.Execute(
            """
            INSERT OR REPLACE INTO sessions(id, app_key, exe_path, window_title, start_utc, end_utc,
                                            active_seconds, idle_seconds, anomaly, schema_version, source_device)
            VALUES($id, $app, $exe, $title, $start, $end, $act, $idle, $anomaly, 1, $dev)
            """,
            new()
            {
                ["$id"] = s.SessionId,
                ["$app"] = s.AppKey,
                ["$exe"] = s.ExePath,
                ["$title"] = s.Title,
                ["$start"] = s.StartUtc.ToString("O"),
                ["$end"] = endUtc.ToString("O"),
                ["$act"] = s.ActiveSeconds,
                ["$idle"] = s.IdleSeconds,
                ["$anomaly"] = anomaly,
                ["$dev"] = s.SourceDevice,
            });
    }

    // ---------- 库列表 ----------

    public List<StatRow> GetStats()
    {
        using var con = Open();
        var sql = new StringBuilder(
            """
            SELECT COALESCE(a.name, s.app_key) AS name,
                   SUM(s.active_seconds) AS total,
                   MAX(s.end_utc) AS last_utc,
                   s.app_key AS app_key,
                   a.cover_path AS cover,
                   a.is_favorite AS fav,
                   COALESCE(a.exe_path,
                       (SELECT s2.exe_path FROM sessions s2
                        WHERE s2.app_key = s.app_key AND s2.exe_path IS NOT NULL
                        ORDER BY s2.start_utc DESC LIMIT 1)) AS exe
            FROM sessions s LEFT JOIN apps a ON a.app_key = s.app_key
            WHERE COALESCE(a.is_hidden, 0) = 0
            GROUP BY s.app_key
            """);

        var result = new Dictionary<string, StatRow>();
        con.Query(sql.ToString(), r =>
        {
            var total = r.GetDouble(1);
            var last = DateTime.TryParse(r.GetString(2), out var t) ? t.ToLocalTime() : DateTime.MinValue;
            var cover = r.IsDBNull(4) ? null : r.GetString(4);
            var exe = r.IsDBNull(6) ? null : r.GetString(6);
            var row = new StatRow(
                r.GetString(3),
                r.GetString(0),
                FormatDuration(total),
                last == DateTime.MinValue ? "-" : last.ToString("MM-dd HH:mm"),
                LoadCover(cover) ?? SteamArt.Icon(r.GetString(3)) ?? SteamArt.Load(r.GetString(3), hero: false) ?? LoadFileIcon(exe),
                r.GetInt64(5) != 0,
                total);
            result[row.AppKey] = row;
            return 0;
        });

        // Steam 官方时长快照合并（L1 数据，多账户求和；含暂无本地会话的 Steam 游戏）
        con.Query(
            """
            SELECT p.app_key, COALESCE(a.name, p.name) AS name,
                   SUM(p.total_minutes) AS total_minutes,
                   MAX(p.last_played_utc) AS last_played,
                   COALESCE(a.is_favorite, 0) AS fav, a.cover_path
            FROM platform_snapshot p
            LEFT JOIN apps a ON a.app_key = p.app_key
            WHERE p.platform = 'steam' AND COALESCE(a.is_hidden, 0) = 0
            GROUP BY p.app_key
            """,
            r =>
            {
                var key = r.GetString(0);
                var seconds = r.GetDouble(2) * 60.0;
                var lastRaw = r.IsDBNull(3) ? null : r.GetString(3);
                var lastPlayed = DateTime.TryParse(lastRaw, out var lp) ? lp.ToLocalTime() : DateTime.MinValue;
                var fav = r.GetInt64(4) != 0;
                var cover = r.IsDBNull(5) ? null : r.GetString(5);
                if (result.TryGetValue(key, out var existing))
                {
                    // 同一游戏：官方总时长与本地会话取较大者参与排序
                    result[key] = existing with { SortSeconds = Math.Max(existing.SortSeconds, seconds) };
                }
                else
                {
                    result[key] = new StatRow(
                        key,
                        r.GetString(1),
                        FormatDuration(seconds),
                        lastPlayed == DateTime.MinValue ? "-" : lastPlayed.ToString("yyyy-MM-dd"),
                        LoadCover(cover) ?? SteamArt.Icon(key) ?? SteamArt.Load(key, hero: false),
                        fav,
                        seconds);
                }
                return 0;
            });

        // 手动添加的条目（暂无会话与官方数据：仍显示在列表，运行后开始累计）
        con.Query(
            "SELECT app_key, name, exe_path, cover_path, COALESCE(is_favorite, 0), COALESCE(is_hidden, 0) " +
            "FROM apps WHERE exe_path IS NOT NULL",
            r =>
            {
                var key = r.GetString(0);
                if (r.GetInt64(5) != 0 || result.ContainsKey(key)) return 0;
                var exe = r.GetString(2);
                var cover = r.IsDBNull(3) ? null : r.GetString(3);
                result[key] = new StatRow(
                    key,
                    r.GetString(1),
                    FormatDuration(0),
                    "-",
                    LoadCover(cover) ?? LoadFileIcon(exe),
                    r.GetInt64(4) != 0,
                    0);
                return 0;
            });

        return result.Values.OrderByDescending(r => r.SortSeconds).ToList();
    }

    /// <summary>手动添加游戏：建立（或更新）应用条目；之后运行该 exe 会按 exe_path 锚定到这条记录。</summary>
    public void AddManualApp(string appKey, string name, string exePath)
    {
        using var con = Open();
        con.Execute(
            """
            INSERT INTO apps(app_key, name, exe_path, source, updated_utc)
            VALUES($k, $n, $e, 'manual', $u)
            ON CONFLICT(app_key) DO UPDATE SET
                name = excluded.name,
                exe_path = excluded.exe_path,
                source = 'manual',
                is_hidden = 0,
                updated_utc = excluded.updated_utc
            """,
            new() { ["$k"] = appKey, ["$n"] = name, ["$e"] = exePath, ["$u"] = DateTime.UtcNow.ToString("O") });
    }

    // ---------- 永久删除（黑名单）：除非用户主动加入，否则不再自动计入 ----------

    public List<IgnoredAppRow> GetIgnoredApps()
    {
        using var con = Open();
        return con.Query(
            "SELECT kind, value, name FROM ignored_apps ORDER BY created_utc DESC",
            r => new IgnoredAppRow(r.GetString(0), r.GetString(1), r.GetString(2)));
    }

    public (HashSet<string> Procs, HashSet<string> Keys) GetIgnoredSets()
    {
        var procs = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using var con = Open();
        foreach (var (kind, value) in con.Query(
                     "SELECT kind, value FROM ignored_apps",
                     r => (r.GetString(0), r.GetString(1))))
        {
            if (kind == "proc") procs.Add(value);
            else keys.Add(value);
        }
        return (procs, keys);
    }

    public void RemoveIgnored(string kind, string value)
    {
        using var con = Open();
        con.Execute("DELETE FROM ignored_apps WHERE kind = $k AND value = $v",
            new() { ["$k"] = kind, ["$v"] = value });
    }

    /// <summary>永久删除一个条目：删光它的记录并拉黑，之后不再自动计入（除非用户主动添加/恢复）。</summary>
    public void PermanentlyDeleteApp(string appKey, string name)
    {
        using var con = Open();
        con.Execute("DELETE FROM sessions WHERE app_key = $k", new() { ["$k"] = appKey });
        con.Execute("DELETE FROM app_category WHERE app_key = $k", new() { ["$k"] = appKey });
        con.Execute("DELETE FROM platform_snapshot WHERE app_key = $k", new() { ["$k"] = appKey });
        con.Execute("DELETE FROM apps WHERE app_key = $k", new() { ["$k"] = appKey });

        var now = DateTime.UtcNow.ToString("O");
        if (appKey.StartsWith("proc:", StringComparison.Ordinal))
        {
            // proc 键按 exe 文件名拉黑：游戏更新换键/换路径后同样不会再被计入
            var rest = appKey.Substring(5);
            var nameEnd = rest.LastIndexOf(':');
            var exeName = (nameEnd > 0 ? rest[..nameEnd] : rest).ToLowerInvariant();
            if (exeName.Length > 0)
                con.Execute(
                    "INSERT OR IGNORE INTO ignored_apps(kind, value, name, created_utc) VALUES('proc', $v, $n, $u)",
                    new() { ["$v"] = exeName, ["$n"] = name, ["$u"] = now });
        }
        else
        {
            // Steam 等平台键与其他键：按完整键拉黑（同步时也会跳过）
            con.Execute(
                "INSERT OR IGNORE INTO ignored_apps(kind, value, name, created_utc) VALUES('key', $v, $n, $u)",
                new() { ["$v"] = appKey, ["$n"] = name, ["$u"] = now });
        }
    }

    /// <summary>用户手动添加程序时解除对它的拉黑（主动加入优先于永久删除）。</summary>
    public void RestoreIgnoredForExe(string exePath, string appKey)
    {
        using var con = Open();
        con.Execute("DELETE FROM ignored_apps WHERE kind = 'proc' AND value = $v",
            new() { ["$v"] = Path.GetFileName(exePath).ToLowerInvariant() });
        con.Execute("DELETE FROM ignored_apps WHERE kind = 'key' AND value = $k",
            new() { ["$k"] = appKey });
    }

    // ---------- 自动归并的子程序（同目录宿主/同目录应用 → 归到宿主名下） ----------

    public Dictionary<string, (string Key, string Name)> GetAutoMerges()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        using var con = Open();
        foreach (var (p, k, n) in con.Query(
                     "SELECT proc_name, target_key, target_name FROM auto_merges",
                     r => (r.GetString(0), r.GetString(1), r.GetString(2))))
            result[p] = (k, n);
        return result;
    }

    public void AddAutoMerge(string procName, string targetKey, string targetName)
    {
        using var con = Open();
        con.Execute(
            "INSERT OR REPLACE INTO auto_merges(proc_name, target_key, target_name, created_utc) VALUES($p, $k, $n, $u)",
            new() { ["$p"] = procName, ["$k"] = targetKey, ["$n"] = targetName, ["$u"] = DateTime.UtcNow.ToString("O") });
    }

    public void RemoveAutoMerge(string procName)
    {
        using var con = Open();
        con.Execute("DELETE FROM auto_merges WHERE proc_name = $p", new() { ["$p"] = procName });
    }

    public bool HasSessions(string appKey)
    {
        using var con = Open();
        var rows = con.Query("SELECT COUNT(*) FROM sessions WHERE app_key = $k",
            r => r.GetInt64(0), new() { ["$k"] = appKey });
        return rows.Count > 0 && rows[0] > 0;
    }

    /// <summary>在指定目录里找已被记录的已有应用（用于同目录兜底归并）；找不到返回 null。</summary>
    public string? FindExeByDirectory(string directory, string excludeKey)
    {
        using var con = Open();
        var candidates = con.Query(
            "SELECT exe_path FROM apps WHERE exe_path IS NOT NULL AND exe_path <> '' " +
            "UNION SELECT exe_path FROM sessions WHERE exe_path IS NOT NULL AND exe_path <> ''",
            r => r.GetString(0));
        foreach (var p in candidates)
        {
            try
            {
                if (!string.Equals(Path.GetDirectoryName(p), directory, StringComparison.OrdinalIgnoreCase)) continue;
                var key = FindKeyByExePath(p);
                if (key is not null && key != excludeKey) return p;
            }
            catch
            {
                // 忽略个别损坏路径
            }
        }
        return null;
    }

    // ---------- 多电脑同步（导出 / 导入合并） ----------

    /// <summary>本机设备 ID（首次调用时生成并保存）。</summary>
    public string GetDeviceId()
    {
        var id = GetMeta("device_id");
        if (!string.IsNullOrEmpty(id)) return id;
        id = Guid.NewGuid().ToString("N");
        SetMeta("device_id", id);
        return id;
    }

    /// <summary>导出本机全部会话 / 应用信息 / 分类归属，用于在另一台电脑导入合并。</summary>
    public ExportBundle ExportBundle(DateTime nowUtc)
    {
        using var con = Open();
        var sessions = con.Query(
            "SELECT id, app_key, exe_path, start_utc, end_utc, active_seconds, idle_seconds, source_device FROM sessions ORDER BY start_utc",
            r => new ExportSession(
                r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetDouble(5),
                r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetString(7)));
        var apps = con.Query(
            "SELECT app_key, name, exe_path FROM apps",
            r => new ExportApp(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        var categories = con.Query("SELECT name FROM categories", r => new ExportCategory(r.GetString(0)));
        var appCategories = con.Query(
            "SELECT ac.app_key, c.name FROM app_category ac JOIN categories c ON c.id = ac.category_id",
            r => new ExportAppCategory(r.GetString(0), r.GetString(1)));

        return new ExportBundle("TimeRailExport", 1, nowUtc.ToString("O"), GetDeviceId(),
            Environment.MachineName, sessions, apps, categories, appCategories);
    }

    /// <summary>
    /// 导入另一台设备的导出文件并合并：
    /// - 会话按 UUID 幂等去重（重复导入不会重复计时）；
    /// - 同一应用的会话归并到同一 app_key（先按 exe 路径锚定本机已有条目，其次沿用原 key）→ 时长自动相加；
    /// - 分类按名称对齐（不同设备的分类 id 无关）；应用显示名不覆盖本机已有改名。
    /// </summary>
    public (int Added, int Total) ImportBundle(ExportBundle bundle, DateTime nowUtc)
    {
        using var con = Open();
        var now = nowUtc.ToString("O");

        foreach (var app in bundle.Apps)
        {
            con.Execute(
                "INSERT INTO apps(app_key, name, exe_path, source, updated_utc) VALUES($k, $n, $e, 'imported', $u) " +
                "ON CONFLICT(app_key) DO NOTHING",
                new()
                {
                    ["$k"] = app.AppKey,
                    ["$n"] = app.Name,
                    ["$e"] = (object?)app.ExePath ?? DBNull.Value,
                    ["$u"] = now,
                });
        }

        // 分类按名称对齐
        var catIds = new Dictionary<string, long>();
        foreach (var c in bundle.Categories)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) continue;
            var found = con.Query("SELECT id FROM categories WHERE name = $n",
                r => r.GetInt64(0), new() { ["$n"] = c.Name });
            if (found.Count > 0)
            {
                catIds[c.Name] = found[0];
                continue;
            }
            con.Execute("INSERT INTO categories(name, created_utc) VALUES($n, $u)",
                new() { ["$n"] = c.Name, ["$u"] = now });
            catIds[c.Name] = con.Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        }

        var exeByApp = new Dictionary<string, string>();
        foreach (var app in bundle.Apps)
            if (!string.IsNullOrEmpty(app.ExePath)) exeByApp[app.AppKey] = app.ExePath!;

        string ResolveKey(string appKey, string? exePath)
        {
            if (!string.IsNullOrEmpty(exePath) && FindKeyByExePath(exePath) is { } localKey) return localKey;
            return appKey;
        }

        var added = 0;
        foreach (var s in bundle.Sessions)
        {
            var key = ResolveKey(s.AppKey, s.ExePath);
            added += con.Execute(
                """
                INSERT OR IGNORE INTO sessions(id, app_key, exe_path, window_title, start_utc, end_utc,
                                               active_seconds, idle_seconds, anomaly, schema_version, source_device)
                VALUES($id, $app, $exe, '', $start, $end, $act, $idle, 0, 1, $dev)
                """,
                new()
                {
                    ["$id"] = s.Id,
                    ["$app"] = key,
                    ["$exe"] = (object?)s.ExePath ?? DBNull.Value,
                    ["$start"] = s.StartUtc,
                    ["$end"] = s.EndUtc,
                    ["$act"] = s.ActiveSeconds,
                    ["$idle"] = s.IdleSeconds,
                    ["$dev"] = (object?)s.SourceDevice ?? DBNull.Value,
                });
        }

        foreach (var ac in bundle.AppCategories)
        {
            if (!catIds.TryGetValue(ac.Category, out var cid)) continue;
            exeByApp.TryGetValue(ac.AppKey, out var exe);
            var key = ResolveKey(ac.AppKey, exe);
            con.Execute("INSERT OR IGNORE INTO app_category(app_key, category_id) VALUES($k, $c)",
                new() { ["$k"] = key, ["$c"] = cid });
        }

        return (added, bundle.Sessions.Count);
    }

    // ---------- 平台官方时长快照（L1，Steam 等，支持多账户） ----------

    /// <summary>Steam Playtest 测试条目（名称含 Playtest）不进入时长列表。</summary>
    private static bool IsPlaytestName(string name) =>
        name.Contains("playtest", StringComparison.OrdinalIgnoreCase);

    /// <summary>写入某 Steam 账户的官方时长快照（先清该账户旧快照），并为游戏建立应用条目。</summary>
    public void UpsertSteamGames(List<SteamGame> games, string account, DateTime fetchedUtc)
    {
        using var con = Open();
        con.Execute("DELETE FROM platform_snapshot WHERE platform = 'steam' AND account = $a",
            new() { ["$a"] = account });
        // 清理历史遗留的 Playtest 条目（不进列表与“已移除”清单；有本地会话的保留）
        con.Execute(
            "DELETE FROM app_category WHERE app_key IN " +
            "(SELECT app_key FROM apps WHERE app_key LIKE 'steam:%' AND lower(name) LIKE '%playtest%')");
        con.Execute(
            "DELETE FROM apps WHERE app_key LIKE 'steam:%' AND lower(name) LIKE '%playtest%' " +
            "AND NOT EXISTS (SELECT 1 FROM sessions s WHERE s.app_key = apps.app_key)");

        foreach (var g in games)
        {
            if (IsPlaytestName(g.Name)) continue;
            var key = $"steam:{g.AppId}";
            // 已被“永久删除”的 Steam 游戏不再自动加入（除非用户在设置里恢复）
            var ignored = con.Query(
                "SELECT COUNT(*) FROM ignored_apps WHERE kind = 'key' AND value = $k",
                r => r.GetInt64(0), new() { ["$k"] = key });
            if (ignored.Count > 0 && ignored[0] > 0) continue;
            var lastIso = g.LastPlayedUnix is long u && u > 0
                ? DateTimeOffset.FromUnixTimeSeconds(u).UtcDateTime.ToString("O")
                : (string?)null;
            con.Execute(
                """
                INSERT OR REPLACE INTO platform_snapshot(platform, account, app_key, name, total_minutes, recent_minutes, last_played_utc, fetched_utc)
                VALUES('steam', $a, $k, $n, $t, $r, $l, $f)
                """,
                new()
                {
                    ["$a"] = account,
                    ["$k"] = key,
                    ["$n"] = g.Name,
                    ["$t"] = g.TotalMinutes,
                    ["$r"] = g.TwoWeekMinutes,
                    ["$l"] = (object?)lastIso ?? DBNull.Value,
                    ["$f"] = fetchedUtc.ToString("O"),
                });
            con.Execute(
                "INSERT INTO apps(app_key, name, is_game, source, updated_utc) VALUES($k, $n, 1, 'steam', $u) " +
                "ON CONFLICT(app_key) DO NOTHING",
                new() { ["$k"] = key, ["$n"] = g.Name, ["$u"] = fetchedUtc.ToString("O") });
        }
    }

    /// <summary>聚合查询某游戏的官方快照（多账户求和）。</summary>
    public SnapshotRow? GetSnapshot(string appKey)
    {
        using var con = Open();
        var rows = con.Query(
            """
            SELECT SUM(total_minutes), COALESCE(SUM(recent_minutes), 0), MAX(last_played_utc), MAX(fetched_utc)
            FROM platform_snapshot WHERE app_key = $k GROUP BY app_key
            """,
            r =>
            {
                var lastPlayed = r.IsDBNull(2) ? (DateTime?)null : DateTime.Parse(r.GetString(2)).ToUniversalTime();
                var fetched = DateTime.Parse(r.GetString(3)).ToUniversalTime();
                return new SnapshotRow(r.GetDouble(0), r.GetInt64(1), lastPlayed, fetched);
            },
            new() { ["$k"] = appKey });
        return rows.Count > 0 ? rows[0] : null;
    }

    // ---------- Steam 账户（多账户） ----------

    public List<SteamAccountRow> GetSteamAccounts()
    {
        using var con = Open();
        return con.Query(
            "SELECT steam_id, label, key_enc, last_sync_utc FROM steam_accounts ORDER BY last_sync_utc DESC",
            r => new SteamAccountRow(
                r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? (DateTime?)null : DateTime.Parse(r.GetString(3)).ToUniversalTime()));
    }

    public void UpsertSteamAccount(string steamId, string keyEnc)
    {
        using var con = Open();
        con.Execute(
            "INSERT INTO steam_accounts(steam_id, key_enc) VALUES($s, $k) " +
            "ON CONFLICT(steam_id) DO UPDATE SET key_enc = excluded.key_enc",
            new() { ["$s"] = steamId, ["$k"] = keyEnc });
    }

    public void SetSteamAccountSynced(string steamId, DateTime utc)
    {
        using var con = Open();
        con.Execute("UPDATE steam_accounts SET last_sync_utc = $t WHERE steam_id = $s",
            new() { ["$t"] = utc.ToString("O"), ["$s"] = steamId });
    }

    public void RemoveSteamAccount(string steamId)
    {
        using var con = Open();
        con.Execute("DELETE FROM platform_snapshot WHERE platform = 'steam' AND account = $s",
            new() { ["$s"] = steamId });
        con.Execute("DELETE FROM steam_accounts WHERE steam_id = $s", new() { ["$s"] = steamId });
    }

    /// <summary>
    /// 进程归并迁移：把 steamwebhelper.exe / steam.exe（带大小后缀）的历史会话与条目
    /// 合并到统一键 proc:steam.exe（PlanMerge.Map 驱动，幂等可重复执行）。
    /// </summary>
    private static void MigrateProcessMerges(SqliteConnection con)
    {
        foreach (var (procName, (canonicalKey, canonicalName)) in ProcessMerge.Map)
        {
            var pattern = $"proc:{procName}:%";
            con.Execute("UPDATE sessions SET app_key = $k WHERE app_key LIKE $p",
                new() { ["$k"] = canonicalKey, ["$p"] = pattern });
            con.Execute(
                "UPDATE OR IGNORE apps SET app_key = $k, name = $n, exe_path = NULL, updated_utc = $u WHERE app_key LIKE $p",
                new()
                {
                    ["$k"] = canonicalKey,
                    ["$n"] = canonicalName,
                    ["$u"] = DateTime.UtcNow.ToString("O"),
                    ["$p"] = pattern,
                });
            con.Execute(
                "DELETE FROM apps WHERE app_key LIKE $p AND NOT EXISTS (SELECT 1 FROM sessions WHERE app_key = apps.app_key)",
                new() { ["$p"] = pattern });
            // 归一化已有统一键行的名称（可能是旧的 "steam"/"steamwebhelper"）
            con.Execute("UPDATE apps SET name = $n WHERE app_key = $k",
                new() { ["$k"] = canonicalKey, ["$n"] = canonicalName });
        }
    }

    /// <summary>Steam 风格：总时长按 0.1 小时粒度显示，不出现分秒。</summary>
    internal static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "0 小时";
        var hours = Math.Max(0.1, Math.Round(TimeSpan.FromSeconds(seconds).TotalHours, 1, MidpointRounding.AwayFromZero));
        return $"{hours:0.0} 小时";
    }

    /// <summary>从磁盘加载封面图；失败或缺失返回 null。</summary>
    internal static ImageSource? LoadCover(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = 640; // 限制解码尺寸，省内存
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // exe 图标缓存（路径 → 图标，null 也缓存避免反复试探）
    private static readonly Dictionary<string, ImageSource?> IconCache = new();

    /// <summary>提取程序的资源管理器图标（文件管理器里看到的那个），失败返回 null。</summary>
    internal static ImageSource? LoadFileIcon(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        if (IconCache.TryGetValue(path, out var cached)) return cached;

        ImageSource? icon = null;
        try
        {
            icon = NativeMethods.GetFileIconImage(path);
        }
        catch
        {
            icon = null;
        }
        IconCache[path] = icon;
        return icon;
    }

    // ---------- 自定义分类（R8） ----------

    public List<CategoryRow> GetCategories()
    {
        using var con = Open();
        return con.Query(
            """
            SELECT c.id, c.name,
                   (SELECT COUNT(*) FROM app_category ac JOIN apps a ON a.app_key = ac.app_key
                    WHERE ac.category_id = c.id AND COALESCE(a.is_hidden, 0) = 0) AS cnt
            FROM categories c
            ORDER BY c.sort, c.id
            """,
            r => new CategoryRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2)));
    }

    public bool CategoryExists(string name)
    {
        using var con = Open();
        var rows = con.Query(
            "SELECT COUNT(*) FROM categories WHERE name = $n",
            r => r.GetInt64(0), new() { ["$n"] = name });
        return rows.Count > 0 && rows[0] > 0;
    }

    public long CreateCategory(string name)
    {
        using var con = Open();
        con.Execute("INSERT INTO categories(name, created_utc) VALUES($n, $u)",
            new() { ["$n"] = name, ["$u"] = DateTime.UtcNow.ToString("O") });
        return con.Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
    }

    public void RenameCategory(long id, string name)
    {
        using var con = Open();
        con.Execute("UPDATE categories SET name = $n WHERE id = $i",
            new() { ["$n"] = name, ["$i"] = id });
    }

    public void DeleteCategory(long id)
    {
        using var con = Open();
        con.Execute("DELETE FROM app_category WHERE category_id = $i", new() { ["$i"] = id });
        con.Execute("DELETE FROM categories WHERE id = $i", new() { ["$i"] = id });
    }

    public List<string> GetAppKeysInCategory(long categoryId)
    {
        using var con = Open();
        return con.Query(
            "SELECT app_key FROM app_category WHERE category_id = $i",
            r => r.GetString(0), new() { ["$i"] = categoryId });
    }

    public List<long> GetAppCategoryIds(string appKey)
    {
        using var con = Open();
        return con.Query(
            "SELECT category_id FROM app_category WHERE app_key = $k",
            r => r.GetInt64(0), new() { ["$k"] = appKey });
    }

    /// <summary>整体替换一个应用的分类归属（多选）。</summary>
    public void SetAppCategories(string appKey, IReadOnlyList<long> categoryIds)
    {
        using var con = Open();
        con.Execute("DELETE FROM app_category WHERE app_key = $k", new() { ["$k"] = appKey });
        foreach (var id in categoryIds)
            con.Execute("INSERT OR IGNORE INTO app_category(app_key, category_id) VALUES($k, $i)",
                new() { ["$k"] = appKey, ["$i"] = id });
    }

    // ---------- 详情页 ----------

    /// <summary>按 exe 路径找已有 app 键（P0-4 锚定：游戏更新改变文件大小后仍归并为同一应用）。</summary>
    public string? FindKeyByExePath(string exePath)
    {
        using var con = Open();
        var rows = con.Query(
            "SELECT app_key FROM apps WHERE exe_path = $p LIMIT 1",
            r => r.GetString(0),
            new() { ["$p"] = exePath });
        return rows.Count > 0 ? rows[0] : null;
    }

    public AppInfo? GetAppInfo(string appKey)
    {
        using var con = Open();
        var rows = con.Query(
            """
            SELECT name, is_game, cover_path,
                   COALESCE(a.exe_path,
                       (SELECT s2.exe_path FROM sessions s2
                        WHERE s2.app_key = a.app_key AND s2.exe_path IS NOT NULL
                        ORDER BY s2.start_utc DESC LIMIT 1)) AS exe_path,
                   is_favorite
            FROM apps a WHERE app_key = $k
            """,
            r => new AppInfo(
                appKey,
                r.GetString(0),
                r.GetInt64(1) != 0,
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetInt64(4) != 0),
            new() { ["$k"] = appKey });
        return rows.Count > 0 ? rows[0] : null;
    }

    public void SetFavorite(string appKey, bool favorite)
    {
        using var con = Open();
        con.Execute(
            "UPDATE apps SET is_favorite = $f, updated_utc = $u WHERE app_key = $k",
            new() { ["$f"] = favorite ? 1 : 0, ["$u"] = DateTime.UtcNow.ToString("O"), ["$k"] = appKey });
    }

    /// <summary>从列表移除（隐藏，可恢复）：数据保留，仅不再显示。</summary>
    public void SetAppHidden(string appKey, bool hidden)
    {
        using var con = Open();
        con.Execute(
            "UPDATE apps SET is_hidden = $h, updated_utc = $u WHERE app_key = $k",
            new() { ["$h"] = hidden ? 1 : 0, ["$u"] = DateTime.UtcNow.ToString("O"), ["$k"] = appKey });
    }

    public List<(string AppKey, string Name)> GetHiddenApps()
    {
        using var con = Open();
        return con.Query(
            "SELECT app_key, name FROM apps WHERE is_hidden = 1 ORDER BY name COLLATE NOCASE",
            r => (r.GetString(0), r.GetString(1)));
    }

    // ---------- 通用键值设置 ----------

    public string? GetMeta(string key)
    {
        using var con = Open();
        var rows = con.Query(
            "SELECT value FROM meta WHERE key = $k",
            r => r.GetString(0), new() { ["$k"] = key });
        return rows.Count > 0 ? rows[0] : null;
    }

    public void SetMeta(string key, string value)
    {
        using var con = Open();
        con.Execute("INSERT OR REPLACE INTO meta(key, value) VALUES($k, $v)",
            new() { ["$k"] = key, ["$v"] = value });
    }

    public List<AppSessionRow> GetAppSessions(string appKey)
    {
        using var con = Open();
        return con.Query(
            "SELECT start_utc, active_seconds FROM sessions WHERE app_key = $k ORDER BY start_utc",
            r => new AppSessionRow(DateTime.Parse(r.GetString(0)), r.GetDouble(1)),
            new() { ["$k"] = appKey });
    }

    /// <summary>按天聚合的游玩记录（近 N 天，倒序）。</summary>
    public List<DailyPlayRow> GetDailyPlay(string appKey, int maxDays)
    {
        var byDay = new SortedDictionary<DateTime, double>();
        foreach (var s in GetAppSessions(appKey))
        {
            var day = s.StartUtc.ToLocalTime().Date;
            byDay.TryGetValue(day, out var seconds);
            byDay[day] = seconds + s.ActiveSeconds;
        }

        return byDay
            .OrderByDescending(kv => kv.Key)
            .Take(maxDays)
            .Select(kv => new DailyPlayRow(
                kv.Key.ToString("yyyy-MM-dd"),
                FormatDuration(kv.Value)))
            .ToList();
    }

    public void RenameApp(string appKey, string name)
    {
        using var con = Open();
        con.Execute(
            "UPDATE apps SET name = $n, source = 'manual', updated_utc = $u WHERE app_key = $k",
            new() { ["$n"] = name, ["$u"] = DateTime.UtcNow.ToString("O"), ["$k"] = appKey });
    }

    public void SetIsGame(string appKey, bool isGame)
    {
        using var con = Open();
        con.Execute(
            "UPDATE apps SET is_game = $g, updated_utc = $u WHERE app_key = $k",
            new() { ["$g"] = isGame ? 1 : 0, ["$u"] = DateTime.UtcNow.ToString("O"), ["$k"] = appKey });
    }

    public void SetCover(string appKey, string? coverPath)
    {
        using var con = Open();
        con.Execute(
            "UPDATE apps SET cover_path = $c, updated_utc = $u WHERE app_key = $k",
            new() { ["$c"] = (object?)coverPath ?? DBNull.Value, ["$u"] = DateTime.UtcNow.ToString("O"), ["$k"] = appKey });
    }
}

/// <summary>仪表盘一行统计数据。</summary>
public sealed record StatRow(
    string AppKey,
    string Name,
    string DurationText,
    string LastUsedText,
    ImageSource? ThumbImage,
    bool IsFavorite,
    double SortSeconds);

/// <summary>用户自定义分类（含已归入应用数）。</summary>
public sealed record CategoryRow(long Id, string Name, long Count);

/// <summary>应用元信息（详情页）。</summary>
public sealed record AppInfo(string AppKey, string Name, bool IsGame, string? CoverPath,
    string? ExePath, bool IsFavorite);

/// <summary>平台官方时长快照（Steam 等，L1 数据）。</summary>
public sealed record SnapshotRow(double TotalMinutes, long RecentMinutes, DateTime? LastPlayedUtc, DateTime FetchedUtc);

/// <summary>已添加的 Steam 账户。</summary>
public sealed record SteamAccountRow(string SteamId, string? Label, string KeyEnc, DateTime? LastSyncUtc);

/// <summary>永久删除黑名单条目（kind=proc 按 exe 文件名；kind=key 按完整应用键）。</summary>
public sealed record IgnoredAppRow(string Kind, string Value, string Name);

/// <summary>自动归并的子程序规则（procName 的时间计入 TargetName 名下）。</summary>
public sealed record AutoMergeRow(string ProcName, string TargetKey, string TargetName);

/// <summary>导出/导入的数据包（多电脑同步）。</summary>
public sealed record ExportSession(string Id, string AppKey, string? ExePath, string StartUtc, string EndUtc,
    double ActiveSeconds, double IdleSeconds, string? SourceDevice);

public sealed record ExportApp(string AppKey, string Name, string? ExePath);

public sealed record ExportCategory(string Name);

public sealed record ExportAppCategory(string AppKey, string Category);

public sealed record ExportBundle(string Magic, int Version, string ExportedUtc, string DeviceId, string DeviceName,
    List<ExportSession> Sessions, List<ExportApp> Apps, List<ExportCategory> Categories,
    List<ExportAppCategory> AppCategories);

/// <summary>单个会话（详情页统计用）。</summary>
public sealed record AppSessionRow(DateTime StartUtc, double ActiveSeconds);

/// <summary>按天聚合的游玩记录。</summary>
public sealed record DailyPlayRow(string DateText, string DurationText);

internal static class SqliteExtensions
{
    public static int Execute(this SqliteConnection con, string sql, Dictionary<string, object?>? args = null)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        AddArgs(cmd, args);
        return cmd.ExecuteNonQuery();
    }

    public static List<T> Query<T>(this SqliteConnection con, string sql, Func<SqliteDataReader, T> map,
        Dictionary<string, object?>? args = null)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        AddArgs(cmd, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private static void AddArgs(SqliteCommand cmd, Dictionary<string, object?>? args)
    {
        if (args is null) return;
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
    }
}
