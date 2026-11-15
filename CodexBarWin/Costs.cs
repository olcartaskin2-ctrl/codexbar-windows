using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexBarWin;

/// <summary>Bir modelin fiyatı (1 milyon birim başına dolar). T* alanları uzun konuşma tarifesidir.</summary>
sealed record Price(double In, double Out, double CacheRead, double CacheWrite,
    int? TierSize = null, double? TIn = null, double? TOut = null, double? TCacheRead = null, double? TCacheWrite = null);

sealed record CostSummary(double TodayUsd, double Last30Usd, int UnpricedRequests)
{
    

    public string ToLine()
    {
        string s = L.T($"Bugün ${TodayUsd.ToString("N2", L.Culture)} · son 30 gün ${Last30Usd.ToString("N2", L.Culture)} (liste fiyatı)",
                       $"Today ${TodayUsd.ToString("N2", L.Culture)} · last 30 days ${Last30Usd.ToString("N2", L.Culture)} (list price)");
        if (UnpricedRequests > 0)
            s += L.T($" · fiyatı bilinmeyen {UnpricedRequests} istek hariç", $" · excluding {UnpricedRequests} request(s) with unknown price");
        return s;
    }
}

/// <summary>
/// Fiyat tablosu. Önce gömülü tablo kullanılır; günde bir kez herkese açık models.dev listesinden
/// güncellenir (asıl CodexBar da aynı listeyi kullanıyor). İndirme sırasında kişisel bilgi gönderilmez.
/// </summary>
static class Pricing
{
    static readonly string CacheFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexBarWin", "prices.json");

    static readonly Dictionary<string, Price> Claude = new()
    {
        ["claude-fable-5"] = new(10, 50, 1, 12.5),
        ["claude-fable-5-1"] = new(10, 50, 0.25, 12.5),
        ["claude-fable-5-2"] = new(8, 40, 0.2, 10),
        ["claude-opus-5"] = new(5, 25, 0.5, 6.25),
        ["claude-opus-5-5"] = new(4, 20, 0.2, 5),
        ["claude-sonnet-5"] = new(2, 10, 0.2, 2.5),
        ["claude-sonnet-5-5"] = new(2, 10, 0.1, 2.5),
        ["claude-haiku-5-5"] = new(0.1, 0.5, 0.01, 0.125, 100_000, 0.5, 2.5, 0.05, 0.625),
    };

    static readonly Dictionary<string, Price> Codex = new()
    {
        ["gpt-5.6"] = new(4, 20, 0.4, 5, 272_000, 8, 30, 0.8, 10),
        ["gpt-5.6-sol"] = new(4, 20, 0.4, 5, 272_000, 8, 30, 0.8, 10),
        ["gpt-5.6-terra"] = new(2, 12, 0.2, 2.5, 272_000, 4, 18, 0.4, 5),
        ["gpt-5.6-luna"] = new(0.2, 1.2, 0.02, 0.25, 272_000, 0.4, 1.8, 0.04, 0.5),
        ["gpt-6-astra"] = new(10, 50, 1, 12.5, 272_000, 20, 75, 2, 25),
        ["gpt-6-sol"] = new(2, 10, 0.2, 2.5, 272_000, 4, 15, 0.4, 5),
        ["gpt-6.1-sol"] = new(2, 10, 0.1, 2.5, 272_000, 4, 15, 0.2, 5),
        ["gpt-6.1-terra"] = new(1, 5, 0.05, 1.25, 272_000, 2, 7.5, 0.1, 2.5),
        ["gpt-6-luna"] = new(0.1, 0.5, 0.01, 0.125, 272_000, 0.2, 0.75, 0.02, 0.25),
    };

    static bool _loaded;

