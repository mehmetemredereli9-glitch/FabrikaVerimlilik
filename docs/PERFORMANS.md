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

## Büyük veri

Son ölçüm: 13.12.2026, aynı makine (i7-14650HX, 16 GB, Windows 11), SQLite (WAL), Release, k6 aynı makinede.

```powershell
# Uç nokta başına P50 / P95 (tek kullanıcı, her uç nokta 20 kez):
powershell -ExecutionPolicy Bypass -File loadtest/kos.ps1 -Gun 730 -Senaryo olcum.js -Kademeler 1 -SoakVus 0
# k6 senaryosu, 100 kullanıcı, büyük veriyle:
powershell -ExecutionPolicy Bypass -File loadtest/kos.ps1 -Gun 730 -Kademeler 100 -SoakVus 0
```

**Veri.** `Seed:DemoDays=730` ayarı mevcut örnek veri üreticisini 2 yıla genişletir (yalnızca boş veritabanında,
yaklaşık 17 sn): 3 hat × 3 vardiya, **6.570 vardiya kapanışı**, **22.390 duruş / fire kaydı**, **2.190 iş emri**,
**292.000 denetim kaydı** (hash zinciriyle). Veritabanı 79 MB.

**Uç nokta süreleri, ms (tek kullanıcı, 20 tekrar).** "Önce": arama sütunları ve indeksler eklenmeden, aynı veriyle.

| Uç nokta | Önce P50 | Önce P95 | Sonra P50 | Sonra P95 |
|---|---|---|---|---|
| Dashboard, 7 gün | 48 | 89 | 9 | 11 |
| Dashboard, 30 gün | 45 | 94 | 13 | 16 |
| Rapor 30 gün (OEE, MTBF / MTTR, SPC) | 11 | 27 | 10 | 24 |
| Rapor 1 yıl | 94 | 147 | 86 | 119 |
| Rapor CSV, 1 yıl | 28 | 65 | 40 | 52 |
| Kapanış listesi / 100. sayfa | 14 / 20 | 37 / 39 | 18 / 27 | 27 / 34 |
| Kapanış arama + hat filtresi | 34 | 104 | 9 | 14 |
| Kapanış CSV (6.570 satır) | 40 | 108 | 67 | 78 |
| Duruş listesi / görevler | 14 / 29 | 49 / 71 | 8 / 4 | 14 / 7 |
| Duruş arama + kategori | 54 | 162 | 14 | 18 |
| Duruş CSV (22.390 satır) | 97 | 245 | 131 | 168 |
| Denetim izi (güvenlik olayları) | 141 | 217 | 3 | 23 |
| Denetim izi, kullanıcı arama | 134 | 205 | 3 | 5 |
| API: kapanışlar / OEE özeti | 2 / 3 | 9 / 12 | 3 / 4 | 5 / 6 |

Tek kullanıcıda P50 ölçümler arasında ±%30 oynar (aynı makinede k6 ve uygulama); büyük farklar anlamlıdır.

**k6 senaryosu, 100 kullanıcı, 60 sn, büyük veri:**

| | Ort. | P95 | Dashboard P95 | Görevler P95 | Duruş analizi P95 | Hata | RPS | RAM tepe |
|---|---|---|---|---|---|---|---|---|
| Önce | 67 ms | 314 ms | 412 ms | 234 ms | 153 ms | %0 | 80 | 372 MB |
| Sonra | 9 ms | 28 ms | 21 ms | 6 ms | 12 ms | %0 | 85 | 339 MB |

Küçük veride (30 gün) aynı yük P95 19 ms idi; büyük veri düzeltmeden sonra benzer seviyeye indi.

**Ne değişti.**

