# CodexBar for Windows

Kullandığın yapay zekâ kodlama araçlarında ne kadar kullanım hakkın kaldığını ve ne zaman yenileneceğini gösteren küçük bir Windows programı. Saatin yanında bir simge, masaüstünde küçük bir pencere.

**[English](README.md)**

<img src="docs/screenshot-tr.png" alt="CodexBar for Windows penceresi" width="344">

*Görüntü, programın içindeki örnek verilerle alınmıştır.*

Desteklenenler:

| Hizmet | Ne gösterir |
|---|---|
| **Claude Code** (Pro / Max / Team aboneliği) | 5 saatlik ve haftalık hak, modele özel haftalık haklar, ek kullanım kredisi, paket, hesap |
| **Codex** (ChatGPT aboneliği) | 5 saatlik ve haftalık hak, ücretsiz sıfırlama hakları, paket, hesap |
| **Antigravity** (`agy` aracı) | model gruplarına göre haftalık haklar, hesap |
| **GitHub Copilot** (`gh` aracı üzerinden) | sohbet, kod tamamlama ve gelişmiş istek hakları, paket, hesap |
| **OpenCode** | bugünkü istek, token ve cevapsız kalan istek sayısı, model model (bağlı servisler kalan hak bildirmiyor) |

Claude ve Codex için ayrıca kullanımının **liste fiyatıyla karşılığını** (bugün ve son 30 gün) gösterir. Bu tutar bilgisayarındaki konuşma kayıtlarından hesaplanır; faturan değildir.

Bu, Peter Steinberger'in macOS için yazdığı [CodexBar](https://github.com/steipete/CodexBar)'dan esinlenen, resmî olmayan bağımsız bir projedir. Onunla ortak kodu yoktur; o projeyle de Anthropic, OpenAI, Google, GitHub ya da OpenCode ile de bir bağı yoktur.

## Kurulum

1. [Son sürüm](../../releases/latest) sayfasından indir:
   - `CodexBarWin-1.1.0-win-x64.exe`: her şey içinde, başka bir şey kurmak gerekmez (yaklaşık 48 MB).
   - `CodexBarWin-1.1.0-win-x64-small.exe`: çok küçük (yaklaşık 350 KB), ama [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0) kurulu olmalı.
2. Dosyayı istediğin yere koy ve çalıştır. Kurulum programı yok.
3. Program imzalı değil; Windows ilk açılışta uyarı verebilir: **Ek bilgi → Yine de çalıştır**.

Saatin yanında bir simge belirir, sağ alt köşede küçük pencere açılır.

## Gerekenler

- Windows 10 ya da 11, 64 bit.
- Aşağıdaki araçlardan en az biri, **kurulu ve giriş yapılmış** olmalı. Aracı bulunamayan hizmet hiç gösterilmez.