    public static async Task EnsureLoadedAsync(HttpClient http)
    {
        try
        {
            bool fresh = File.Exists(CacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile) < TimeSpan.FromHours(24);
            if (_loaded && fresh) return;
            if (!fresh)
            {
                using var resp = await http.GetAsync("https://models.dev/api.json");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync());
                    var slim = new Dictionary<string, Dictionary<string, Price>>
                    {
                        ["claude"] = Extract(doc.RootElement, "anthropic"),
                        ["codex"] = Extract(doc.RootElement, "openai"),
                    };
                    Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
                    await File.WriteAllTextAsync(CacheFile, JsonSerializer.Serialize(slim));
                }
            }
            if (File.Exists(CacheFile))
            {
                var slim = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Price>>>(
                    await File.ReadAllTextAsync(CacheFile));
                if (slim is not null)
                {
                    if (slim.TryGetValue("claude", out var c)) foreach (var kv in c) Claude[kv.Key] = kv.Value;
                    if (slim.TryGetValue("codex", out var x)) foreach (var kv in x) Codex[kv.Key] = kv.Value;
                }
            }
        }
        catch { /* liste alınamazsa gömülü tabloyla devam */ }
        _loaded = true;
    }

    static Dictionary<string, Price> Extract(JsonElement root, string provider)
    {
        var result = new Dictionary<string, Price>();
        if (!root.TryGetProperty(provider, out var p) || !p.TryGetProperty("models", out var models)) return result;
        foreach (var m in models.EnumerateObject())
        {
            if (!m.Value.TryGetProperty("cost", out var c) || c.ValueKind != JsonValueKind.Object) continue;
            double? D(JsonElement e, string n) =>
                e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            if (D(c, "input") is not double i || D(c, "output") is not double o) continue;
            var price = new Price(i, o, D(c, "cache_read") ?? i, D(c, "cache_write") ?? i);
            if (c.TryGetProperty("tiers", out var tiers) && tiers.ValueKind == JsonValueKind.Array && tiers.GetArrayLength() > 0)
            {
                var t = tiers[0];
                if (t.TryGetProperty("tier", out var ti) && D(ti, "size") is double size)
                    price = price with
                    {
                        TierSize = (int)size, TIn = D(t, "input"), TOut = D(t, "output"),
                        TCacheRead = D(t, "cache_read"), TCacheWrite = D(t, "cache_write"),
                    };
            }
            result[m.Name] = price;
        }
        return result;
    }

    public static Price? ForClaude(string model)
    {
        string m = Regex.Replace(model.Trim(), @"\[.*\]$", "");
        if (Claude.TryGetValue(m, out var p)) return p;
        m = Regex.Replace(m, @"-\d{8}$", "");
        return Claude.GetValueOrDefault(m);
    }

    public static Price? ForCodex(string model)
    {
        string m = model.Trim();
        if (Codex.TryGetValue(m, out var p)) return p;
        m = Regex.Replace(m, @"-\d{4}-\d{2}-\d{2}$", "");
        return Codex.GetValueOrDefault(m);
    }
}

/// <summary>
/// Claude Code ve Codex'in bilgisayarda tuttuğu konuşma kayıtlarından harcanan birimleri okur
/// ve liste fiyatıyla dolar karşılığını hesaplar. Konuşma içeriği okunmaz, sadece sayaçlar.
/// </summary>
static class Costs
{
    record struct Entry(DateTime Day, string Model, long In, long CacheRead, long CacheWrite, long CacheWrite1h, long Out);

    sealed class FileState
    {
        public long Offset;
        public readonly Dictionary<string, Entry> Entries = new();
        public string? Model;          // Codex: o an kullanılan model
        public long[]? PrevTotals;     // Codex: bir önceki toplam sayaçlar
        public int Seq;
    }

    static readonly Dictionary<string, FileState> ClaudeFiles = new();
    static readonly Dictionary<string, FileState> CodexFiles = new();
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static CostSummary? Claude()
    {
        Scan(ClaudeFiles, [Path.Combine(Home, ".claude", "projects")], ClaudeLine);
        return Summarize(ClaudeFiles, (e) =>
        {
            if (Pricing.ForClaude(e.Model) is not { } p) return null;
            bool tier = p.TierSize is int size && e.In + e.CacheRead + e.CacheWrite > size;
            double rin = tier ? p.TIn ?? p.In : p.In, rout = tier ? p.TOut ?? p.Out : p.Out;
            double rread = tier ? p.TCacheRead ?? p.CacheRead : p.CacheRead;
            double rwrite = tier ? p.TCacheWrite ?? p.CacheWrite : p.CacheWrite;
            long w1h = Math.Min(e.CacheWrite1h, e.CacheWrite), w5m = e.CacheWrite - w1h;
            // 1 saatlik önbellek yazımı normal girişin 2 katı fiyatlanır.
            return (e.In * rin + e.CacheRead * rread + w5m * rwrite + w1h * rin * 2 + e.Out * rout) / 1e6;
        });
    }

    public static CostSummary? Codex()
    {
        Scan(CodexFiles, [Path.Combine(Home, ".codex", "sessions"), Path.Combine(Home, ".codex", "archived_sessions")], CodexLine);
        return Summarize(CodexFiles, (e) =>
        {
            if (Pricing.ForCodex(e.Model) is not { } p) return null;
            // Codex'te "giriş" toplamdır; önbellekten okunan ve yazılan kısım onun içindedir.
            long cached = Math.Min(e.CacheRead, e.In), write = Math.Min(e.CacheWrite, e.In - cached), plain = e.In - cached - write;
            bool tier = p.TierSize is int size && e.In > size;
            double rin = tier ? p.TIn ?? p.In : p.In, rout = tier ? p.TOut ?? p.Out : p.Out;
            double rread = tier ? p.TCacheRead ?? p.CacheRead : p.CacheRead;
            double rwrite = tier ? p.TCacheWrite ?? p.CacheWrite : p.CacheWrite;
            return (plain * rin + cached * rread + write * rwrite + e.Out * rout) / 1e6;
        });
    }

