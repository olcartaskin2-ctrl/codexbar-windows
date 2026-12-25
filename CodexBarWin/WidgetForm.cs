using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexBarWin;

/// <summary>Pencerenin yeri ve açık/kapalı durumu; program kapanıp açılınca hatırlanır.</summary>
sealed class WidgetSettings
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>Hak azalınca sağ altta uyarı gösterilsin mi.</summary>
    public bool Notify { get; set; } = true;
    /// <summary>Arayüz dili: "tr", "en" ya da boş (Windows diline göre).</summary>
    public string? Language { get; set; }

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexBarWin", "settings.json");

    public static WidgetSettings Load()
    {
        try { return JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { /* ayar kaydedilemezse önemli değil */ }
    }
}

/// <summary>
/// Masaüstünde duran küçük bilgi penceresi ("hücreli" tema, 2026-11-15): çok koyu zemin, kartsız bloklar,
/// hücre hücre dolan pil gibi göstergeler, solda büyük kullanılan yüzde. Her zaman üstte durmaz;
/// fareyle tutup sürüklenir, yeri hatırlanır.
/// </summary>
sealed class WidgetForm : Form
{
    static readonly Color BgTop = Color.FromArgb(21, 21, 29), BgMid = Color.FromArgb(11, 11, 16), BgBottom = Color.FromArgb(8, 8, 11);
    static readonly Color Ink = Color.FromArgb(244, 244, 247);
    static readonly Color Soft = Color.FromArgb(216, 216, 224);
    static readonly Color Mute = Color.FromArgb(148, 148, 160);
    static readonly Color Dim = Color.FromArgb(98, 98, 110);
    static readonly Color Cell = Color.FromArgb(29, 29, 37), CellLow = Color.FromArgb(51, 25, 26);
    static readonly Color Warn = Color.FromArgb(247, 189, 74);
    static readonly Color Danger = Color.FromArgb(255, 92, 80);
    static readonly Color Ok = Color.FromArgb(61, 220, 132);
    static readonly Color Line = Color.FromArgb(17, 255, 255, 255), LineLow = Color.FromArgb(41, 255, 92, 80);
    // Pencerenin en üstündeki ince çizgi: dört hizmetin rengi yan yana
    static readonly Color[] Rainbow =
    [
        Color.FromArgb(255, 138, 95), Color.FromArgb(247, 189, 74), Color.FromArgb(63, 224, 174),
        Color.FromArgb(98, 174, 255), Color.FromArgb(181, 150, 255),
    ];

    const int WidthDip = 344;
    const int MainCells = 28, HalfCells = 16, WideCells = 36;
    const string GlyphRefresh = "", GlyphClose = "";

    readonly Font _fHeader = new("Segoe UI Semibold", 9.75f);
    readonly Font _fName = new("Segoe UI Semibold", 11.25f);
    readonly Font _fBig = Display(27f);
    readonly Font _fBigPct = Display(11.25f);
    readonly Font _fVal = Display(10.25f);
    readonly Font _fCap = new("Segoe UI", 7.5f);
    readonly Font _fCapBold = new("Segoe UI Semibold", 7.5f);
    readonly Font _fSub = new("Segoe UI Semibold", 8.25f);
    readonly Font _fSubSoft = new("Segoe UI", 8.25f);
    readonly Font _fAcc = new("Segoe UI", 7.9f);
    readonly Font _fTiny = new("Segoe UI", 6.5f, FontStyle.Bold);
    readonly Font _fMono = Mono(8.25f);
    readonly Font _fIcon = new("Segoe MDL2 Assets", 8.5f);

    readonly Dictionary<string, Image?> _logos = new();
    readonly WidgetSettings _settings;
    List<ProviderResult> _data = new();
    DateTime? _updated;
    bool _busy;
    Rectangle _refreshRect, _closeRect, _hoverRect;

    public event Action? RefreshRequested;
    public DateTime LastDeactivated { get; private set; }

    static bool HasFont(string name)
    {
        using var installed = new InstalledFontCollection();
        return installed.Families.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Büyük sayılar için dar ve tok yazı (Bahnschrift); yoksa Segoe UI'ya düşer.</summary>
    static Font Display(float size) =>
        HasFont("Bahnschrift SemiBold") ? new Font("Bahnschrift SemiBold", size)
        : HasFont("Bahnschrift") ? new Font("Bahnschrift", size, FontStyle.Bold)
        : new Font("Segoe UI Semibold", size * 0.93f);

    /// <summary>Eş aralıklı (terminal tipi) yazı; Cascadia yoksa Consolas'a düşer.</summary>
    static Font Mono(float size) => new(HasFont("Cascadia Mono") ? "Cascadia Mono" : "Consolas", size);

    public WidgetForm(WidgetSettings settings)
    {
        _settings = settings;
        Text = L.T("Kullanım hakları", "Usage limits");
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = false; // bilerek: her zaman üstte durmasın
        StartPosition = FormStartPosition.Manual;
        BackColor = BgMid;
        DoubleBuffered = true;
        KeyPreview = true;
        ClientSize = new Size(Px(WidthDip), Px(120));
    }

    int Px(float v) => (int)Math.Round(v * DeviceDpi / 96f);
    float Pf(float v) => v * DeviceDpi / 96f;

    /// <summary>Program açılırken pencere öne atlayıp yazı yazdığın yeri elinden almasın.</summary>
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80;        // Alt+Tab listesinde görünmesin
            cp.ClassStyle |= 0x20000;  // hafif gölge
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // pencerenin köşeleri yuvarlak
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        int border = 0x00362B2B; // koyu gri kenar çizgisi (BGR)
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
    }

