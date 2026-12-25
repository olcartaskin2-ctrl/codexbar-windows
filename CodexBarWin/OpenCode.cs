using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CodexBarWin;

/// <summary>Kalan hakkını bildirmeyen hizmetlerde bir modelin bugünkü kullanımı.</summary>
/// <param name="Unanswered">Hata veren ya da uzun süre cevapsız kalan istek sayısı.</param>
sealed record ModelUsage(string Model, string Service, int Requests, long Tokens, int Unanswered);

/// <summary>
/// OpenCode: bağlı servisler (NVIDIA, OpenCode'un ücretsiz modelleri vb.) kalan hak bildirmiyor.
/// Bu yüzden OpenCode'un bu bilgisayardaki kendi kaydından (opencode.db) kullanım sayılır.
/// Kayıt sadece okunur, hiçbir yere istek gönderilmez, konuşma metinlerine bakılmaz.
/// </summary>
static class OpenCode
{
    /// <summary>Bu süreden uzun cevapsız kalan istek "cevapsız" sayılır; daha yenisi hâlâ sürüyor olabilir.</summary>
    static readonly TimeSpan StillRunning = TimeSpan.FromMinutes(5);

    static string DbPath
    {
        get
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            string data = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share") : xdg;
            return Path.Combine(data, "opencode", "opencode.db");
        }
    }

    public static Task Fetch(ProviderResult r)
    {
        if (!File.Exists(DbPath)) throw new NotInstalledException();

        DateTime now = DateTime.Now, monthStart = now.Date.AddDays(-29);
        var today = new Dictionary<(string Service, string Model), (int Requests, long Tokens, int Unanswered)>();
        double costToday = 0, costMonth = 0;
        foreach (var (created, json) in ReadMessages(new DateTimeOffset(monthStart).ToUnixTimeMilliseconds()))
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            if (Str(m, "role") != "assistant") continue;
            var at = DateTimeOffset.FromUnixTimeMilliseconds(created).LocalDateTime;
            double cost = Num(m, "cost");
            costMonth += cost;
            if (at < now.Date) continue;
            costToday += cost;

            long tokens = 0;
            if (m.TryGetProperty("tokens", out var t))
            {
                tokens = (long)(Num(t, "input") + Num(t, "output") + Num(t, "reasoning"));
                if (t.TryGetProperty("cache", out var c)) tokens += (long)(Num(c, "read") + Num(c, "write"));
            }
            bool failed = tokens == 0 && (m.TryGetProperty("error", out _) || now - at > StillRunning);
            var key = (Str(m, "providerID") ?? "?", Str(m, "modelID") ?? "?");
            today.TryGetValue(key, out var u);
            today[key] = (u.Requests + 1, u.Tokens + tokens, u.Unanswered + (failed ? 1 : 0));
        }

        r.Source = L.T("bu bilgisayardaki kayıt", "local records");
        r.Usage = today.OrderByDescending(x => x.Value.Requests).ThenByDescending(x => x.Value.Tokens)
            .Select(x => new ModelUsage(ShortModel(x.Key.Model), ServiceName(x.Key.Service), x.Value.Requests, x.Value.Tokens, x.Value.Unanswered))
            .ToList();
        // Ücretsiz modellerde tutar hep 0; sadece ücretli kullanım varsa gösterilir.
        if (costMonth > 0) r.Cost = new CostSummary(costToday, costMonth, 0);
        return Task.CompletedTask;
    }

    static string ServiceName(string id) => id switch { "nvidia" => "NVIDIA", "opencode" => "OpenCode", _ => id };

    /// <summary>"nvidia/nemotron-3.5" → "nemotron-3.5" (üretici adı atılır).</summary>
    static string ShortModel(string id) => id[(id.LastIndexOf('/') + 1)..];

    /// <summary>Ekranda okunur ad: "deepseek-v4.1-flash-free" → "DeepSeek V4.1 Flash" (boyut ve "free" ekleri atılır).</summary>
    public static string PrettyModel(string id)
    {
        var words = id.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w != "free" && !System.Text.RegularExpressions.Regex.IsMatch(w, @"^[ae]?\d+b$"))
            .Select(w => w switch
            {
                "deepseek" => "DeepSeek", "minimax" => "MiniMax", "glm" or "gpt" or "vl" or "oss" => w.ToUpperInvariant(),
                _ => char.ToUpperInvariant(w[0]) + w[1..],
            });
        string name = string.Join(' ', words);
        return name.Length > 0 ? name : id;
    }

    /// <summary>Kısa sayı: 950, 24,6 B / 24.6K, 1,2 Mn / 1.2M.</summary>
    public static string Short(long n) =>
        n >= 1_000_000 ? (n / 1e6).ToString("0.#", L.Culture) + L.T(" Mn", "M")
        : n >= 1000 ? (n / 1e3).ToString(n >= 100_000 ? "0" : "0.#", L.Culture) + L.T(" B", "K")
        : n.ToString(L.Culture);

    /// <summary>"13 istek · 287 B token · 2 cevapsız".</summary>
    public static string Detail(ModelUsage u) =>
        L.T($"{u.Requests} istek", u.Requests == 1 ? "1 request" : $"{u.Requests} requests") +
        (u.Tokens > 0 ? $" · {Short(u.Tokens)} token{(L.Turkish ? "" : "s")}" : "") +
        (u.Unanswered > 0 ? L.T($" · {u.Unanswered} cevapsız", $" · {u.Unanswered} unanswered") : "");

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static double Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    // ---- Windows'un içindeki SQLite (veritabanı okuyucu); ek paket gerekmez ----
    static List<(long Created, string Json)> ReadMessages(long sinceMs)
    {
        int rc = sqlite3_open_v2(Utf8(DbPath), out IntPtr db, 1 /* sadece oku */, IntPtr.Zero);
        IntPtr st = IntPtr.Zero;
        try
        {
            if (rc != 0) throw Unreadable(rc);
            sqlite3_busy_timeout(db, 2000); // OpenCode o an yazıyorsa kısa süre bekle
            rc = sqlite3_prepare_v2(db, Utf8("select time_created, data from message where time_created >= ?1"), -1, out st, IntPtr.Zero);
            if (rc != 0) throw Unreadable(rc);
            sqlite3_bind_int64(st, 1, sinceMs);
            var rows = new List<(long, string)>();
            while ((rc = sqlite3_step(st)) == 100 /* satır var */)
                rows.Add((sqlite3_column_int64(st, 0), Marshal.PtrToStringUTF8(sqlite3_column_text(st, 1)) ?? "{}"));
            if (rc != 101 /* bitti */) throw Unreadable(rc);
            return rows;
        }
        finally
        {
            if (st != IntPtr.Zero) sqlite3_finalize(st);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }

        static Exception Unreadable(int code) =>
            new(L.T($"OpenCode kaydı okunamadı (kod {code}).", $"Could not read OpenCode records (code {code})."));
    }

    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    const string Lib = "winsqlite3.dll";
    [DllImport(Lib)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib)] static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport(Lib)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib)] static extern long sqlite3_column_int64(IntPtr stmt, int col);
    [DllImport(Lib)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(Lib)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib)] static extern int sqlite3_close(IntPtr db);
}