    static CostSummary? Summarize(Dictionary<string, FileState> files, Func<Entry, double?> cost)
    {
        var today = DateTime.Today;
        var from = today.AddDays(-29);
        double dayUsd = 0, monthUsd = 0;
        int unpriced = 0, counted = 0;
        var seen = new HashSet<string>();
        foreach (var (path, st) in files)
        foreach (var (key, e) in st.Entries)
        {
            if (e.Day < from) continue;
            // Claude aynı isteği birden çok dosyaya kopyalayabiliyor; Codex anahtarları dosyaya özeldir.
            if (!seen.Add(key.StartsWith('#') ? path + key : key)) continue;
            counted++;
            if (cost(e) is not double usd) { unpriced++; continue; }
            monthUsd += usd;
            if (e.Day == today) dayUsd += usd;
        }
        return counted == 0 ? null : new CostSummary(dayUsd, monthUsd, unpriced);
    }

    static void Scan(Dictionary<string, FileState> files, string[] roots, Action<FileState, ReadOnlyMemory<byte>> onLine)
    {
        var cutoff = DateTime.Now.AddDays(-31);
        var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
            {
                if (file.LastWriteTime < cutoff) continue;
                alive.Add(file.FullName);
                if (!files.TryGetValue(file.FullName, out var st)) files[file.FullName] = st = new FileState();
                try { ReadNewLines(file.FullName, st, onLine); }
                catch { /* dosya o an kilitli olabilir; sonraki turda okunur */ }
            }
        }
        foreach (var gone in files.Keys.Where(k => !alive.Contains(k)).ToList()) files.Remove(gone);
    }

    /// <summary>Dosyanın sadece son okumadan beri eklenen tam satırlarını okur.</summary>
    static void ReadNewLines(string path, FileState st, Action<FileState, ReadOnlyMemory<byte>> onLine)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < st.Offset) { st.Offset = 0; st.Entries.Clear(); st.Model = null; st.PrevTotals = null; }
        if (fs.Length == st.Offset) return;
        fs.Seek(st.Offset, SeekOrigin.Begin);
        var buf = new byte[fs.Length - st.Offset];
        fs.ReadExactly(buf);
        int last = Array.LastIndexOf(buf, (byte)'\n');
        if (last < 0) return;
        st.Offset += last + 1;

        var mem = buf.AsMemory(0, last);
        int start = 0;
        while (start < mem.Length)
        {
            int nl = mem.Span[start..].IndexOf((byte)'\n');
            int end = nl < 0 ? mem.Length : start + nl;
            if (end > start) onLine(st, mem[start..end]);
            start = end + 1;
        }
    }

    static void ClaudeLine(FileState st, ReadOnlyMemory<byte> line)
    {
        var span = line.Span;
        if (span.IndexOf("\"usage\""u8) < 0 || span.IndexOf("\"assistant\""u8) < 0) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (S(root, "type") != "assistant" || !root.TryGetProperty("message", out var msg) ||
                msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("usage", out var u) ||
                u.ValueKind != JsonValueKind.Object) return;
            string? model = S(msg, "model");
            if (model is null || model.StartsWith('<')) return;
            if (!DateTimeOffset.TryParse(S(root, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var ts)) return;

            long w1h = u.TryGetProperty("cache_creation", out var cc) ? L(cc, "ephemeral_1h_input_tokens") : 0;
            string key = (S(msg, "id") ?? S(root, "uuid") ?? "") + "|" + (S(root, "requestId") ?? "");
            // Aynı istek satır satır tekrarlanır; son satır en güncel sayacı taşır.
            st.Entries[key] = new Entry(ts.LocalDateTime.Date, model, L(u, "input_tokens"),
                L(u, "cache_read_input_tokens"), L(u, "cache_creation_input_tokens"), w1h, L(u, "output_tokens"));
        }
        catch (JsonException) { /* yarım ya da bozuk satır */ }
    }

    static void CodexLine(FileState st, ReadOnlyMemory<byte> line)
    {
        var span = line.Span;
        bool isCount = span.IndexOf("\"token_count\""u8) >= 0;
        if (!isCount && span.IndexOf("\"turn_context\""u8) < 0) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) return;
            string? type = S(root, "type");
            if (type == "turn_context") { st.Model = S(payload, "model") ?? st.Model; return; }
            if (type != "event_msg" || S(payload, "type") != "token_count") return;
            if (!payload.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                !info.TryGetProperty("total_token_usage", out var t) || t.ValueKind != JsonValueKind.Object) return;
            if (!DateTimeOffset.TryParse(S(root, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var ts)) return;

            long[] now = [L(t, "input_tokens"), L(t, "cached_input_tokens"), L(t, "cache_write_input_tokens"), L(t, "output_tokens")];
            long[] delta = st.PrevTotals is { } prev && now.Zip(prev).All(z => z.First >= z.Second)
                ? now.Zip(prev, (a, b) => a - b).ToArray()
                : now; // sayaç sıfırlanmış ya da ilk kayıt
            st.PrevTotals = now;
            if (delta.All(d => d == 0)) return;
            st.Entries["#" + st.Seq++] = new Entry(ts.LocalDateTime.Date, st.Model ?? "unknown",
                delta[0], delta[1], delta[2], 0, delta[3]);
        }
        catch (JsonException) { /* yarım ya da bozuk satır */ }
    }

    static string? S(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long L(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}
