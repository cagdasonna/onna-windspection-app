# Orijinal videolarla test – 14.12.2026

Kaynak: `E:\360-videos` (cagdas-nb), klasör adı `Saha-Türbin-Kanat-Bölüm`.

| Kayıt | Lens dosyaları | LRV | Studio 360 çıktısı |
|---|---|---|---|
| Akyel2-T1-a-LE | 2 × 2944×2880 H.264 29.97 fps, 60 Mbps, 317.6 s | 768×384, 15 fps | **7680×3840** HEVC, 120 Mbps, 289.1 s, 4.3 GB |
| Akyel2-T3-c-TE | aynı | aynı | **5888×2944**, 283.3 s, 4.2 GB |

## Bulgular

1. **Studio çıktı çözünürlüğü kayıttan kayda değişiyor** (8K ve 5.9K). Uygulama master
   çözünürlüğünü dosyadan okuyor; bulgular normalize (U,V) tutulduğu için sorun değil.
2. **Studio başı kırpıyor.** T1-A-LE'de master zamanı = lens zamanı − 16.38 s.
   Ses zarfı çapraz korelasyonuyla otomatik bulundu, LCD okumasıyla doğrulandı
   (master 120 s'de ekranda +37.75 m, lens 136.1 s'de +37.75 m). → `Recording.MasterOffsetSeconds`.
3. **LCD, arka lens (`_10_`) görüntüsünde sabit yerde ve 180° ters.** Dikişli 360 videoda ufuk
   sabitlendiği için LCD kayıyor; bu yüzden metraj ham lens dosyasından okunmalı.
   T3-C-TE'de de aynı yerde (±10 px, hizalama bunu düzeltiyor).
4. **LCD OCR (`tools/lcd-ocr`)**: Tesseract bu nokta-vuruşlu, bulanık ekranı okuyamadı.
   Şablon eşleştirme + hız tutarlılık filtresiyle 635 anahtar karenin 353'ü kabul edildi
   (56 s, 4 çekirdek, GPU yok). 60–290 s aralığı (robot kanatta ilerlerken) neredeyse tam kapsandı.
   Kalan hatalar:
   - Lamba ekranı patlattığında (başlangıç ve ~170 s, robot dönüşü) okuma yok ya da onlar basamağı düşüyor.
   - Tek basamaklı metrelerde (<10 m) baştaki boş basamak karışıyor.
   - Ekran değer değiştirirken yakalanan kareler bulanık.
   Çözüm adayları: tüm kareleri (yalnız anahtar kare değil) okumak, Viterbi/hareket modeliyle
   tek bir ileri-geri yol seçmek, daha fazla etiket (her rakamdan ≥5 örnek), pozlama kontrolü.
5. Bulguya metraj yazılırken yalnız ±0.5 s içindeki **gerçek LCD okuması** kullanılmalı (Cagdas'ın
   kuralı); arada kalanlar `Interpolated` olarak işaretlenir.
