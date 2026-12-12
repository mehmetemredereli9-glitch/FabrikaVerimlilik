# Performans ve yük testi

Son ölçüm: 12.12.2026. Araçlar: [loadtest/yuk.js](../loadtest/yuk.js) (k6 senaryosu), [loadtest/kos.ps1](../loadtest/kos.ps1)
(yayınla, başlat, koştur, CPU / RAM örnekle).

```powershell
powershell -ExecutionPolicy Bypass -File loadtest/kos.ps1
```

Senaryo yalnızca yerel adrese çalışır. **Canlı demoya yük testi atmayın.**

## Ortam

| | |
|---|---|
| Makine | Intel i7-14650HX (24 mantıksal çekirdek), 16 GB RAM, Windows 11 |
| Uygulama | .NET 10, Release yayını, `Production`, SQLite (WAL), tek süreç |
| Veri | Demo verisi (son 30 gün, 270 vardiya kapanışı, yaklaşık 0,3 MB) |
| Yük üreteci | k6 2.4.0, **aynı makinede** (CPU'yu uygulamayla paylaşır) |

## Senaryo

- Sanal kullanıcıların %90'ı gezinir, her istekten sonra 1 sn bekler: %35 dashboard, %30 liste ekranı, %25 API GET,
  %10 duruş kaydı (formu aç, antiforgery token'ı al, POST).
- %10'u SignalR websocket kanalına bağlanır, 20 sn kalır, yeniden bağlanır.
- Oturum: yönetici ve mühendis hesabı bir kez giriş yapar, sanal kullanıcılar çerezi paylaşır. Yani giriş (PBKDF2)
  maliyeti ölçüme dahil **değildir**.

## Sonuçlar

| Koşu | Süre | Kullanıcı gelişi | Ort. | P95 | Hata | RPS | CPU (ort.) | RAM tepe |
|---|---|---|---|---|---|---|---|---|
| 50 kullanıcı | 60 sn | hepsi aynı anda | 4 ms | 9 ms | %0 | 49 | %1 | 248 MB |
| 100 kullanıcı | 60 sn | hepsi aynı anda | 6 ms | 19 ms | %0 | 98 | %2 | 282 MB |
| 500 kullanıcı | 60 sn | hepsi aynı anda | 78 ms | 545 ms | **%1,06** | 398 | %8 | 341 MB |
| 500 kullanıcı | 10 sn artış + 60 sn | kademeli | 4 ms | 9 ms | %0 | 430 | %8 | 305 MB |
| Dayanıklılık, 50 kullanıcı | 5 dk | hepsi aynı anda | 11 ms | 24 ms | %0 | 49 | %2 | 252 MB |

CPU yüzdesi 24 çekirdeğin tamamına göredir (%8 ≈ 2 çekirdek).

**Uç nokta bazında P95 (500 kullanıcı, kademeli):** dashboard 12 ms, duruş analizi 8 ms, POST duruş 7 ms,
vardiya kapanışları 7 ms, görevler 6 ms, OEE özeti 5 ms, diğerleri 1-3 ms.

**Dayanıklılık, RAM (30 sn'de bir, MB):** 189, 198, 216, 212, 219, 231, 198, 203, 219, 205, 206. Sürekli artış yok;
bellek inip çıkıyor. 5 dakika, yavaş bir sızıntıyı görmek için kısadır.

## Darboğazlar ve düzeltmeler

- **Ani bağlantı patlaması.** 500 kullanıcı aynı anda bağlandığında hataların tamamı `connection refused` idi:
  işletim sisteminin bekleyen bağlantı kuyruğu doldu. Aynı yük 10 sn'ye yayıldığında hata yok. Uygulama kodunda
  değişiklik yapılmadı; gerçek kurulumda uygulamanın önünde bağlantıları tutan bir ters vekil (IIS, Nginx) bulunmalıdır.
  Vardiya değişiminde herkesin aynı saniyede bağlanacağı bir kurulumda bu ayrıca ölçülmelidir.
- **Uygulama kodu.** Bu veri boyutunda yavaş uç nokta çıkmadı, bu yüzden sorgu değiştirilmedi.

## Sınırlar: ölçülmeyenler

- **Büyük veri.** Yıllık veride (on binlerce kapanış ve kayıt) dashboard ve raporlar yeniden ölçülmelidir: dashboard
  seçili dönemin bütün kapanışlarını belleğe alır.
- PostgreSQL, birden çok sunucu, gerçek ağ gecikmesi, HTTPS.
- Aynı anda çok sayıda giriş (şifre özeti bilerek pahalıdır) ve giriş hız sınırı.
- Ağır işlemler: CSV dışa aktarma, vardiya kapatma, yedekleme ile aynı anda yük.
- Yazma yoğunluğu: SQLite tek yazıcıdır; duruş kaydı saniyede birkaç istekle sınandı (500 kullanıcıda yaklaşık 40).

## CI duman testi

CI, Docker imajını boş veritabanıyla başlattıktan sonra 10 kullanıcıyla 30 sn koşar. Hata oranı %1'i ya da P95 1 sn'yi
geçerse derleme kırılır. Bu bir kapasite ölçümü değil, "bariz bozulma var mı" kontrolüdür.