| Hizmet | Bilgisayarda ne olmalı |
|---|---|
| Claude | [Claude Code](https://docs.claude.com/en/docs/claude-code/overview), abonelikle giriş yapılmış (`claude` → `/login`). Sadece anahtarla (API key) kullananlarda gösterilecek abonelik hakkı yoktur. |
| Codex | [Codex CLI](https://github.com/openai/codex) ya da Codex uygulaması, ChatGPT hesabıyla giriş yapılmış. |
| Antigravity | `agy` komut satırı aracı, giriş yapılmış. |
| Copilot | [GitHub CLI](https://cli.github.com/) (`gh auth login`), Copilot'u olan bir hesapla (ücretsiz paket de olur). |
| OpenCode | [OpenCode](https://opencode.ai), en az bir kez açılmış. |

## Kullanım

- Simgeye **sol tık**: pencereyi göster ya da gizle. **Sağ tık**: menü.
- Pencereyi tutup istediğin yere sürükle; yerini hatırlar. Her zaman üstte durmaz.
- Büyük sayı ana hakkın **kullanılan** yüzdesidir; kalan yanında yazar. Kalan %40'ın altına inince gösterge sarı, %20'nin altında kırmızı olur. Kalanı %10'un altına düşen hizmetin bloğu kırmızıya döner ve **AZ KALDI** yazar.
- OpenCode farklıdır: büyük sayı **bugünkü istek sayısıdır**, hücreler de kalan hakkı değil isteklerin modellere dağılımını gösterir.
- Bilgiler 2 dakikada bir kendiliğinden yenilenir (Claude, Antigravity ve Copilot 5 dakikada bir). Yuvarlak ok hemen yeniler.
- Bir hak %80 kullanılınca, %95'te bir kez daha bildirim gelir. Menüden kapatılır (**Hak azalınca uyar**).
- **Windows açılışında başlat** ve **Dil** (Türkçe / English; varsayılan Windows dili) menüdedir.

## Gizlilik: neyi okur, nereye gönderir

Programın sunucusu yok, kullanım verisi toplamaz, güncelleme kontrolü yapmaz. Her şey senin bilgisayarında olur.

- **Claude:** `~/.claude/.credentials.json` içindeki giriş anahtarını okur ve sadece `api.anthropic.com` adresine, kalan hakkı ve hesap bilgisini sormak için gönderir. Olmazsa `claude -p /usage` komutunu çalıştırır.
- **Codex:** `~/.codex/auth.json` içindeki giriş anahtarını okur ve sadece `chatgpt.com` adresine gönderir. Olmazsa bilgisayardaki `codex app-server`'a sorar.
- **Antigravity:** `agy -p /usage --output-format json` komutunu çalıştırır; etkin hesap adını `~/.gemini/google_accounts.json` dosyasından okur.
- **Copilot:** `gh api copilot_internal/user` komutunu çalıştırır.
- **OpenCode:** bilgisayardaki kaydını (`~/.local/share/opencode/opencode.db`) sadece okumak için açar, istek ve token sayar. Hiçbir yere bir şey gönderilmez.
- **Harcama hesabı:** `~/.claude/projects/**/*.jsonl` ve `~/.codex/sessions` içindeki kullanım sayılarını okur. Bu dosyalardan hiçbir şey bilgisayardan çıkmaz. Herkese açık fiyat listesi günde bir kez `models.dev` adresinden indirilir.
- Anahtarlar sadece okunur; yazılmaz, yenilenmez, kaydedilmez. Bu sorguların hiçbiri yapay zekâya soru göndermez ve hakkından yemez.
- Program kendi adına `%LOCALAPPDATA%\CodexBarWin` klasörüne iki dosya yazar: `settings.json` (pencere yeri, seçenekler) ve `prices.json` (fiyat listesi).

Kaldırmak için: açtıysan önce **Windows açılışında başlat** işaretini kaldır, programdan çık, sonra exe dosyasını ve o klasörü sil.

## Sınırlar

- Kalan hakkın sorulduğu adresler **resmî ya da belgelenmiş değil**. Şirketler değiştirirse o hizmet, program güncellenene kadar çalışmaz.
- Claude sunucusu sık sorulunca bir süre cevap vermez; program o zaman son bilinen değeri notla gösterir.
- Windows 11'de %100 ekran ölçeğinde; Claude Max, ChatGPT Plus, Antigravity ve Copilot ücretsiz hesaplarıyla denendi. Başka paketler, takım hesapları ve başka ekran ölçekleri henüz denenmedi. Sorun bildirimi memnuniyetle karşılanır.
- Hizmet başına tek hesap.

## Komut satırı

```
CodexBarWin.exe                          programı başlatır
CodexBarWin.exe --dump                   sonuçları yazı olarak basıp çıkar
CodexBarWin.exe --dump --yedek           aynısı, yedek yolu zorlayarak
CodexBarWin.exe --shot resim.png         pencereyi açmadan resmini kaydeder
CodexBarWin.exe --shot resim.png --ornek aynısı, örnek verilerle (1, 2 ya da empty)
CodexBarWin.exe --lang tr|en             bu açılış için dili zorlar
CodexBarWin.exe --uyari-dene             ilk yenilemede örnek bir "hak azaldı" bildirimi gösterir
```

## Kaynaktan derleme

[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) gerekir, başka bağımlılık yok.

```powershell
git clone https://github.com/olcartaskin2-ctrl/codexbar-windows
cd codexbar-windows
dotnet build CodexBarWin\CodexBarWin.csproj -c Release
CodexBarWin\bin\Release\net9.0-windows\CodexBarWin.exe
```

Tek dosyalık sürümlerin komutları İngilizce açıklamada.

## Lisans ve teşekkür

[MIT](LICENSE).

- Fikir ve hizmet logolarının dosyaları [CodexBar](https://github.com/steipete/CodexBar)'dan (MIT, © Peter Steinberger); OpenCode logosu [OpenCode](https://github.com/sst/opencode)'dan (MIT). Bkz. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Claude, Codex, ChatGPT, Antigravity, Gemini, GitHub, Copilot ve OpenCode adları ve logoları sahiplerinin markalarıdır; sadece hizmetleri tanıtmak için kullanılmıştır.