- **Türkçe arama sütunları.** Büyük tablolara (kapanış, duruş / fire, denetim izi) normalleştirilmiş sütunlar eklendi:
  `SearchKey` (aranan alanların birleşimi), `CategoryKey`, `StatusKey`, `LineKey`, `UserKey`. `AppDbContext`
  kaydederken tek yerde doldurur; migration (SQLite ve PostgreSQL) mevcut kayıtları doldurur. Kural aynıdır
  (`ListFilter.Normalize`: kırp, Türkçe küçült; İ/ı, ş, ğ eşleşmesi değişmez, testlerle eski aramayla karşılaştırılır).
  Sorgu artık her satırda `tr_norm` çağırmaz.
- **İndeksler.** `(CategoryKey, OccurredAt)` duruş / görev listeleri ve panodaki Pareto için, `StatusKey`, `(LineKey,
  ShiftDate)` ve denetim izinde `(Action, Id)`. Kategori ve hat filtresinin indeksi kullandığını SQLite
  `EXPLAIN QUERY PLAN` testi doğrular (`SearchKeyTests`).
- **Projeksiyon.** Duruş CSV'si yalnızca dosyaya yazılan sütunları okur.

**Sınırlar.**

- **Ortada geçen arama indeks kullanamaz.** Metin araması "içerir" kuralıyla çalışır (`%x%`, SQL'de `instr` /
  `strpos`). B-tree indeks yalnızca eşitlik ve önek aramasında işe yarar, bu yüzden `SearchKey` taranır. Tarama artık
  satır başına C# fonksiyonu çağırmadığı için hızlıdır (22 bin satırda 14 ms), ama satır sayısıyla doğrusal büyür.
  Milyonlarca satırda PostgreSQL `pg_trgm` GIN indeksi ya da tam metin araması gerekir.
- Küçük ana veri tablolarında (personel, izin, PDKS, tesis) arama hâlâ `tr_norm` ile yapılır; bu tablolar yüzlerce satırdır.
- CSV dışa aktarma tüm satırları belleğe alır (22 bin satırda yaklaşık 170 ms). Yüz binlerce satırda akış (stream)
  halinde yazılmalıdır. Rapor tarih aralığı en fazla 1 yıldır.
- **PostgreSQL büyük veriyle ölçülmedi.** Bu makinede PostgreSQL kurulu değil. Ölçüm için elle çalışan bir iş akışı var:
  [perf-buyuk-veri.yml](../.github/workflows/perf-buyuk-veri.yml) (Actions → "Büyük veri ölçümü" → Run workflow;
  GitHub runner, 4 vCPU, PostgreSQL 17). Push'ta çalışmaz; sonuç iş özetine ve artifact'e yazılır. Sonuç geldiğinde
  buraya eklenmelidir. Migration'lar ve Türkçe arama PostgreSQL'de CI'daki PostgreSQL testleriyle doğrulanır.

**CI kontrolü.** `SearchKeyTests.Dashboard_IkiYillikVeriyle_IkiSaniyeninAltinda`: bellekte 6.570 kapanış ve 21.900
kayıtla 30 günlük dashboard 2 sn altında olmalı (test birkaç saniyede biter). Ağır ölçüm CI'a konmadı.

## Sınırlar: ölçülmeyenler

- Büyük veride PostgreSQL (yukarıda), birden çok sunucu, gerçek ağ gecikmesi, HTTPS.
- Aynı anda çok sayıda giriş (şifre özeti bilerek pahalıdır) ve giriş hız sınırı.
- Ağır işlemler: CSV dışa aktarma, vardiya kapatma, yedekleme ile aynı anda yük.
- Yazma yoğunluğu: SQLite tek yazıcıdır; duruş kaydı saniyede birkaç istekle sınandı (500 kullanıcıda yaklaşık 40).

## CI duman testi

CI, Docker imajını boş veritabanıyla başlattıktan sonra 10 kullanıcıyla 30 sn koşar. Hata oranı %1'i ya da P95 1 sn'yi
geçerse derleme kırılır. Bu bir kapasite ölçümü değil, "bariz bozulma var mı" kontrolüdür.
