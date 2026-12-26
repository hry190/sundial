using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace TimeRail;

/// <summary>
/// 本地 SQLite 存储（WAL 模式）。所有会话按 UUID 幂等写入，
/// 便于以后的双端同步（M4/M5）直接复用。
/// </summary>
public sealed class SessionStore
{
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
            """);
    }

    public void UpsertApp(string appKey, string name)
    {
        using var con = Open();
        con.Execute(
            "INSERT INTO apps(app_key, name, updated_utc) VALUES($k, $n, $u) " +
            "ON CONFLICT(app_key) DO UPDATE SET updated_utc = excluded.updated_utc",
            new() { ["$k"] = appKey, ["$n"] = name, ["$u"] = DateTime.UtcNow.ToString("O") });
    }

    public void UpsertSession(ActiveSession s, DateTime endUtc)
    {
        using var con = Open();
        con.Execute(
            """
            INSERT OR REPLACE INTO sessions(id, app_key, exe_path, window_title, start_utc, end_utc,
                                            active_seconds, idle_seconds, schema_version)
            VALUES($id, $app, $exe, $title, $start, $end, $act, $idle, 1)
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
            });
    }

    public List<StatRow> GetStats(int? days)
    {
        using var con = Open();
        var sql = new StringBuilder(
            """
            SELECT COALESCE(a.name, s.app_key) AS name,
                   SUM(s.active_seconds) AS total,
                   COUNT(*) AS sessions,
                   MAX(s.end_utc) AS last_utc
            FROM sessions s LEFT JOIN apps a ON a.app_key = s.app_key
            """);
        var args = new Dictionary<string, object?>();
        if (days is int d && d > 0)
        {
            var fromUtc = DateTime.Today.AddDays(-(d - 1)).ToUniversalTime();
            sql.Append(" WHERE s.start_utc >= $from");
            args["$from"] = fromUtc.ToString("O");
        }
        sql.Append(" GROUP BY s.app_key ORDER BY total DESC");

        return con.Query(sql.ToString(), r =>
        {
            var total = r.GetDouble(1);
            var last = DateTime.TryParse(r.GetString(3), out var t) ? t.ToLocalTime() : DateTime.MinValue;
            return new StatRow(
                r.GetString(0),
                FormatDuration(total),
                r.GetInt32(2).ToString(),
                last == DateTime.MinValue ? "-" : last.ToString("MM-dd HH:mm"));
        }, args);
    }

    private static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours} 小时 {t.Minutes} 分"
            : $"{t.Minutes} 分 {t.Seconds} 秒";
    }
}

/// <summary>仪表盘一行统计数据。</summary>
public sealed record StatRow(string Name, string DurationText, string Sessions, string LastUsedText);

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
