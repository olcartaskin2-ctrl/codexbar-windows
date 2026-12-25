using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexBarWin;

/// <summary>Bir hizmetin tek bir sayacı (ör. 5 saatlik ya da haftalık hak).</summary>
sealed record UsageWindow(string Label, double RemainingPercent, DateTime? ResetsAt, string? ResetText = null);

sealed class ProviderResult
{
    public required string Name { get; init; }
    public required Color Accent { get; init; }
    public string? Plan { get; set; }
    public string? Account { get; set; }
    /// <summary>Bilginin nereden geldiği: "sunucu" (doğrudan) ya da hizmetin kendi aracı.</summary>
    public string? Source { get; set; }
    public List<UsageWindow> Windows { get; } = new();
    /// <summary>Kalan hak bildirmeyen hizmetlerde (OpenCode) bugünkü kullanım, model model; diğerlerinde null.</summary>
    public List<ModelUsage>? Usage { get; set; }
    public CostSummary? Cost { get; set; }
    public string? CostLine => Cost?.ToLine();
    public string? Note { get; set; }
    public string? Error { get; set; }
    /// <summary>Hizmetin aracı bu bilgisayarda hiç yok: blok gösterilmez.</summary>
    public bool NotInstalled { get; set; }
    /// <summary>Bilgi doğrudan sunucudan geldiyse Source bu değerdir (ekranda "yedek yol" yazılmaz).</summary>
    public const string Direct = "direct";
}

/// <summary>Hizmetin aracı bu bilgisayarda kurulu değil (ya da o hesapta hizmet yok); hata sayılmaz.</summary>
sealed class NotInstalledException() : Exception("not installed");

static class Format
{
    public static string Reset(UsageWindow w)
    {
        if (w.ResetsAt is DateTime t)
        {
            var left = t - DateTime.Now;
            if (left <= TimeSpan.Zero) return L.T("sıfırlanmak üzere", "about to reset");
            string s = L.Duration(left);
            return L.T($"{s} sonra sıfırlanır", $"resets in {s}");
        }
        return string.IsNullOrWhiteSpace(w.ResetText) ? "" : L.T($"sıfırlanma: {w.ResetText}", $"resets: {w.ResetText}");
    }

    /// <summary>Kısa biçim: sadece kalan süre ("3 sa 59 dk").</summary>
    public static string ResetShort(UsageWindow w)
    {
        if (w.ResetsAt is not DateTime t) return w.ResetText ?? "";
        var left = t - DateTime.Now;
        if (left <= TimeSpan.Zero) return L.T("şimdi", "now");
        return L.Duration(left);
    }

    public static string Percent(double v) => L.Percent(v);

    public static string MaskEmail(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        int at = s.IndexOf('@');
        return at <= 1 ? s : s[0] + new string('*', at - 1) + s[at..];
    }
}