    public void SetData(List<ProviderResult> data, DateTime? updated, bool busy)
    {
        _data = data;
        _updated = updated;
        _busy = busy;
        Relayout();
    }

    /// <summary>Pencereyi kaydedilmiş yerinde (yoksa sağ alt köşede) gösterir.</summary>
    public void ShowWidget(bool activate)
    {
        Relayout();
        if (!Visible)
        {
            var wa = Screen.PrimaryScreen!.WorkingArea;
            Location = _settings is { X: int x, Y: int y }
                ? new Point(x, y)
                : new Point(wa.Right - Width - Px(16), wa.Bottom - Height - Px(16));
            KeepOnScreen();
            Show();
        }
        if (activate) Activate();
        _settings.Visible = true;
        _settings.Save();
    }

    public void HideWidget()
    {
        Hide();
        _settings.Visible = false;
        _settings.Save();
    }

    void Relayout()
    {
        using (var g = CreateGraphics())
            ClientSize = new Size(Px(WidthDip), Render(g, draw: false));
        if (Visible) KeepOnScreen();
        Invalidate();
    }

    void KeepOnScreen()
    {
        var wa = Screen.FromRectangle(Bounds).WorkingArea;
        int x = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width));
        int y = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
        if (x != Left || y != Top) Location = new Point(x, y);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        LastDeactivated = DateTime.Now;
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e); // sürükleme bitti: yeni yeri hatırla
        KeepOnScreen();
        _settings.X = Left;
        _settings.Y = Top;
        _settings.Save();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideWidget(); } // Alt+F4 sadece gizler
        base.OnFormClosing(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hover = _closeRect.Contains(e.Location) ? _closeRect
            : _refreshRect.Contains(e.Location) ? _refreshRect : Rectangle.Empty;
        if (hover != _hoverRect) { _hoverRect = hover; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverRect != Rectangle.Empty) { _hoverRect = Rectangle.Empty; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !_closeRect.Contains(e.Location) && !_refreshRect.Contains(e.Location))
        {
            // Boş bir yerinden tutulunca pencereyi sürükle.
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, 2 /*HTCAPTION*/, 0);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (_closeRect.Contains(e.Location)) HideWidget();
            else if (_refreshRect.Contains(e.Location) && !_busy) RefreshRequested?.Invoke();
        }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, draw: true);

    const TextFormatFlags LeftFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    const TextFormatFlags RightFlags = LeftFlags | TextFormatFlags.Right;
    const TextFormatFlags WrapFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
    const TextFormatFlags CenterFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

    /// <summary>Hak azaldıkça renk değişir: bolken verilen renk, azalınca sarı, bitmek üzereyken kırmızı.</summary>
    static Color StateColor(double remaining, Color normal) =>
        remaining < 20 ? Danger : remaining < 40 ? Warn : normal;

    static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    static Color Alpha(double a, Color c) => Color.FromArgb((int)Math.Round(a * 255), c);

    static int TextWidth(Graphics g, string s, Font f) =>
        TextRenderer.MeasureText(g, s, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

    /// <summary>Yazının üst kenarından taban çizgisine (harflerin oturduğu çizgi) olan uzaklık.</summary>
    static int Ascent(Graphics g, Font f)
    {
        var fam = f.FontFamily;
        return (int)Math.Round(f.GetHeight(g) * fam.GetCellAscent(f.Style) / fam.GetLineSpacing(f.Style));
    }

    // Türkçe büyük harfe çevirirken i → İ olur; marka adları ve İngilizce sözcükler bundan muaf tutulur.
    static readonly HashSet<string> EnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Gemini", "Antigravity", "Copilot", "Claude", "Codex", "individual", "enterprise", "business",
        "premium", "limited", "flash", "mini", "plus", "pro", "max", "team", "ultra",
    };

    static string Upper(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"[\p{L}\d]+",
        m => EnglishWords.Contains(m.Value) || !L.Turkish ? m.Value.ToUpperInvariant() : m.Value.ToUpper(L.Culture));

    /// <summary>Pencereyi çizer; draw=false iken sadece gereken yüksekliği hesaplar.</summary>
    int Render(Graphics g, bool draw)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = Px(WidthDip), padX = Px(16), y = 0;

        if (draw)
        {
            // Zemin: sol üstte hafif aydınlık, aşağı doğru simsiyaha giden geçiş
            var full = new Rectangle(0, 0, w, Math.Max(1, ClientSize.Height));
            using (var bg = new LinearGradientBrush(full, BgTop, BgBottom, 72f))
            {
                bg.InterpolationColors = new ColorBlend
                {
                    Colors = [BgTop, BgMid, BgBottom],
                    Positions = [0f, 0.38f, 1f],
                };
                g.FillRectangle(bg, full);
            }
            // En üstte dört hizmetin renginden ince çizgi
            var rr = new Rectangle(0, 0, w, Px(2));
            using var rb = new LinearGradientBrush(new Rectangle(-1, 0, w + 2, Px(2)), Rainbow[0], Rainbow[^1], 0f);
            rb.InterpolationColors = new ColorBlend { Colors = Rainbow, Positions = [0f, 0.28f, 0.52f, 0.76f, 1f] };
            g.FillRectangle(rb, rr);
        }
        y += Px(2);

        // Üst satır: durum noktası + başlık + yenile + gizle
        int btn = Px(25), headTop = y + Px(9);
        _closeRect = new Rectangle(w - Px(12) - btn, headTop, btn, btn);
        _refreshRect = new Rectangle(_closeRect.Left - btn - Px(6), headTop, btn, btn);
        if (draw)
        {
            bool overClose = _hoverRect != Rectangle.Empty && _hoverRect == _closeRect;
            bool overRefresh = _hoverRect != Rectangle.Empty && _hoverRect == _refreshRect;
            foreach (var (rect, over, hot) in new[] { (_refreshRect, overRefresh, Color.White), (_closeRect, overClose, Danger) })
            {
                using var bp = RoundRect(rect, Px(8));
                using (var fill = new SolidBrush(over ? Alpha(hot == Danger ? 0.22 : 0.11, hot) : Alpha(0.045, Color.White)))
                    g.FillPath(fill, bp);
                using var pen = new Pen(Alpha(0.06, Color.White), 1f);
                g.DrawPath(pen, bp);
            }

            // Yeşil: her şey yolunda, sarı: bir hizmette sorun var, gri: henüz bilgi yok
            Color live = _data.Count == 0 ? Dim : _data.Any(p => p.Error is not null) ? Warn : Ok;
            int dot = Px(7);
            float dy = headTop + (btn - dot) / 2f;
            using (var halo = new SolidBrush(Alpha(0.15, live)))
                g.FillEllipse(halo, padX - Px(3), dy - Px(3), dot + Px(6), dot + Px(6));
            using (var b = new SolidBrush(live))
                g.FillEllipse(b, padX, dy, dot, dot);
            TextRenderer.DrawText(g, L.T("Kullanım hakları", "Usage limits"), _fHeader,
                new Rectangle(padX + dot + Px(9), headTop, _refreshRect.Left - padX - dot - Px(15), btn),
                Color.FromArgb(230, 230, 236), LeftFlags | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, GlyphRefresh, _fIcon, _refreshRect,
                _busy ? Dim : overRefresh ? Ink : Color.FromArgb(160, 160, 172), CenterFlags);
            TextRenderer.DrawText(g, GlyphClose, _fIcon, _closeRect,
                overClose ? Color.White : Color.FromArgb(160, 160, 172), CenterFlags);
        }
        y = headTop + btn + Px(8);

        if (_data.Count == 0)
        {
            // Bilgi geldi ama hiçbir hizmet yok: desteklenen araçlardan hiçbiri kurulu değil.
            string msg = _updated is not null && !_busy
                ? L.T("Desteklenen araçlardan hiçbiri bulunamadı. Claude Code, Codex, Antigravity (agy), OpenCode ya da GitHub CLI (gh) kurup giriş yaptıktan sonra yenile.",
                      "None of the supported tools were found. Install and sign in to Claude Code, Codex, Antigravity (agy), OpenCode or GitHub CLI (gh), then refresh.")
                : _busy ? L.T("Bilgiler alınıyor…", "Loading…") : L.T("Henüz bilgi yok", "No data yet");
            int mh = TextRenderer.MeasureText(g, msg, _fSubSoft, new Size(w - 2 * padX, int.MaxValue), WrapFlags).Height;
            if (draw)
            {
                HLine(g, Line, 0, w, y, dashed: false);
                TextRenderer.DrawText(g, msg, _fSubSoft, new Rectangle(padX, y + Px(11), w - 2 * padX, mh), Mute, WrapFlags);
            }
            y += mh + Px(22);
        }

        foreach (var p in _data)
        {
            int h = Block(g, p, padX, y, w - 2 * padX, draw: false);
            if (draw)
            {
                bool low = p.Windows.Any(win => win.RemainingPercent < 10);
                var area = new Rectangle(0, y, w, h);
                var old = g.Clip;
                g.SetClip(area);
                if (low)
                {
                    // Az kalan blok: soldan yayılan kırmızı ışık + sol kenarda kırmızı şerit
                    float r = (float)Math.Sqrt((double)w * w + h * h / 4.0);
                    Glow(g, new PointF(0, y + h / 2f), r, Danger, [0f, 0.38f, 1f], [0, 13, 52]);
                    using var bar = new SolidBrush(Danger);
                    g.FillRectangle(bar, 0, y, Px(3), h);
                }
                else
                {
                    // Bloğun sol üst köşesinden hizmetin renginde çok hafif ışık
                    float r = 0.46f * (float)Math.Sqrt((double)w * w + (double)h * h);
                    Glow(g, new PointF(0, y), r, p.Accent, [0f, 1f], [0, 28]);
                }
                g.Clip = old;
                HLine(g, low ? LineLow : Line, 0, w, y, dashed: false);
                Block(g, p, padX, y, w - 2 * padX, draw: true);
            }
            y += h;
        }

        // Alt satır
        string status = _busy ? L.T("Yenileniyor…", "Refreshing…")
            : _updated is DateTime u ? L.T($"Son güncelleme {u:HH:mm} · kendiliğinden yenilenir", $"Updated {u:HH:mm} · refreshes automatically") : "";
        if (draw)
        {
            HLine(g, Line, 0, w, y, dashed: false);
            TextRenderer.DrawText(g, status, _fCap, new Rectangle(padX, y + Px(7), w - 2 * padX, _fCap.Height + Px(2)),
                _busy ? Soft : Dim, CenterFlags);
        }
        y += Px(7) + _fCap.Height + Px(9);
        return y;
    }

    static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Ortası renkli, kenara doğru sönen yuvarlak ışık. positions: 0 = kenar, 1 = merkez.</summary>
    static void Glow(Graphics g, PointF center, float radius, Color color, float[] positions, int[] alphas)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        using var brush = new PathGradientBrush(path) { CenterPoint = center };
        brush.InterpolationColors = new ColorBlend
        {
            Colors = alphas.Select(a => Color.FromArgb(a, color)).ToArray(),
            Positions = positions,
        };
        g.FillPath(brush, path);
    }

    void HLine(Graphics g, Color color, int x1, int x2, int y, bool dashed)
    {
        using var pen = new Pen(color, 1f);
        if (dashed) pen.DashPattern = [3f, 3f];
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        g.DrawLine(pen, x1, y, x2, y);
        g.SmoothingMode = old;
    }

    /// <summary>
    /// Hücre hücre dolan gösterge. Dolu hücreler soldan sağa koyudan parlağa gider; yarım dolan son hücre soluk
    /// görünür; tip=true ise en son dolu hücre daha parlak çizilir.
    /// </summary>
    void DrawCells(Graphics g, RectangleF area, int count, double percent, Color color, Color empty, float radius, bool tip)
    {
        float gap = Pf(2.5f);
        float cw = (area.Width - gap * (count - 1)) / count;
        double full = Math.Clamp(percent, 0, 100) * count / 100.0;
        int on = (int)Math.Floor(full + 1e-9);
        double part = full - on;
        for (int i = 0; i < count; i++)
        {
            Color c;
            if (i < on)
            {
                double t = on > 1 ? i / (double)(on - 1) : 1;
                c = Blend(Blend(color, Color.Black, 0.42), color, t);
                if (tip && i == on - 1) c = Blend(color, Color.White, 0.28);
            }
            else if (i == on && part >= 0.35) c = Blend(empty, color, 0.38);
            else c = empty;
            var r = new RectangleF(area.X + i * (cw + gap), area.Y, cw, area.Height);
            using var path = RoundRect(r, radius);
            using var b = new SolidBrush(c);
            g.FillPath(b, path);
        }
    }

    /// <summary>Tek bir hizmetin bloğunu çizer; kullandığı yüksekliği döndürür.</summary>
    int Block(Graphics g, ProviderResult p, int x, int top, int width, bool draw)
    {
        int y = top + Px(9);
        bool low = p.Windows.Any(win => win.RemainingPercent < 10);
        Color empty = low ? CellLow : Cell;
        Color line = low ? LineLow : Line;

        void Text(string s, Font f, Color c, int xx, int yy, int ww, TextFormatFlags fl)
        {
            if (draw && ww > 0) TextRenderer.DrawText(g, s, f, new Rectangle(xx, yy, ww, f.Height + Px(2)), c, fl);
        }

        int Wrapped(string s, Font f, Color c, int xx, int yy, int ww)
        {
            int h = TextRenderer.MeasureText(g, s, f, new Size(ww, int.MaxValue), WrapFlags).Height;
            if (draw) TextRenderer.DrawText(g, s, f, new Rectangle(xx, yy, ww, h), c, WrapFlags);
            return h;
        }

        // ---- Üst satır: logo kutusu + ad + paket etiketi (+ AZ KALDI) + sağda hesap ----
        int chip = Px(24);
        if (draw)
        {
            var cr = new Rectangle(x, y, chip, chip);
            using (var cp = RoundRect(cr, Px(8)))
            {
                Color deep = Color.FromArgb(17, 17, 24), deeper = Color.FromArgb(12, 12, 18);
                using var fill = low
                    ? new LinearGradientBrush(cr, Color.FromArgb(74, 28, 26), Color.FromArgb(42, 17, 16), 90f)
                    : new LinearGradientBrush(cr, Blend(deep, p.Accent, 0.30), Blend(deeper, p.Accent, 0.12), 90f);
                g.FillPath(fill, cp);
                using var pen = new Pen(low ? Alpha(0.40, Danger) : Alpha(0.34, p.Accent), 1f);
                g.DrawPath(pen, cp);
            }
            DrawLogo(g, p, cr, low ? Color.FromArgb(255, 138, 128) : Blend(p.Accent, Color.White, 0.18));
        }

        int nameX = x + chip + Px(8);
        int nameY = y + (chip - _fName.Height) / 2;
        int accW = string.IsNullOrEmpty(p.Account) ? 0 : Math.Min(TextWidth(g, p.Account!, _fAcc), width / 2);
        int avail = width - chip - Px(8) - (accW > 0 ? accW + Px(8) : 0);
        int nameW = Math.Min(TextWidth(g, p.Name, _fName), avail);
        Text(p.Name, _fName, Ink, nameX, nameY, avail, LeftFlags);

        int cx = nameX + nameW + Px(7);
        void Pill(string label, bool alarm)
        {
            int pw = TextWidth(g, label, _fTiny) + Px(13);
            if (cx + pw > nameX + avail) return;
            int ph = _fTiny.Height + Px(4);
            var pr = new Rectangle(cx, y + (chip - ph) / 2, pw, ph);
            if (draw)
            {
                using (var pp = RoundRect(pr, ph / 2f))
                {
                    using Brush fill = alarm
                        ? new LinearGradientBrush(pr, Color.FromArgb(255, 122, 110), Color.FromArgb(255, 82, 70), 90f)
                        : new SolidBrush(Alpha(0.15, p.Accent));
                    g.FillPath(fill, pp);
                }
                TextRenderer.DrawText(g, label, _fTiny, pr,
                    alarm ? Color.FromArgb(26, 6, 5) : Blend(p.Accent, Color.White, 0.15), CenterFlags);
            }
            cx += pw + Px(5);
        }
        if (low) Pill(L.T("AZ KALDI", "LOW"), alarm: true);
        if (!string.IsNullOrEmpty(p.Plan)) Pill(Upper(p.Plan!), alarm: false);

        if (p.Usage is not null) // hesap yerine: bu hizmet kalan hakkı söylemiyor
            Text(L.T("kalan hak bildirilmiyor", "remaining not reported"), _fCap, Dim, x + width / 2, y + (chip - _fCap.Height) / 2, width - width / 2, RightFlags);
        if (accW > 0)
            Text(p.Account!, _fAcc, Dim, x + width - accW, y + (chip - _fAcc.Height) / 2, accW, RightFlags);
        y += chip;

        if (p.Error is not null)
            y += Px(6) + Wrapped(p.Error, _fCap, Danger, x, y + Px(6), width);

        // ---- Ana sayaç: solda büyük kullanılan yüzde, sağda hücreli gösterge + altında açıklama ----
        var primary = p.Windows.FirstOrDefault();
        if (primary is not null)
        {
            y += Px(6);
            double used = Math.Round(100 - primary.RemainingPercent);
            Color m = StateColor(primary.RemainingPercent, p.Accent);
            int bigCol = Px(70), gx = x + bigCol + Px(8), gw = width - bigCol - Px(8);
            int slotH = Px(17), rowH = slotH + Px(5) + _fCap.Height;

            if (draw)
            {
                // Göstergenin yuvası: koyu, ince çerçeveli, yuvarlak köşeli
                var slot = new RectangleF(gx, y, gw, slotH);
                using (var sp = RoundRect(slot, Pf(7)))
                {
                    using var fill = new SolidBrush(Alpha(low ? 0.30 : 0.38, Color.Black));
                    g.FillPath(fill, sp);
                    using var pen = new Pen(low ? Alpha(0.18, Danger) : Alpha(0.05, Color.White), 1f);
                    g.DrawPath(pen, sp);
                }
                float inset = Pf(3) + 1;
                DrawCells(g, new RectangleF(gx + inset, y + inset, gw - 2 * inset, slotH - 2 * inset),
                    MainCells, 100 - primary.RemainingPercent, m, empty, Pf(2), tip: true);

                // Büyük sayı: tabanı satırın altına oturur, yanında küçük % işareti
                string num = used.ToString("0", CultureInfo.InvariantCulture);
                int baseline = y + rowH - Px(6);
                int numW = TextWidth(g, num, _fBig);
                TextRenderer.DrawText(g, num, _fBig, new Rectangle(x - Px(2), baseline - Ascent(g, _fBig), bigCol + Px(8), _fBig.Height),
                    m, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.NoClipping);
                TextRenderer.DrawText(g, "%", _fBigPct,
                    new Rectangle(x - Px(2) + numW + Px(1), baseline - Ascent(g, _fBigPct), Px(20), _fBigPct.Height),
                    Blend(Color.FromArgb(12, 12, 16), m, 0.62), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.NoClipping);
            }

            int capY = y + slotH + Px(5);
            int lw = Math.Min(TextWidth(g, primary.Label, _fCapBold), gw);
            Text(primary.Label, _fCapBold, Ink, gx + Px(1), capY, gw, LeftFlags);
            string info = L.T(" · kalan " + Format.Percent(100 - used), " · " + Format.Percent(100 - used) + " left");
            int iw = TextWidth(g, info, _fCap);
            Text(info, _fCap, Mute, gx + Px(1) + lw, capY, gw - lw, LeftFlags);
            string reset = Format.ResetShort(primary);
            if (reset.Length > 0)
            {
                string rtext = L.T("yenilenme ", "resets in ") + reset;
                int free = gw - lw - iw - Px(8);
                if (TextWidth(g, rtext, _fCap) > free) rtext = reset; // sığmıyorsa sadece süre
                Text(rtext, _fCap, Mute, gx + lw + iw + Px(6), capY, gw - lw - iw - Px(7), RightFlags);
            }
            y += rowH;
        }

        // ---- Kalan hak bildirmeyen hizmet (OpenCode): bugünkü kullanım ----
        if (p.Usage is { } usage) y = UsageBody(g, p, usage, x, y, width, draw, Text);

        // ---- Diğer sayaçlar + not: kesik çizginin altında, küçük hücreli göstergelerle ----
        var subs = p.Windows.Skip(1).ToList();
        if (subs.Count > 0 || p.Note is not null)
        {
            y += Px(7);
            if (draw) HLine(g, line, x, x + width, y, dashed: true);
            y += Px(7);

            int miniH = Px(5);
            if (subs.Count == 1 && p.Note is null)
            {
                // Tek sayaç: ad + kalan + süre + yüzde tek satırda, altında geniş gösterge
                var win = subs[0];
                double used = Math.Round(100 - win.RemainingPercent);
                string pct = Format.Percent(used);
                int pw = TextWidth(g, pct, _fVal);
                Text(pct, _fVal, StateColor(win.RemainingPercent, Ink), x, y - Px(1), width, RightFlags);
                int right = x + width - pw - Px(10);
                string reset = Format.ResetShort(win);
                int rw = reset.Length > 0 ? TextWidth(g, reset, _fCap) : 0;
                if (rw > 0) Text(reset, _fCap, Dim, right - rw, y + Px(1), rw + Px(2), LeftFlags);
                int leftW = right - rw - Px(8) - x;
                int lw = Math.Min(TextWidth(g, win.Label, _fSub), leftW);
                Text(win.Label, _fSub, Soft, x, y, leftW, LeftFlags);
                Text(L.T(" · kalan " + Format.Percent(100 - used), " · " + Format.Percent(100 - used) + " left"), _fSubSoft, Mute, x + lw, y, leftW - lw, LeftFlags);
                y += _fSub.Height + Px(4);
                if (draw)
                    DrawCells(g, new RectangleF(x, y, width, miniH), WideCells, 100 - win.RemainingPercent,
                        StateColor(win.RemainingPercent, p.Accent), empty, miniH / 2f, tip: false);
                y += miniH;
            }
            else
            {
                // İki sütun: sayaçlar sırayla, varsa not en sonda
                int gapX = Px(16), colW = (width - gapX) / 2;
                int total = subs.Count + (p.Note is null ? 0 : 1);
                for (int i = 0; i < total; i += 2)
                {
                    int rowH = 0;
                    for (int k = i; k < Math.Min(i + 2, total); k++)
                    {
                        bool alone = k == total - 1 && k % 2 == 0;          // satırda tek kalan öge tüm genişliği alır
                        int ix = x + (k - i) * (colW + gapX), iw = alone ? width : colW;
                        int ih;
                        if (k < subs.Count)
                        {
                            var win = subs[k];
                            double used = Math.Round(100 - win.RemainingPercent);
                            string pct = Format.Percent(used);
                            int pw = TextWidth(g, pct, _fVal);
                            Text(win.Label, _fSub, Soft, ix, y, iw - pw - Px(6), LeftFlags);
                            Text(pct, _fVal, StateColor(win.RemainingPercent, Ink), ix, y - Px(1), iw, RightFlags);
                            int my = y + _fSub.Height + Px(4);
                            if (draw)
                                DrawCells(g, new RectangleF(ix, my, iw, miniH), alone ? WideCells : HalfCells,
                                    100 - win.RemainingPercent, StateColor(win.RemainingPercent, p.Accent), empty, miniH / 2f, tip: false);
                            int ly = my + miniH + Px(3);
                            Text(L.T("kalan " + Format.Percent(100 - used), Format.Percent(100 - used) + " left"), _fCap, Dim, ix, ly, iw / 2, LeftFlags);
                            Text(Format.ResetShort(win), _fCap, Dim, ix + iw / 2, ly, iw - iw / 2, RightFlags);
                            ih = ly + _fCap.Height - y;
                        }
                        else
                        {
                            // Not: hizmetin renginde soluk, yuvarlak köşeli kutu
                            int tw = iw - Px(18);
                            int th = TextRenderer.MeasureText(g, p.Note!, _fCap, new Size(tw, int.MaxValue), WrapFlags).Height;
                            ih = th + Px(11);
                            int slotH = Math.Max(ih, alone ? ih : _fSub.Height + Px(4) + miniH + Px(3) + _fCap.Height);
                            int ny = y + (slotH - ih) / 2;
                            if (draw)
                            {
                                using var np = RoundRect(new Rectangle(ix, ny, iw, ih), Px(8));
                                using var fill = new SolidBrush(Alpha(0.10, p.Accent));
                                g.FillPath(fill, np);
                                TextRenderer.DrawText(g, p.Note!, _fCap, new Rectangle(ix + Px(9), ny + Px(5), tw, th),
                                    Blend(p.Accent, Color.White, 0.12), WrapFlags);
                            }
                            ih = slotH;
                        }
                        rowH = Math.Max(rowH, ih);
                    }
                    y += rowH + (i + 2 < total ? Px(8) : 0);
                }
            }
        }

        if (p.Source is not null && p.Source != ProviderResult.Direct && p.Name is "Claude" or "Codex")
            y += Px(5) + Wrapped(L.T($"Yedek yol: {p.Source}", $"Fallback: {p.Source}"), _fCap, Dim, x, y + Px(5), width);

        // ---- Harcama: iki küçük kutucuk + sağda "liste fiyatı" ----
        if (p.Cost is { } cost)
        {
            y += Px(7);
            int ph = _fMono.Height + Px(5), col = x;
            foreach (var (label, value) in new[] { (L.T("BUGÜN", "TODAY"), cost.TodayUsd), (L.T("30G", "30D"), cost.Last30Usd) })
            {
                int lw = TextWidth(g, label, _fTiny);
                string v = "$" + value.ToString("N2", L.Culture);
                int vw = TextWidth(g, v, _fMono);
                int pw = Px(7) + lw + Px(5) + vw + Px(7);
                if (draw)
                {
                    using var pp = RoundRect(new Rectangle(col, y, pw, ph), Px(6));
                    using var fill = new SolidBrush(Alpha(0.045, Color.White));
                    g.FillPath(fill, pp);
                }
                Text(label, _fTiny, Dim, col + Px(7), y + (ph - _fTiny.Height) / 2 + Px(1), lw + Px(2), LeftFlags);
                Text(v, _fMono, Color.FromArgb(214, 214, 222), col + Px(7) + lw + Px(5), y + (ph - _fMono.Height) / 2, vw + Px(2), LeftFlags);
                col += pw + Px(6);
            }
            Text(L.T("liste fiyatı", "list price"), _fCap, Dim, col, y + (ph - _fCap.Height) / 2, x + width - col, RightFlags);
            y += ph;
        }

        return y + Px(10) - top;
    }

    /// <summary>
    /// Bugünkü kullanım: solda büyük istek sayısı, sağda hücrelerin modellere paylaştırıldığı gösterge,
    /// altta en çok kullanılan iki model, kalanlar tek satırda. Yüzde yazılmaz; kalan hak sanılmasın.
    /// </summary>
    int UsageBody(Graphics g, ProviderResult p, List<ModelUsage> usage, int x, int y, int width, bool draw,
        Action<string, Font, Color, int, int, int, TextFormatFlags> text)
    {
        // Sıradaki modelin tonu: en çok kullanılan parlak, sonrakiler giderek koyu
        Color Tone(int i) => Blend(p.Accent, Color.FromArgb(28, 24, 34), i switch { 0 => 0, 1 => 0.42, 2 => 0.62, _ => 0.74 });
        int total = usage.Sum(u => u.Requests), unanswered = usage.Sum(u => u.Unanswered);

        y += Px(6);
        int bigCol = Px(70), gx = x + bigCol + Px(8), gw = width - bigCol - Px(8);
        int slotH = Px(17), rowH = slotH + Px(5) + _fCap.Height;
        if (draw)
        {
            var slot = new RectangleF(gx, y, gw, slotH);
            using (var sp = RoundRect(slot, Pf(7)))
            {
                using var fill = new SolidBrush(Alpha(0.38, Color.Black));
                g.FillPath(fill, sp);
                using var pen = new Pen(Alpha(0.05, Color.White), 1f);
                g.DrawPath(pen, sp);
            }
            float inset = Pf(3) + 1, gap = Pf(2.5f), cw = (gw - 2 * inset - gap * (MainCells - 1)) / MainCells;
            for (int i = 0; i < MainCells; i++)
            {
                Color c = Cell;
                if (total > 0)
                {
                    // Hücrenin ortası hangi modelin payına düşüyorsa onun tonu
                    double at = (i + 0.5) * total / MainCells;
                    int k = 0;
                    for (double sum = usage[0].Requests; sum < at && k < usage.Count - 1; sum += usage[k].Requests) k++;
                    c = Tone(k);
                }
                using var path = RoundRect(new RectangleF(gx + inset + i * (cw + gap), y + inset, cw, slotH - 2 * inset), Pf(2));
                using var b = new SolidBrush(c);
                g.FillPath(b, path);
            }

            string num = total < 10_000 ? total.ToString(CultureInfo.InvariantCulture) : "9999";
            var font = num.Length > 3 ? _fName : _fBig;
            TextRenderer.DrawText(g, num, font, new Rectangle(x - Px(2), y + rowH - Px(6) - Ascent(g, font), bigCol + Px(8), font.Height),
                total > 0 ? p.Accent : Dim, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.NoClipping);
        }
        int capY = y + slotH + Px(5);
        string head = total == 0 ? L.T("Bugün kullanılmadı", "Not used today") : L.T("Bugünkü istek", total == 1 ? "Request today" : "Requests today");
        int hw = TextWidth(g, head, _fCapBold);
        text(head, _fCapBold, Ink, gx + Px(1), capY, gw, LeftFlags);
        long tokens = usage.Sum(u => u.Tokens);
        if (tokens > 0) text($" · {OpenCode.Short(tokens)} token{(L.Turkish ? "" : "s")}", _fCap, Mute, gx + Px(1) + hw, capY, gw - hw, LeftFlags);
        if (unanswered > 0) text(L.T($"{unanswered} cevapsız", $"{unanswered} unanswered"), _fCap, Warn, gx + gw / 2, capY, gw - gw / 2, RightFlags);
        y += rowH;
        if (usage.Count == 0) return y;

        y += Px(7);
        if (draw) HLine(g, Line, x, x + width, y, dashed: true);
        y += Px(7);
        int shown = Math.Min(2, usage.Count), gapX = Px(16), miniH = Px(5);
        int colW = shown == 1 ? width : (width - gapX) / 2;
        for (int i = 0; i < shown; i++)
        {
            var u = usage[i];
            int ix = x + i * (colW + gapX);
            string n = u.Requests.ToString(L.Culture);
            text(OpenCode.PrettyModel(u.Model), _fSub, Soft, ix, y, colW - TextWidth(g, n, _fVal) - Px(6), LeftFlags);
            text(n, _fVal, Ink, ix, y - Px(1), colW, RightFlags);
            int my = y + _fSub.Height + Px(4), ly = my + miniH + Px(3);
            if (draw) DrawCells(g, new RectangleF(ix, my, colW, miniH), shown == 1 ? WideCells : HalfCells, 100.0 * u.Requests / total, Tone(i), Cell, miniH / 2f, tip: false);
            text(u.Tokens > 0 ? $"{OpenCode.Short(u.Tokens)} token{(L.Turkish ? "" : "s")}" : L.T("cevap gelmedi", "no answer"), _fCap, Dim, ix, ly, colW * 2 / 3, LeftFlags);
            text(u.Service, _fCap, Dim, ix + colW / 2, ly, colW - colW / 2, RightFlags);
        }
        y += _fSub.Height + Px(4) + miniH + Px(3) + _fCap.Height;
        if (usage.Count > shown)
        {
            y += Px(6);
            var rest = usage.Skip(shown).ToList();
            text(L.T($"+{rest.Count} model: ", $"+{rest.Count} more: ") + string.Join(", ", rest.Select(u => $"{OpenCode.PrettyModel(u.Model)} {u.Requests}")),
                _fCap, Dim, x, y, width, LeftFlags);
            y += _fCap.Height;
        }
        return y;
    }

    /// <summary>Logoyu verilen renge boyayarak kutunun ortasına çizer; logo yoksa baş harfi yazar.</summary>
    void DrawLogo(Graphics g, ProviderResult p, Rectangle box, Color tint)
    {
        string key = p.Name.ToLowerInvariant();
        if (!_logos.TryGetValue(key, out var logo))
        {
            using var s = typeof(WidgetForm).Assembly.GetManifestResourceStream($"CodexBarWin.Assets.{key}.png");
            _logos[key] = logo = s is null ? null : Image.FromStream(s);
        }
        if (logo is null)
        {
            TextRenderer.DrawText(g, p.Name[..1], _fSub, box, tint, CenterFlags);
            return;
        }

        int size = box.Width - Px(10);
        var dest = new Rectangle(box.X + (box.Width - size) / 2, box.Y + (box.Height - size) / 2, size, size);
        // Logo beyaz + saydam; renk matrisiyle istenen renge çevrilir.
        var m = new ColorMatrix
        {
            Matrix00 = tint.R / 255f, Matrix11 = tint.G / 255f, Matrix22 = tint.B / 255f, Matrix33 = 1f, Matrix44 = 1f,
        };
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(m);
        var oldMode = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(logo, dest, 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attrs);
        g.InterpolationMode = oldMode;
        g.PixelOffsetMode = oldOffset;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _fHeader, _fName, _fBig, _fBigPct, _fVal, _fCap, _fCapBold, _fSub, _fSubSoft, _fAcc, _fTiny, _fMono, _fIcon })
                f.Dispose();
            foreach (var logo in _logos.Values) logo?.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}
