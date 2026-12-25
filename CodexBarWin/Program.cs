using System.Text;

namespace CodexBarWin;

static class Program
{
    static bool Has(string[] args, params string[] names) => args.Any(a => names.Contains(a, StringComparer.OrdinalIgnoreCase));

    static string? ValueOf(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    [STAThread]
    static int Main(string[] args)
    {
        // Dil: `--lang tr|en` > ayarlardaki seçim > Windows dili.
        L.Set(ValueOf(args, "--lang") ?? WidgetSettings.Load().Language);

        // --dump: pencere açmadan sonuçları yazdırır (CodexBarWin.exe --dump | more).
        // --fallback / --yedek: doğrudan yolu atlayıp yedek yolu dener.
        if (Has(args, "--dump"))
        {
            Console.OutputEncoding = Encoding.UTF8;
            Providers.ForceFallback = Has(args, "--fallback", "--yedek");
            var results = Providers.FetchAllAsync().GetAwaiter().GetResult();
            if (results.Count == 0)
                Console.WriteLine(L.T("Desteklenen araçlardan hiçbiri bulunamadı.", "None of the supported tools were found."));
            foreach (var r in results)
            {
                string source = r.Source == ProviderResult.Direct ? L.T("sunucu", "server") : r.Source ?? "-";
                Console.WriteLine($"== {r.Name}{(r.Plan is null ? "" : $" ({r.Plan})")} | {L.T("hesap", "account")}: {Format.MaskEmail(r.Account)} | {L.T("kaynak", "source")}: {source}");
                if (r.Error is not null) Console.WriteLine($"   {L.T("HATA", "ERROR")}: {r.Error}");
                foreach (var w in r.Windows)
                    Console.WriteLine($"   {w.Label}: {Format.Percent(w.RemainingPercent)} {L.T("kaldı", "left")} | {Format.Reset(w)}");
                if (r.Usage is { } usage)
                {
                    Console.WriteLine("   " + L.T("kalan hak: bildirilmiyor", "remaining: not reported"));
                    if (usage.Count == 0) Console.WriteLine("   " + L.T("bugün kullanılmadı", "not used today"));
                    foreach (var u in usage) Console.WriteLine($"   {L.T("bugün", "today")} {u.Model} ({u.Service}): {OpenCode.Detail(u)}");
                }
                if (r.CostLine is not null) Console.WriteLine($"   {r.CostLine}");
                if (r.Note is not null) Console.WriteLine($"   {L.T("not", "note")}: {r.Note}");
            }
            return results.Any(r => r.Error is not null) ? 1 : 0;
        }

        // --shot dosya.png: pencereyi ekranda açmadan resmini kaydeder.
        // --sample / --ornek [1|2|empty]: sunucuya sormadan örnek verilerle çizer (gerçek hesap bilgisi içermez).
        if (ValueOf(args, "--shot") is { } shotPath)
        {
            ApplicationConfiguration.Initialize();
            string? sample = Has(args, "--sample", "--ornek") ? ValueOf(args, "--sample") ?? ValueOf(args, "--ornek") ?? "1" : null;
            var data = sample is null ? Providers.FetchAllAsync().GetAwaiter().GetResult() : Sample(sample);
            using var form = new WidgetForm(new WidgetSettings());
            form.SetData(data, DateTime.Now, busy: false);
            using var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
            bmp.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }

        using var mutex = new Mutex(false, "CodexBarWin.SingleInstance");
        // --restart: dil değişince program kendini yeniden başlatır; eski kopyanın kapanmasını kısa süre bekle.
        bool isFirst;
        try { isFirst = mutex.WaitOne(Has(args, "--restart") ? 5000 : 0); }
        catch (AbandonedMutexException) { isFirst = true; }
        if (!isFirst) return 0;

        ApplicationConfiguration.Initialize();
        TrayApp.TestNotify = Has(args, "--test-notify", "--uyari-dene"); // deneme: ilk yenilemede örnek uyarı göster
        Application.Run(new TrayApp());
        return 0;
    }

    /// <summary>
    /// Örnek veri (gerçek hesap bilgisi yok). "1": her renk durumu (normal, uyarı, az kaldı, boş);
    /// "2": zor durumlar (hata yazısı, yedek yol, çok sayaç, uzun hesap adı); "empty": hiçbir araç kurulu değil.
    /// </summary>
    static List<ProviderResult> Sample(string kind)
    {
        var now = DateTime.Now;
        ProviderResult Make(string name, Color accent, string? plan, string account, params (string Label, double Used, TimeSpan Left)[] windows)
        {
            var r = new ProviderResult { Name = name, Accent = accent, Plan = plan, Account = account, Source = ProviderResult.Direct };
            foreach (var (label, used, left) in windows) r.Windows.Add(new UsageWindow(label, 100 - used, now + left));
            return r;
        }
        Color cClaude = Color.FromArgb(255, 138, 95), cCodex = Color.FromArgb(63, 224, 174),
              cAgy = Color.FromArgb(98, 174, 255), cCopilot = Color.FromArgb(181, 150, 255);
        string h5 = L.T("5 saatlik", "5-hour"), wk = L.T("Haftalık", "Weekly");

        if (kind.Equals("empty", StringComparison.OrdinalIgnoreCase)) return [];

        if (kind == "2")
        {
            var c2 = Make("Claude", cClaude, "Max 20x", "a-very-long-account-name.for-testing@example-company.com",
                (h5, 83, new TimeSpan(0, 41, 0)), (wk, 72, new TimeSpan(2, 3, 10, 0)), ($"{wk} (Fable)", 96, new TimeSpan(2, 3, 10, 0)),
                ($"{wk} (Sonnet)", 12, new TimeSpan(2, 3, 10, 0)), (L.T("Ek kullanım kredisi", "Extra usage credit"), 35, new TimeSpan(11, 0, 0, 0)));
            c2.Source = L.T("Claude Code aracı", "Claude Code CLI");
            c2.Note = L.T("Ek kullanım", "Extra usage") + ": 17.50 / 50.00 USD";
            c2.Cost = new CostSummary(1243.07, 15268.15, 3);
            var x2 = new ProviderResult
            {
                Name = "Codex", Accent = cCodex, Plan = "pro", Account = "user@example.com",
                Error = L.T("Codex girişi yok.", "Not signed in to Codex."),
            };
            var a2 = Make("Antigravity", cAgy, null, "user@example.com", ($"Gemini ({L.T("haftalık", "weekly")})", 55, new TimeSpan(4, 2, 0, 0)));
            var o2 = new ProviderResult { Name = "OpenCode", Accent = Color.FromArgb(255, 122, 182), Usage = [] };
            return [c2, x2, a2, o2];
        }

        var claude = Make("Claude", cClaude, "Max 5x", "user@example.com",
            (h5, 47, new TimeSpan(2, 32, 30)), (wk, 61, new TimeSpan(3, 0, 10, 0)), ($"{wk} (Fable)", 58, new TimeSpan(3, 0, 10, 0)));
        claude.Cost = new CostSummary(43.47, 268.15, 0);
        var codex = Make("Codex", cCodex, "plus", "user@example.com",
            (h5, 31, new TimeSpan(1, 22, 30)), (wk, 10, new TimeSpan(21, 12, 30)));
        codex.Note = L.T("3 adet ücretsiz sıfırlama hakkın var.", "You have 3 free limit reset(s) available.");
        codex.Cost = new CostSummary(0.05, 0.25, 0);
        var agy = Make("Antigravity", cAgy, null, "user@example.com",
            ($"Gemini ({L.T("haftalık", "weekly")})", 92, new TimeSpan(6, 20, 10, 0)),
            ($"Claude {L.T("ve", "and")} GPT ({L.T("haftalık", "weekly")})", 16, new TimeSpan(6, 23, 10, 0)));
        var copilot = Make("Copilot", cCopilot, L.T("ücretsiz", "free"), "example-user",
            (L.T("Sohbet", "Chat"), 0, new TimeSpan(15, 15, 10, 0)), (L.T("Kod tamamlama", "Completions"), 0, new TimeSpan(15, 15, 10, 0)));
        var open = new ProviderResult
        {
            Name = "OpenCode", Accent = Color.FromArgb(255, 122, 182),
            Usage =
            [
                new("deepseek-v4.1-flash-free", "OpenCode", 42, 1_286_774, 0), new("nemotron-3.5-super-vl-120b-a12b", "NVIDIA", 9, 151_820, 0),
                new("kimi-k3.1-pro", "NVIDIA", 3, 0, 3), new("qwen4-35b-a3b", "NVIDIA", 2, 14_736, 1), new("glm-5.3-flash", "NVIDIA", 1, 0, 1),
            ],
        };
        return [claude, codex, agy, copilot, open];
    }
}
