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
