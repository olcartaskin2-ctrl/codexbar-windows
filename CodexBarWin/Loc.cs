using System.Globalization;

namespace CodexBarWin;

/// <summary>
/// Arayüz dili / UI language. Türkçe Windows'ta Türkçe, diğerlerinde İngilizce açılır;
/// ayarlardan ya da `--lang tr|en` ile zorlanabilir.
/// </summary>
static class L
{
    public static bool Turkish { get; private set; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";

    /// <summary>Sayı ve para biçimi için kültür.</summary>
    public static CultureInfo Culture { get; private set; } = Pick(Turkish);

    static CultureInfo Pick(bool tr) => CultureInfo.GetCultureInfo(tr ? "tr-TR" : "en-US");

    /// <param name="code">"tr", "en" ya da null/"auto" (Windows diline göre).</param>
    public static void Set(string? code)
    {
        Turkish = code?.Trim().ToLowerInvariant() switch
        {
            "tr" => true,
            "en" => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr",
        };
        Culture = Pick(Turkish);
        // Yazıların içindeki sayılar da (ör. "1.5-day") seçilen dile göre biçimlensin.
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentCulture = Culture;
    }

    public static string T(string tr, string en) => Turkish ? tr : en;

    /// <summary>Yüzde yazımı: Türkçede %47, İngilizcede 47%.</summary>
    public static string Percent(double v)
    {
        string n = Math.Abs(v - Math.Round(v)) < 0.05
            ? v.ToString("0", CultureInfo.InvariantCulture)
            : v.ToString("0.#", Culture);
        return Turkish ? "%" + n : n + "%";
    }

    /// <summary>Kalan süre: "3 gün 0 sa" / "3d 0h".</summary>
    public static string Duration(TimeSpan left) =>
        left.TotalDays >= 1 ? T($"{(int)left.TotalDays} gün {left.Hours} sa", $"{(int)left.TotalDays}d {left.Hours}h")
        : left.TotalHours >= 1 ? T($"{(int)left.TotalHours} sa {left.Minutes} dk", $"{(int)left.TotalHours}h {left.Minutes}m")
        : T($"{Math.Max(1, left.Minutes)} dk", $"{Math.Max(1, left.Minutes)}m");
}