/// <summary>Sunucu "çok sık soruyorsun" (429) dediğinde atılır.</summary>
sealed class RateLimitedException(TimeSpan? retryAfter) : Exception(L.T("Sunucu çok sık sorulduğu için bekletiyor.", "The server is rate limiting requests."))
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Her hizmete "ne kadar hak kaldı" diye sorar. Claude ve Codex'te iki yol vardır:
///   1) Doğrudan sunucuya sormak (giriş dosyasındaki anahtar sadece okunur, o hizmetin kendi
///      sunucusuna gönderilir; dosyaya asla yazılmaz, hiçbir yere kaydedilmez).
///   2) Bu olmazsa hizmetin kendi kurulu aracına sordurmak (yedek yol).
/// </summary>
static class Providers
{
    static readonly string ProbeDir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "CodexBarWin-probe")).FullName;

    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("CodexBarWin/1.0");
        return h;
    }

    // Antigravity ve Copilot her soruda ayrı bir program çalıştırıyor; bunlar daha seyrek sorulur.
    static readonly TimeSpan SlowEvery = TimeSpan.FromMinutes(5);
    static readonly Dictionary<string, (DateTime At, ProviderResult Result)> SlowCache = new();

    static async Task<ProviderResult> Slow(bool force, string name, Color accent, Func<ProviderResult, Task> fetch)
    {
        if (!force && SlowCache.TryGetValue(name, out var c) && c.Result.Error is null && DateTime.Now - c.At < SlowEvery)
            return c.Result;
        var r = await Guarded(name, accent, fetch);
        SlowCache[name] = (DateTime.Now, r);
        return r;
    }

    /// <param name="force">true ise seyrek sorulan hizmetler de beklemeden yeniden sorulur.</param>
    public static async Task<List<ProviderResult>> FetchAllAsync(bool force = true)
    {
        var costs = Task.Run(async () =>
        {
            await Pricing.EnsureLoadedAsync(Http);
            return (Claude: Try(Costs.Claude), Codex: Try(Costs.Codex));
        });
        var tasks = new[]
        {
            ClaudeCached(force, Color.FromArgb(255, 138, 95)),
            Guarded("Codex", Color.FromArgb(63, 224, 174), FetchCodex),
            Slow(force, "Antigravity", Color.FromArgb(98, 174, 255), FetchAntigravity),
            Slow(force, "Copilot", Color.FromArgb(181, 150, 255), FetchCopilot),
            Guarded("OpenCode", Color.FromArgb(240, 214, 120), OpenCode.Fetch),
        };
        var results = (await Task.WhenAll(tasks)).ToList();
        var c = await costs;
        results[0].Cost = c.Claude;
        results[1].Cost = c.Codex;
        // Bu bilgisayarda hiç kurulu olmayan hizmetlerin bloğu gösterilmez.
        return results.Where(r => !r.NotInstalled).ToList();

        static CostSummary? Try(Func<CostSummary?> f) { try { return f(); } catch { return null; } }
    }

    static async Task<ProviderResult> Guarded(string name, Color accent, Func<ProviderResult, Task> fetch)
    {
        var r = new ProviderResult { Name = name, Accent = accent };
        try { await fetch(r); }
        catch (NotInstalledException) { r.NotInstalled = true; return r; }
        catch (Exception ex) { r.Error = ex.Message; }
        if (r.Error is null && r.Windows.Count == 0 && r.Usage is null) r.Error = L.T("Kalan hak bilgisi gelmedi.", "No usage information was returned.");
        return r;
    }

    /// <summary>Önce doğrudan yolu dener; olmazsa yedek yola geçer.</summary>
    /// <summary>Deneme için: doğrudan yolu atlayıp yedek yolu zorlar (`--dump --yedek`).</summary>
    public static bool ForceFallback { get; set; }

    static async Task WithFallback(ProviderResult r, Func<Task> direct, Func<Task> viaTool, string toolName)
    {
        try
        {
            if (ForceFallback) throw new Exception("fallback forced");
            await direct();
            if (r.Windows.Count > 0) { r.Source = ProviderResult.Direct; return; }
        }
        catch { /* yedek yola geç */ }
        r.Windows.Clear();
        r.Note = null;
        await viaTool();
        r.Source = toolName;
    }

    // =====================================================================
    // Claude
    // =====================================================================
    static (DateTime At, string? Email, string? Plan) _claudeProfile;

    // Claude sunucusu sık sorulunca bir süre cevap vermiyor (429). Bu yüzden:
    //  - en fazla 5 dakikada bir sorulur (elle "yenile" bunu atlar),
    //  - sunucu "bekle" derse bir süre hiç sorulmaz, son bilinen değer notla gösterilir.
    static readonly TimeSpan ClaudeEvery = TimeSpan.FromMinutes(5);
    static readonly TimeSpan ClaudeBackoff = TimeSpan.FromMinutes(15);
    static (DateTime At, ProviderResult Result)? _claudeGood;
    static DateTime _claudeBlockedUntil;

    static async Task<ProviderResult> ClaudeCached(bool force, Color accent)
    {
        if (_claudeGood is { } good)
        {
            if (DateTime.Now < _claudeBlockedUntil) return Stale(good);
            if (!force && DateTime.Now - good.At < ClaudeEvery) return good.Result;
        }
        var r = await Guarded("Claude", accent, FetchClaude);
        if (r.Error is null) _claudeGood = (DateTime.Now, r);
        else if (_claudeGood is { } old) return Stale(old); // hata yazısı yerine son bilinen değer
        return r;

        static ProviderResult Stale((DateTime At, ProviderResult Result) g)
        {
            var copy = new ProviderResult
            {
                Name = g.Result.Name, Accent = g.Result.Accent, Plan = g.Result.Plan, Account = g.Result.Account,
                Source = g.Result.Source,
                Note = L.T($"{g.At:HH:mm}'deki bilgi; Claude şu an cevap vermiyor, biraz sonra tekrar sorulacak.",
                           $"Data from {g.At:HH:mm}; Claude is not answering right now, will retry shortly."),
            };
            copy.Windows.AddRange(g.Result.Windows);
            return copy;
        }
    }

    static async Task FetchClaude(ProviderResult r)
    {
        // Abonelik girişi de yoksa, aracın kendisi de yoksa: bu bilgisayarda Claude yok say (blok gösterilmez).
        if (!JsonHas(Path.Combine(Home, ".claude", ".credentials.json"), "claudeAiOauth") && FindClaude() is null)
            throw new NotInstalledException();
        try
        {
            if (ForceFallback) throw new Exception("fallback forced");
            await ClaudeDirect(r);
            if (r.Windows.Count > 0) { r.Source = ProviderResult.Direct; return; }
        }
        catch (RateLimitedException ex)
        {
            var wait = ex.RetryAfter is { } ra && ra > ClaudeBackoff ? ra : ClaudeBackoff;
            _claudeBlockedUntil = DateTime.Now + wait;
            // Elde eski değer varsa yedek yoldan bir daha sorma (o da aynı sunucuya gidiyor); eskiyi göster.
            if (_claudeGood is not null) throw;
        }
        catch { /* yedek yola geç */ }
        r.Windows.Clear();
        r.Note = null;
        await ClaudeViaTool(r);
        r.Source = L.T("Claude Code aracı", "Claude Code CLI");
    }

    static async Task ClaudeDirect(ProviderResult r)
    {
        string path = Path.Combine(Home, ".claude", ".credentials.json");
        using var cred = JsonDocument.Parse(ReadShared(path));
        if (!cred.RootElement.TryGetProperty("claudeAiOauth", out var oauth)) throw new Exception(L.T("Claude girişi yok.", "Not signed in to Claude."));
        string token = Str(oauth, "accessToken") ?? throw new Exception(L.T("Claude girişi yok.", "Not signed in to Claude."));
        if (Num(oauth, "expiresAt") is double exp && DateTimeOffset.FromUnixTimeMilliseconds((long)exp) < DateTimeOffset.Now.AddSeconds(30))
            throw new Exception(L.T("Claude girişinin süresi dolmuş.", "The Claude sign-in has expired.")); // yedek yol aracı çalıştırır, o da girişi yeniler

        (string, string)[] headers = [("Authorization", "Bearer " + token), ("anthropic-beta", "oauth-2025-04-20")];

        // Hesap adı ve paket ayrı bir adresten, saatte bir sorulur; kalan hak gelmese bile kartta görünür.
        if (DateTime.Now - _claudeProfile.At > TimeSpan.FromHours(1))
        {
            try
            {
                using var prof = await GetJson("https://api.anthropic.com/api/oauth/profile", headers);
                string? email = prof.RootElement.TryGetProperty("account", out var acc) ? Str(acc, "email") : null;
                string? tier = prof.RootElement.TryGetProperty("organization", out var org) ? Str(org, "rate_limit_tier") : null;
                _claudeProfile = (DateTime.Now, email, ClaudePlanName(tier, Str(oauth, "subscriptionType")));
            }
            catch { _claudeProfile = (_claudeProfile.At, _claudeProfile.Email, ClaudePlanName(null, Str(oauth, "subscriptionType"))); }
        }
        r.Account = _claudeProfile.Email;
        r.Plan = _claudeProfile.Plan;

        using var doc = await GetJson("https://api.anthropic.com/api/oauth/usage", headers);
        var root = doc.RootElement;

        if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array && limits.GetArrayLength() > 0)
        {
            foreach (var l in limits.EnumerateArray())
            {
                if (Num(l, "percent") is not double used) continue;
                string kind = Str(l, "kind") ?? "";
                string label = kind switch
                {
                    "session" => L.T("5 saatlik", "5-hour"),
                    "weekly_all" => L.T("Haftalık", "Weekly"),
                    "weekly_scoped" => $"{L.T("Haftalık", "Weekly")} ({ScopeName(l) ?? "model"})",
                    _ => kind,
                };
                // Ana sayaçlarda küsuratlı değer ayrı alanda geliyor; varsa onu kullan.
                string? precise = kind == "session" ? "five_hour" : kind == "weekly_all" ? "seven_day" : null;
                if (precise is not null && root.TryGetProperty(precise, out var p) && Num(p, "utilization") is double u) used = u;
                r.Windows.Add(new UsageWindow(label, Clamp(100 - used), ParseIso(Str(l, "resets_at"))));
            }
        }
        else
        {
            foreach (var (key, label) in new[]
                     {
                         ("five_hour", L.T("5 saatlik", "5-hour")), ("seven_day", L.T("Haftalık", "Weekly")),
                         ("seven_day_opus", L.T("Haftalık (Opus)", "Weekly (Opus)")),
                         ("seven_day_sonnet", L.T("Haftalık (Sonnet)", "Weekly (Sonnet)")),
                     })
                if (root.TryGetProperty(key, out var w) && Num(w, "utilization") is double used)
                    r.Windows.Add(new UsageWindow(label, Clamp(100 - used), ParseIso(Str(w, "resets_at"))));
        }

        // Ek kullanım kredisi (paket hakkı bitince devreye giren ücretli kısım)
        if (root.TryGetProperty("extra_usage", out var ex) && ex.ValueKind == JsonValueKind.Object &&
            ex.TryGetProperty("is_enabled", out var en) && en.ValueKind == JsonValueKind.True)
        {
            double div = Math.Pow(10, Num(ex, "decimal_places") ?? 2);
            if (Num(ex, "utilization") is double eu)
                r.Windows.Add(new UsageWindow(L.T("Ek kullanım kredisi", "Extra usage credit"), Clamp(100 - eu), null, L.T("aylık", "monthly")));
            if (Num(ex, "used_credits") is double usedC && Num(ex, "monthly_limit") is double lim)
                r.Note = $"{L.T("Ek kullanım", "Extra usage")}: {usedC / div:0.00} / {lim / div:0.00} {Str(ex, "currency") ?? "USD"}";
        }
    }

    static string? ScopeName(JsonElement limit) =>
        limit.TryGetProperty("scope", out var s) && s.ValueKind == JsonValueKind.Object &&
        s.TryGetProperty("model", out var m) ? Str(m, "display_name") : null;

    static string? ClaudePlanName(string? tier, string? subscription)
    {
        if (tier is not null)
        {
            var m = Regex.Match(tier, @"claude_(max|pro|team|enterprise)(?:_(\d+x))?");
            if (m.Success)
                return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(m.Groups[1].Value) +
                       (m.Groups[2].Success ? " " + m.Groups[2].Value : "");
        }
        return string.IsNullOrEmpty(subscription) ? null : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(subscription);
    }

    /// <summary>Yedek yol: `claude -p /usage` çıktısındaki satırlar.</summary>
    static async Task ClaudeViaTool(ProviderResult r)
    {
        var exe = FindClaude() ?? throw new Exception(L.T("Claude Code bulunamadı.", "Claude Code was not found."));
        var (_, output) = await RunAsync(exe, ["-p", "/usage"], TimeSpan.FromSeconds(60));

        foreach (Match m in Regex.Matches(output,
                     @"^Current (session|week)(?: \(([^)]+)\))?:\s*(\d+(?:\.\d+)?)% used(?:\W+resets (.+?))?\s*$",
                     RegexOptions.Multiline))
        {
            string label = m.Groups[1].Value == "session" ? L.T("5 saatlik", "5-hour")
                : m.Groups[2].Value is "" or "all models" ? L.T("Haftalık", "Weekly")
                : $"{L.T("Haftalık", "Weekly")} ({m.Groups[2].Value})";
            double used = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            string? resetText = m.Groups[4].Success ? m.Groups[4].Value.Trim() : null;
            r.Windows.Add(new UsageWindow(label, Clamp(100 - used), ParseClaudeReset(resetText), resetText));
        }
        if (r.Windows.Count == 0)
            throw new Exception(L.T("Claude Code kullanım bilgisini vermedi (abonelikle giriş yapılmış mı?).",
                "Claude Code returned no usage information (are you signed in with a subscription?)."));
        r.Account ??= _claudeProfile.Email;
        r.Plan ??= _claudeProfile.Plan;
    }

    static string? FindClaude() => FindExe("claude", Path.Combine(Home, ".local", "bin"));
    static string? FindCodex() => FindExe("codex", Path.Combine(LocalAppData, "Programs", "OpenAI", "Codex", "bin"));

    static DateTime? ParseClaudeReset(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = Regex.Replace(text, @"\s*\(.*\)\s*$", "").Trim();
        string[] dated = ["MMM d, h:mmtt", "MMM d, htt", "MMM d, yyyy, h:mmtt", "MMM d, yyyy, htt"];
        string[] timeOnly = ["h:mmtt", "htt"];
        const DateTimeStyles st = DateTimeStyles.AllowWhiteSpaces;
        if (DateTime.TryParseExact(s, dated, CultureInfo.InvariantCulture, st, out var d))
            return d < DateTime.Now.AddDays(-1) ? d.AddYears(1) : d;
        if (DateTime.TryParseExact(s, timeOnly, CultureInfo.InvariantCulture, st, out var t))
            return t < DateTime.Now ? t.AddDays(1) : t;
        return null;
    }

    // =====================================================================
    // Codex
    // =====================================================================
    static (string? Email, string? Plan) _codexProfile;

    static Task FetchCodex(ProviderResult r)
    {
        if (!JsonHas(Path.Combine(Home, ".codex", "auth.json"), "tokens") && FindCodex() is null)
            throw new NotInstalledException();
        return WithFallback(r, () => CodexDirect(r), () => CodexViaTool(r), L.T("Codex aracı", "Codex CLI"));
    }

    static async Task CodexDirect(ProviderResult r)
    {
        using var cred = JsonDocument.Parse(ReadShared(Path.Combine(Home, ".codex", "auth.json")));
        if (!cred.RootElement.TryGetProperty("tokens", out var tokens)) throw new Exception(L.T("Codex girişi yok.", "Not signed in to Codex."));
        string token = Str(tokens, "access_token") ?? throw new Exception(L.T("Codex girişi yok.", "Not signed in to Codex."));
        var headers = new List<(string, string)> { ("Authorization", "Bearer " + token) };
        if (Str(tokens, "account_id") is { } acc) headers.Add(("ChatGPT-Account-Id", acc));

        using var doc = await GetJson("https://chatgpt.com/backend-api/wham/usage", headers.ToArray());
        var root = doc.RootElement;
        if (!root.TryGetProperty("rate_limit", out var rl) || rl.ValueKind != JsonValueKind.Object)
            throw new Exception(L.T("Codex kalan hak bilgisi vermedi.", "Codex returned no usage information."));

        foreach (var key in new[] { "primary_window", "secondary_window" })
        {
            if (!rl.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) continue;
            double? mins = Num(w, "limit_window_seconds") / 60;
            r.Windows.Add(new UsageWindow(CodexLabel(mins, key.StartsWith("primary")),
                Clamp(100 - (Num(w, "used_percent") ?? 0)), FromUnix(Num(w, "reset_at"))));
        }
        r.Account = Str(root, "email");
        r.Plan = Str(root, "plan_type");
        _codexProfile = (r.Account, r.Plan);
        if (root.TryGetProperty("rate_limit_reset_credits", out var rc) && Num(rc, "available_count") is double n && n > 0)
            r.Note = L.T($"{n:0} adet ücretsiz sıfırlama hakkın var.", $"You have {n:0} free limit reset(s) available.");
    }

    /// <summary>Yedek yol: Codex'in kendi yerel servisine `account/rateLimits/read` sorusu.</summary>
    static async Task CodexViaTool(ProviderResult r)
    {
        var exe = FindCodex() ?? throw new Exception(L.T("Codex bulunamadı.", "Codex was not found."));
        const string input =
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"codexbarwin","title":"CodexBarWin","version":"1.0.0"}}}""" + "\n" +
            """{"jsonrpc":"2.0","method":"initialized"}""" + "\n" +
            """{"jsonrpc":"2.0","id":2,"method":"account/rateLimits/read"}""" + "\n";

        string? answer = null;
        await RunAsync(exe, ["-s", "read-only", "-a", "never", "app-server"], TimeSpan.FromSeconds(30),
            stdin: input,
            stopWhen: line =>
            {
                if (!line.Contains("\"id\":2")) return false;
                answer = line;
                return true;
            });
        if (answer is null) throw new Exception(L.T("Codex cevap vermedi.", "Codex did not answer."));

        using var doc = JsonDocument.Parse(answer);
        if (doc.RootElement.TryGetProperty("error", out var err))
            throw new Exception("Codex: " + (Str(err, "message") ?? L.T("bilinmeyen hata", "unknown error")));
        var result = doc.RootElement.GetProperty("result");
        if (!result.TryGetProperty("rateLimits", out var rl) || rl.ValueKind != JsonValueKind.Object)
            throw new Exception(L.T("Codex kalan hak bilgisi vermedi.", "Codex returned no usage information."));

        r.Plan = Str(rl, "planType") ?? _codexProfile.Plan;
        r.Account = _codexProfile.Email;
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!rl.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) continue;
            r.Windows.Add(new UsageWindow(CodexLabel(Num(w, "windowDurationMins"), key == "primary"),
                Clamp(100 - (Num(w, "usedPercent") ?? 0)), FromUnix(Num(w, "resetsAt"))));
        }
        if (result.TryGetProperty("rateLimitResetCredits", out var rc) && Num(rc, "availableCount") is double n && n > 0)
            r.Note = L.T($"{n:0} adet ücretsiz sıfırlama hakkın var.", $"You have {n:0} free limit reset(s) available.");
    }

    static string CodexLabel(double? mins, bool primary) => mins switch
    {
        300 => L.T("5 saatlik", "5-hour"),
        10080 => L.T("Haftalık", "Weekly"),
        null => primary ? L.T("Kısa dönem", "Short window") : L.T("Uzun dönem", "Long window"),
        _ => mins >= 1440 ? L.T($"{mins / 1440:0.#} günlük", $"{mins / 1440:0.#}-day")
                          : L.T($"{mins / 60:0.#} saatlik", $"{mins / 60:0.#}-hour"),
    };

    // =====================================================================
    // Antigravity: `agy -p /usage --output-format json`
    // =====================================================================
    static async Task FetchAntigravity(ProviderResult r)
    {
        var exe = FindExe("agy", Path.Combine(LocalAppData, "agy", "bin"))
                  ?? throw new NotInstalledException();
        var (_, output) = await RunAsync(exe, ["-p", "/usage", "--output-format", "json", "--print-timeout", "80s"],
            TimeSpan.FromSeconds(90),
            env: new() { ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true" }); // sorgu sırasında kendini güncellemesin

        int start = output.IndexOf('{');
        if (start < 0) throw new Exception(L.T("Antigravity cevap vermedi (giriş yapılmış mı?).", "Antigravity did not answer (are you signed in?)."));
        using var doc = JsonDocument.Parse(output[start..]);
        if (!doc.RootElement.TryGetProperty("command", out var cmd) ||
            !cmd.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("groups", out var groups))
            throw new Exception(L.T("Antigravity kullanım raporu vermedi.", "Antigravity returned no usage report."));

        foreach (var g in groups.EnumerateArray())
        {
            string group = (Str(g, "name") ?? L.T("Modeller", "Models")).Replace(" Models", "", StringComparison.OrdinalIgnoreCase)
                .Replace(" and ", L.T(" ve ", " and "));
            if (!g.TryGetProperty("buckets", out var buckets)) continue;
            foreach (var b in buckets.EnumerateArray())
            {
                if (Num(b, "remaining_fraction") is not double frac) continue;
                string window = Str(b, "window") switch
                {
                    "weekly" => L.T("haftalık", "weekly"),
                    "daily" => L.T("günlük", "daily"),
                    "session" => L.T("oturum", "session"),
                    var other => other ?? "",
                };
                r.Windows.Add(new UsageWindow($"{group} ({window})", Clamp(frac * 100), ParseIso(Str(b, "reset_time"))));
            }
        }
        r.Source = L.T("Antigravity aracı", "Antigravity CLI");

        // Hesap adı: rapor vermiyor; Antigravity'nin hesap listesi dosyasındaki etkin hesap okunur (gizli bilgi değil).
        try
        {
            using var acc = JsonDocument.Parse(ReadShared(Path.Combine(Home, ".gemini", "google_accounts.json")));
            r.Account = Str(acc.RootElement, "active");
        }
        catch { /* hesap adı olmadan devam */ }
    }

    // =====================================================================
    // Copilot: `gh api copilot_internal/user`
    // =====================================================================
    static bool _copilotSeen;

    static async Task FetchCopilot(ProviderResult r)
    {
        var exe = FindExe("gh", @"C:\Program Files\GitHub CLI")
                  ?? throw new NotInstalledException();
        var (code, output) = await RunAsync(exe, ["api", "copilot_internal/user"], TimeSpan.FromSeconds(25));
        int start = output.IndexOf('{');
        // gh kurulu ama giriş yapılmamış (çıktı yok): Copilot kullanılmıyor say, blok gösterme.
        // Daha önce bilgi geldiyse bu geçici bir sorundur (ağ vb.); blok kaybolmasın, hata görünsün.
        if (start < 0 && code != 0 && !_copilotSeen) throw new NotInstalledException();
        if (start < 0) throw new Exception(L.T("GitHub cevap vermedi.", "GitHub did not answer."));
        using var doc = JsonDocument.Parse(output[start..]);
        var root = doc.RootElement;
        if (code != 0 || !root.TryGetProperty("quota_snapshots", out var snaps))
        {
            // Bu hesapta Copilot yok (404): hata değil, blok gösterilmez.
            if (!_copilotSeen && (Str(root, "status") == "404" || Str(root, "message") == "Not Found")) throw new NotInstalledException();
            throw new Exception("Copilot: " + (Str(root, "message") ?? L.T("bu hesapta Copilot görünmüyor.", "no Copilot on this account.")));
        }

        string? sku = Str(root, "access_type_sku");
        r.Plan = sku is not null && sku.Contains("free") ? L.T("ücretsiz", "free") : Str(root, "copilot_plan");
        r.Account = Str(root, "login");
        r.Source = L.T("GitHub aracı", "GitHub CLI");
        _copilotSeen = true;
        DateTime? reset = null;
        foreach (var key in new[] { "quota_reset_date_utc", "quota_reset_date", "limited_user_reset_date" })
            if ((reset = ParseIso(Str(root, key))) is not null) break;

        var names = new Dictionary<string, string>
        {
            ["chat"] = L.T("Sohbet", "Chat"), ["completions"] = L.T("Kod tamamlama", "Completions"),
            ["premium_interactions"] = L.T("Gelişmiş istekler", "Premium requests"),
        };
        foreach (var s in snaps.EnumerateObject())
        {
            var q = s.Value;
            if (q.ValueKind != JsonValueKind.Object) continue;
            if (q.TryGetProperty("has_quota", out var hq) && hq.ValueKind == JsonValueKind.False) continue;
            if (q.TryGetProperty("unlimited", out var un) && un.ValueKind == JsonValueKind.True) continue;
            if (Num(q, "percent_remaining") is not double pct) continue;
            r.Windows.Add(new UsageWindow(names.GetValueOrDefault(s.Name, s.Name), Clamp(pct), reset,
                reset is null ? L.T("aylık", "monthly") : null));
        }
    }

    // =====================================================================
    // yardımcılar
    // =====================================================================
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static double Clamp(double v) => Math.Max(0, Math.Min(100, v));

    static DateTime? FromUnix(double? seconds) =>
        seconds is double u ? DateTimeOffset.FromUnixTimeSeconds((long)u).LocalDateTime : null;

    static DateTime? ParseIso(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.LocalDateTime : null;

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble() : null;

    /// <summary>Dosya var mı ve içinde bu ada sahip bir bölüm var mı (içeriğine bakılmaz).</summary>
    static bool JsonHas(string path, string property)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(ReadShared(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Object;
        }
        catch { return false; }
    }

    /// <summary>Dosyayı, başka bir program yazıyor olsa bile sadece okumak için açar.</summary>
    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    /// <summary>Hata mesajlarına adres ve durum kodundan başka bir şey (anahtar, cevap içeriği) girmez.</summary>
    static async Task<JsonDocument> GetJson(string url, params (string Name, string Value)[] headers)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        foreach (var (name, value) in headers) req.Headers.TryAddWithoutValidation(name, value);
        using var resp = await Http.SendAsync(req);
        if ((int)resp.StatusCode == 429) // sunucu "çok sık soruyorsun, bekle" dedi
            throw new RateLimitedException(resp.Headers.RetryAfter?.Delta);
        if (!resp.IsSuccessStatusCode)
            throw new Exception(L.T($"{new Uri(url).Host} {(int)resp.StatusCode} döndü.", $"{new Uri(url).Host} returned {(int)resp.StatusCode}."));
        return JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync());
    }

    /// <summary>Programı önce bilinen klasörlerde, sonra sistemin arama yolunda (PATH) arar.</summary>
    static string? FindExe(string name, params string[] knownDirs)
    {
        var dirs = new List<string>(knownDirs);
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH", target) ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        // Önce .exe, yoksa npm ile kurulmuş araçların .cmd başlatıcısı.
        foreach (var ext in new[] { ".exe", ".cmd" })
            foreach (var dir in dirs)
            {
                try
                {
                    var p = Path.Combine(Environment.ExpandEnvironmentVariables(dir), name + ext);
                    if (File.Exists(p)) return p;
                }
                catch { /* bozuk yol; geç */ }
            }
        return null;
    }

    static async Task<(int ExitCode, string Output)> RunAsync(string exe, string[] args, TimeSpan timeout,
        string? stdin = null, Dictionary<string, string>? env = null, Func<string, bool>? stopWhen = null)
    {
        // Geçici klasör program açıkken silinebilir (Windows temizliği vb.); her seferinde yoksa yeniden aç.
        Directory.CreateDirectory(ProbeDir);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = ProbeDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;

        using var p = Process.Start(psi) ?? throw new Exception(L.T($"{Path.GetFileName(exe)} başlatılamadı.", $"Could not start {Path.GetFileName(exe)}."));
        _ = p.StandardError.ReadToEndAsync(); // hata çıktısı birikip programı kilitlemesin
        if (stdin is not null)
        {
            await p.StandardInput.WriteAsync(stdin);
            await p.StandardInput.FlushAsync();
        }
        if (stopWhen is null) p.StandardInput.Close(); // cevap bekleyen servislerde girişi açık tut

        var sb = new StringBuilder();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            while (await p.StandardOutput.ReadLineAsync(cts.Token) is { } line)
            {
                sb.AppendLine(line);
                if (stopWhen?.Invoke(line) == true) break;
            }
            if (stopWhen is null) await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            throw new Exception(L.T($"{Path.GetFileNameWithoutExtension(exe)} zamanında cevap vermedi.",
                $"{Path.GetFileNameWithoutExtension(exe)} did not answer in time."));
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* zaten kapanmış */ }
        }
        return (p.HasExited ? p.ExitCode : 0, sb.ToString());
    }
}
