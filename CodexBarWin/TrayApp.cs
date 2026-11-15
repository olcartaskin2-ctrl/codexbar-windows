using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CodexBarWin;

/// <summary>Saat yanındaki simge, sağ tık menüsü ve arka planda düzenli yenileme.</summary>
sealed class TrayApp : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "CodexBarWin";
    static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(2);   // bilgileri yeniden çek
    static readonly TimeSpan RepaintEvery = TimeSpan.FromSeconds(30);  // "kalan süre" yazılarını tazele

    readonly NotifyIcon _tray;
    readonly WidgetSettings _settings = WidgetSettings.Load();
    readonly WidgetForm _widget;
    readonly System.Windows.Forms.Timer _refreshTimer = new();
    readonly System.Windows.Forms.Timer _repaintTimer = new();
    readonly ToolStripMenuItem _autoStart;

    List<ProviderResult> _data = new();
    DateTime? _updated;
    bool _busy;
    Icon? _icon;

    public TrayApp()
    {
        _widget = new WidgetForm(_settings);
        _ = _widget.Handle; // pencereyi önceden hazırla (arka plan işleri ekrana dönebilsin)
        _widget.RefreshRequested += () => _ = RefreshAsync(force: true);

        _autoStart = new ToolStripMenuItem(L.T("Windows açılışında başlat", "Start with Windows")) { Checked = IsAutoStart() };
        _autoStart.Click += (_, _) => { SetAutoStart(!_autoStart.Checked); _autoStart.Checked = IsAutoStart(); };

        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("Pencereyi göster / gizle", "Show / hide window"), null, (_, _) => { if (_widget.Visible) _widget.HideWidget(); else _widget.ShowWidget(activate: true); });
        menu.Items.Add(L.T("Şimdi yenile", "Refresh now"), null, (_, _) => _ = RefreshAsync(force: true));
        var notify = new ToolStripMenuItem(L.T("Hak azalınca uyar", "Warn when running low")) { Checked = _settings.Notify, CheckOnClick = true };
        notify.CheckedChanged += (_, _) => { _settings.Notify = notify.Checked; _settings.Save(); };
        menu.Items.Add(notify);
        menu.Items.Add(_autoStart);

        // Dil: değişince program kendini yeniden başlatır (bütün yazılar yeni dille gelsin diye).
        var lang = new ToolStripMenuItem("Dil / Language");
        foreach (var (code, label) in new[] { ((string?)null, L.T("Otomatik (Windows dili)", "Automatic (Windows language)")), ("tr", "Türkçe"), ("en", "English") })
        {
            var item = new ToolStripMenuItem(label) { Checked = _settings.Language == code };
            item.Click += (_, _) =>
            {
                if (_settings.Language == code) return;
                _settings.Language = code;
                _settings.Save();
                Restart();
            };
            lang.DropDownItems.Add(item);
        }
        menu.Items.Add(lang);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Çıkış", "Quit"), null, (_, _) => ExitThread());

        _tray = new NotifyIcon { Text = L.T("Kalan kullanım hakları", "AI usage limits"), ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleWidget(); };
        UpdateIcon();

        _refreshTimer.Interval = (int)RefreshEvery.TotalMilliseconds;
        _refreshTimer.Tick += (_, _) => _ = RefreshAsync(force: false);
        _refreshTimer.Start();

        _repaintTimer.Interval = (int)RepaintEvery.TotalMilliseconds;
        _repaintTimer.Tick += (_, _) => { if (_widget.Visible) _widget.Invalidate(); };
        _repaintTimer.Start();

        // Bilgisayar uykudan dönünce beklemeden yenile.
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (_settings.Visible) _widget.ShowWidget(activate: false);
        _ = RefreshAsync(force: true);
    }

    void Restart()
    {
        try
        {
            if (Environment.ProcessPath is { } exe)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--restart") { UseShellExecute = false });
        }
        catch { /* yeniden başlatılamazsa dil bir sonraki açılışta değişir */ }
        ExitThread();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && _widget.IsHandleCreated)
            _widget.BeginInvoke(() => _ = RefreshAsync(force: true));
    }

    void ToggleWidget()
    {
        // Pencere öndeyken simgeye tıklanırsa gizle; arkada kalmışsa öne getir; kapalıysa aç.
        bool wasInFront = _widget.Visible &&
                          (Form.ActiveForm == _widget || (DateTime.Now - _widget.LastDeactivated).TotalMilliseconds < 400);
        if (wasInFront) _widget.HideWidget();
        else _widget.ShowWidget(activate: true);
    }

    async Task RefreshAsync(bool force)
    {
        if (_busy) return;
        _busy = true;
        _widget.SetData(_data, _updated, busy: true);
        try
        {
            _data = await Task.Run(() => Providers.FetchAllAsync(force));
            _updated = DateTime.Now;
        }
        catch { /* tek tek hatalar zaten her hizmetin kartında gösteriliyor */ }
        finally
        {
            _busy = false;
            _widget.SetData(_data, _updated, busy: false);
            UpdateIcon();
            NotifyIfLow();
        }
    }

    // Hak azalınca sağ altta uyarı: %80 kullanılınca bir kez, %95 kullanılınca bir kez daha.
    // Sayaç sıfırlanıp %80'in altına inince yeniden uyarabilir hale gelir.
    static readonly int[] NotifyLevels = [80, 95];
    readonly Dictionary<string, int> _notified = new();

    /// <summary>Deneme (`--uyari-dene`): ilk yenilemede eşik %1'e iner, böylece uyarının nasıl göründüğü görülür.</summary>
    public static bool TestNotify { get; set; }

    void NotifyIfLow()
    {
        int[] levels = TestNotify ? [1, 95] : NotifyLevels;
        TestNotify = false;
        var lines = new List<string>();
        bool critical = false;
        foreach (var p in _data)
            foreach (var w in p.Windows)
            {
                string key = p.Name + "|" + w.Label;
                double used = 100 - w.RemainingPercent;
                int level = levels.LastOrDefault(l => used >= l);
                _notified.TryGetValue(key, out int before);
                _notified[key] = level;
                if (level <= before) continue;
                string reset = Format.ResetShort(w);
                lines.Add(L.T($"{p.Name} · {w.Label}: {Format.Percent(Math.Round(used))} kullanıldı", $"{p.Name} · {w.Label}: {Format.Percent(Math.Round(used))} used") +
                          (reset.Length > 0 ? L.T($", {reset} sonra yenilenir", $", resets in {reset}") : ""));
                critical |= level >= 95;
            }
        if (lines.Count == 0 || !_settings.Notify) return;
        _tray.ShowBalloonTip(8000, critical ? L.T("Kullanım hakkı bitmek üzere", "Usage limit almost reached") : L.T("Kullanım hakkı azalıyor", "Usage limit running low"),
            string.Join("\n", lines.Take(4)), critical ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    void UpdateIcon()
    {
        var withData = _data.Where(p => p.Windows.Count > 0).ToList();
        var worst = withData.OrderBy(p => p.Windows.Min(w => w.RemainingPercent)).FirstOrDefault();

        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var bars = worst?.Windows.Take(2).Select(w => (double?)w.RemainingPercent).ToList() ?? new() { null, null };
            int h = bars.Count == 1 ? 14 : 10;
            int y = bars.Count == 1 ? 9 : 4;
            foreach (var pct in bars)
            {
                using var track = new SolidBrush(Color.FromArgb(120, 150, 150, 150));
                g.FillRectangle(track, 1, y, 30, h);
                // Çubuk kullanılan kısmı gösterir (pencereyle aynı); renk kalan hakka göre seçilir.
                if (pct is double v && v < 100)
                {
                    using var fill = new SolidBrush(LevelColor(v));
                    g.FillRectangle(fill, 1, y, Math.Max(2, (float)(30 * (100 - v) / 100.0)), h);
                }
                y += h + 4;
            }
        }

        IntPtr handle = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(handle).Clone();
        DestroyIcon(handle);
        _tray.Icon = icon;
        _icon?.Dispose();
        _icon = icon;

        string tip = withData.Count == 0
            ? L.T("Kalan kullanım hakları", "AI usage limits")
            : string.Join("\n", withData.Select(p =>
            {
                string pct = Format.Percent(Math.Round(100 - p.Windows.Min(w => w.RemainingPercent)));
                return L.T($"{p.Name}: en çok {pct} kullanıldı", $"{p.Name}: up to {pct} used");
            }));
        _tray.Text = tip.Length > 120 ? tip[..120] : tip;
    }

    static Color LevelColor(double remaining) =>
        remaining > 50 ? Color.FromArgb(63, 185, 80)
        : remaining > 20 ? Color.FromArgb(210, 153, 34)
        : Color.FromArgb(248, 81, 73);

    static bool IsAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string;
    }

    static void SetAutoStart(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _refreshTimer.Stop();
        _repaintTimer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        _widget.Dispose();
        _icon?.Dispose();
        base.ExitThreadCore();
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}
