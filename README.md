# Onna Windspection App

Windows masaüstü uygulaması: Insta360 ONE RS 1-Inch 360 kanat içi videolarını yerelde (6K) inceleme,
dikdörtgenle bulgu işaretleme, robot LCD'sinden metraj, türbin raporu ve (en son) Onna Portal'a aktarım.
Tasarım dokümanı: https://claude.ai/artifact/1Quq8VriYj5ceywqZVCjFP

## Yapı

| Proje | İçerik |
| --- | --- |
| `src/Windspection.Core` | Veri modeli (Saha → Türbin → Kanat → Kanat Bölümü, Denetim, Kayıt, Bulgu), 360° geometri, Insta360 dosya tarayıcı, Portal inceleme listesi içe aktarma, kayıt ↔ plan eşleştirme, mesafe eğrisi, bulgu kataloğu, Portal sözleşmeleri (stub) |
| `src/Windspection.Data` | SQLite (EF Core) yerel veritabanı |
| `src/Windspection.App` | WPF arayüz (şu an: içe aktar ve eşleştir ekranı) |
| `tests/Windspection.Core.Tests` | xUnit testleri |

## Derleme (Windows)

```
dotnet build
dotnet test
dotnet run --project src/Windspection.App
```

.NET 8 SDK gerekir. Linux'ta çekirdek ve testler çalışır; WPF projesi `EnableWindowsTargeting` ile derlenir ama yalnız Windows'ta çalışır.

## Kurallar

- Bulgu konumu çözünürlükten bağımsız saklanır: video zamanı (s) + equirect üzerinde 0–1 normalize köşe noktaları. 4K/2K kopya aynı 6K master'dan aynı başlangıç ve kare hızıyla üretilmelidir.
- Konvansiyon: U = 0.5 ileri (robot yönü), V = 0 yukarı; yaw sağa pozitif, pitch yukarı pozitif.
- Metraj robot LCD'sinden okunur; ara değer (Interpolated) ayrıca işaretlenir, ekip tam LCD değerini ister.
- Portal API en son yapılacak; `IPortalClient` + `FileExportPortalClient` (JSON'a yazan yer tutucu) hazır.

## İnceleme ekranı (360°)

Ana pencerede **İnceleme (360°)** → **Kayıtlar / 360 oluştur** penceresi açılır: video klasöründeki
(ör. `E:\360-videos`, ilk açılışta uygulamanın üstündeki klasörlerden bulunur, "Klasörü değiştir…" ile
seçilir) her kayıt klasörü bir satır; **Aç: Studio 360** / **Aç: Uygulama 360** videoyu incelemede açar.

- Sürükle: etrafa bak · Tekerlek: yakınlaş · **Shift+sürükle** veya **R**: dikdörtgen çiz → bulgu formu
- Space oynat/duraklat · ←/→ 1 sn · listede çift tık: bulgunun zamanına ve bakış yönüne git
- Metraj: video açılınca arka lens dosyasındaki robot ekranı arka planda okunur (sağ altta durum).
  Ekran 10 m'nin altında `+D.DD`, üstünde `+DD.DD` yazar; ikisi de okunur. Parlayan (doymuş) kareler
  ve komşularından sapan okumalar atılır. Okumalar lens dosyası için, Studio/uygulama videosu ile lens
  arasındaki zaman kayması video için ayrı önbelleklenir (`%LOCALAPPDATA%\Windspection\lcd`).
  Bulgu ±0,5 sn içindeki okumayı alır, yoksa iki okuma arasından "tahmin"; okuma aralığı dışındaysa
  formda nedeni yazar ve elle girilir.
- Gereken: `ffmpeg.exe` uygulama klasöründe veya PATH'te (ffprobe gerekmez). Dağıtım: self-contained win-x64 publish, .NET kurulumu gerekmez.
- Oynatma 3840×1920'de, duraklatınca kare tam çözünürlükte (≤ 8192 px) yeniden çözülür.

## Kurulum ve klasör düzeni (tek sürüm)

```
<kök>\
  uygulama\            Windspection.App.exe, ffmpeg.exe, MediaSDK\ (MediaSDKTest.exe + models\)
  saha-bilgileri\      Portal inceleme listeleri (xlsx), saha/türbin bilgileri
  libs\                Insta360 SDK zip'leri (MediaSDK, CameraSDK, MetaData SDK)
  test-ciktilari\      geliştirme sırasında üretilen test kareleri
  eski\                kaldırılan eski sürümler (elle silinebilir)
<Saha-Türbin-Kanat-Bölüm>\   kayıt klasörleri: VID_…_00_/_10_ insv, LRV, …-360.mp4
```

Güncelleme: `uygulama\Windspection.App.exe` yerinde değiştirilir; çalışan eski exe önce `eski\` altına taşınır.

**360 oluştur:** Kayıtlar penceresinde satırdaki **360 oluştur**. Alt panelde ilerleme çubuğu, geçen/kalan
süre, MediaSDK günlüğü ve **Durdur**; pencere kapatılsa da işlem sürer. MediaSDK ile 5888×2944 H.265,
FlowState kapalı (görüntü robota sabit). Çıktı: `<klasör adı>-360.mp4` (Studio dosyası varsa `-360-sdk.mp4`), günlük `….log`.

**Boyut (tahmini):** Dikdörtgen çizilince sonraki ~1 sn (15 kare) içinde dört köşe ve merkez takip edilir,
kanat ekseni düzeltilir, köşeler metrajdan bilinen ilerlemeyle 3B'de bulunur. Kareler arası fark > %20 ise doldurulmaz.
