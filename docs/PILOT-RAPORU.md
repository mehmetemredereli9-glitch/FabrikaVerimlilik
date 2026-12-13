# Pilot raporu

**BU BİR SİMÜLASYON PİLOTUDUR; GERÇEK FABRİKADA YAPILMAMIŞTIR.**

Gerçek makine, operatör, ERP ya da fabrika ağı kullanılmadı. Aşağıdaki sayılar yazılımın, kurgulanan olaylar altında
veri kaybetmediğini ve kendini toparladığını gösterir; bir fabrikadaki başarıyı göstermez. Gerçek pilot henüz yapılmadı
([plan](PILOT-PLANI.md)).

## Kapsam

30 simülasyon günü, 3 hat (HAT-01 60, HAT-02 55, HAT-03 45 adet/dk), günde 3 vardiya (270 kapanış). Tohum 42.
Pilot planı 1 hat / 1 PLC öngörür; simülasyon 3 hatla daha fazla olay üretir. SQLite kullanıldı.

## Yöntem

`tools/PilotRunner` üç ayrı süreç başlatır ve yalnızca dışarıdan konuşur:

| Süreç | Bağlantı | Gerçek olan / olmayan |
|---|---|---|
| Uygulama (ortam `Simulation`) | — | Üretim kodu, otomatik yedek servisi, `yedek-ac` komutu gerçek. Saat simülasyon saati (`Services/SimulationClock.cs`). |
| `tools/PlcSimulator --scripted` | OPC UA, imzalı ve şifreli | Protokol gerçek; makine davranışı koşucunun senaryosu. |
| `tools/ErpSimulator --headless` | HTTP, `Idempotency-Key` | Sözleşme projenin kendi sözleşmesi; SAP / Logo değil. |

Operatör ve mühendis girişleri web formu ve REST API ile yapılır. Simülasyon saati olaydan olaya atlar (30 gün ≈ 30 dakika)
ve MES makine değişikliğini kayda geçirmeden ilerlemez. Bu yüzden algılama gecikmesi ölçülmez.

Senaryo: makine arızaları (arıza arası ortalama 6 saat, onarım ortalaması 18 dk, üstel dağılım), PLC'nin görmediği
duruşlar (hat başına günde ~1, operatör girer), vardiya başına 1–3 fire girişi, 2 ERP kesintisi (120 ve 30 dk, ikisi de
vardiya sonunu kapsar), 3 kez kaybolan ERP yanıtı, 3 OPC UA kopması (10, 25, 5 dk), 1 yeniden başlatma, 1 veritabanı
kaybı (yedek dosyasından geri yükleme; kayıp sıradaki yedekten hemen önceye denk getirildi).

Tekrarlamak için (olay listesi ve tohum sabit; süreler makineye göre değişir):

```bash
dotnet run -c Release --project tools/PilotRunner -- --days 30
```

Sonuç `artifacts/pilot/sonuc.md` dosyasına yazılır. GitHub'da: Actions → "Pilot simülasyonu (30 gün)" → Run workflow.
CI her push'ta 2 günlük kısa sürümü koşar.

## Başarı ölçütleri ([pilot planına](PILOT-PLANI.md) göre)

| Ölçüt | Hedef | Simülasyon | Değerlendirme |
|---|---|---|---|
| Üretim adedi: sistem ile elle sayım farkı | ≤ %1 | %0 | **Ölçülemedi.** Simülasyonda "elle sayım" PLC sayacının kendisi; MES üretim adedini PLC'den değil formdan alır. |
| 5 dk ve üstü duruşların yakalanması | ≥ %95 | %100 (294/294) | Geçti |
| Duruş süresi farkı ≤ 1 dk | — | %99,7 (293/294) | Kalan 1 duruş OPC UA kopukken bitti (44 dk yerine 62 dk). |
| Vardiyaların 1 saat içinde kapatılması | ≥ %95 | %100 | **Ölçülemedi.** Kapanış zamanını senaryo belirledi. |
| ERP teyitleri | %100, çift 0 | 270/270, çift 0 | Geçti (sahte ERP) |
| Uygulama erişilebilirliği | ≥ %99 | %99,98 | Yalnızca planlı 10 dk sayıldı; gerçek arıza kaynakları yok. |
| Operatör duruş girişi 30 sn içinde | çoğunluk | — | **Ölçülemedi.** Gerçek kullanıcı gerekir. |

## Bulunan hatalar ve düzeltmeleri

İlk ikisi kısa (2 günlük) koşuda çıktı; üçüncüsü geri yüklemede 3 kapanışın aynı anahtarla yeniden gönderilmesinden görüldü. İlk koşuda simülatördeki 29 makine duruşunun yalnızca 12'si MES'e yazılmıştı.

| # | Hata | Etki | Düzeltme | Test (`MachineTests`) |
|---|---|---|---|---|
| 1 | Makine duruşu sürerken vardiya kapatılınca süresi yazılmamış (0 dk) kayıt kapanışa bağlanıp kilitleniyordu. Makine tarafı bu kaydı hâlâ "açık duruş" sayıyordu. | O hatta **sonraki hiçbir makine duruşu kaydedilmiyordu.** HAT-02 OEE'si gerçek %91,2 yerine %98,6 görünüyordu. | Süren duruş kapanışa bağlanmaz; kilitli kalmış eski kayıt yeni duruşları engellemez. | `OngoingStop_IsNotLockedIntoAClosure`, `StaleLockedRecord_DoesNotSwallowLaterStops` |
| 2 | Vardiya sınırını aşan duruşun tamamı başladığı vardiyaya yazılıyordu; o vardiya kapandıysa hiçbirine yazılmıyordu. | Vardiya duruş dakikası ve OEE yanlış. | Kayıt sınırda bölünür; "- devam" kaydı süreye sayılır, MTBF / MTTR'de ikinci arıza sayılmaz. | `StopAcrossShiftBoundary_IsSplitSoEachShiftGetsItsMinutes`, `ContinuationRecord_AddsMinutes_ButNotASecondFailure` |
| 3 | Yedekten dönüşten sonra yeniden girilen kapanış aynı `Idempotency-Key` ile gidiyor, ERP `409` diyordu. | Değerler farklı girilirse ERP eskisini **sessizce** koruyor, MES "gönderildi" sayıyordu. | Giden anahtara iş değerlerinin özeti eklendi: farklı değer yeni anahtar. ERP adaptörü aynı vardiyanın teyidini değiştirmeli ([sözleşme](ERP-ENTEGRASYON.md)). | `ErpIntegrationTests.ReenteredClosure_GetsANewWireKeyOnlyWhenValuesDiffer` |

## Gözlemler (düzeltilmedi)

- **ERP döndükten sonra bekleme:** yeniden deneme aralığı büyüdüğü için kuyruk hemen boşalmaz (en çok 1 saat).
  Bu koşuda 16 ve 3 dk (önceki koşuda 7 ve 3); ilk kısa koşuda 2 saatlik kesintiden sonra 97 dk ölçüldü.
- **OPC UA kopukken biten duruş** yeniden bağlanma anında kapanır (yukarıdaki 18 dk'lık fark; vardiya farkının en kötü
  değeri +20,9 dk da budur). Kopukken başlayıp biten duruş hiç görülmez. Gerçek PLC'nin kaynak zaman damgası denenmeli.
- **Toparlanma süreleri koşudan koşuya değişir:** OPC UA 1,9–14,6 sn, yeniden başlatma 1,6–9,9 sn (aynı tohum; makine
  yüküne bağlı olduğu değerlendirildi, ayrıca ölçülmedi).
- **Operatörün girdiği duruş** giriş anına yazılır; vardiya bittikten sonra girilirse sonraki vardiyaya gider.
- **Yedek aralığı:** en uzun ara 15,3 simülasyon dk (hedef 15). Koda göre gerçek saatte üst sınır ~14,75 dk
  (14,25 dk eşik + 30 sn yoklama); fazlasının hızlandırma adımından geldiği değerlendirildi, ayrıca doğrulanmadı.
- **RTO** yalnızca dosyayı açıp uygulamayı başlatma süresidir (üç koşuda 1,7, 9,4 ve 12,7 sn). Arızanın fark edilmesi,
  karar verme ve eksik kayıtların yeniden girilmesi buna dahil değildir.

## Sonuçlar

Bellek en çok 249 MB; dönem eğimleri +0,3 / +3,8 / +1,7 MB / simülasyon günü. En yüksek değer 30 gün boyunca
büyümedi, ama simülasyon saati hızlı aktığı için bu, 30 gün kesintisiz çalışma (sızıntı) sınaması **değildir**.

**`/metrics` yedek yaşı alarmı bu koşuda sahtedir.** Ölçüm 57098 sn gösterdi, oysa gerçek yedek dosyaları arasındaki
en uzun ara 15,3 dk idi. `MonitoringCollector` son yedek zamanını gerçek 15 sn'de bir okur; hızlandırmada bu saatlere
denk gelir. Gerçek saatte alarm eşiği bu yolla aşılmaz. "Kopuk" örnekler senaryodaki OPC UA kopmalarıdır.

### Makine duruşları (OPC UA)

| Ölçüm | Değer |
|---|---|
| Simülatördeki duruş | 361 |
| MES'te yakalanan (başlangıç ±1 dk) | %100.0 (361/361) |
| 5 dk ve üstü: yakalanan | %100.0 (294/294) |
| 5 dk ve üstü: süre farkı ≤ 1 dk | %99.7 (293/294) |
| Çift kayıt | 0 |
| Süresi yazılamayan (0 dk kalan) kayıt | 0 |
| Duruş anındaki PLC sayacı uyuşmayan | 0/364 |
| MES'e yansıması beklenip yansımayan durum değişikliği | 0 |

Süre farkı: HAT-02 17.11 21:47, gerçek 44 dk, MES 62 dk

### Veri bütünlüğü (operatör, vardiya, üretim)

| Ölçüm | Değer |
|---|---|
| Operatör kaydı: girilen / kayıp / çift | 611 / 0 / 0 |
| Vardiya kapanışı: beklenen / eksik / reddedilen istek | 270 / 0 / 0 |
| Vardiya bitiminden sonraki 1 saatte kapanan | %100.0 (270/270) |
| Üretim adedi: simülatör / MES | 6,510,572 / 6,510,572 |
| Fire: simülatör / MES | 8,215 / 8,215 |
| Vardiya duruş dakikası farkı (MES − gerçek): ortalama / en kötü | +0.8 / +20.9 dk |

### OEE, MTBF, MTTR (gerçek → MES)

| Hat | OEE % | Arıza sayısı | MTBF dk | MTTR dk |
|---|---|---|---|---|
| HAT-01 | 94.1 → 94.0 | 145 → 145 | 280 → 280 | 17.6 → 17.6 |
| HAT-02 | 93.8 → 93.6 | 151 → 151 | 268 → 268 | 17.8 → 17.9 |
| HAT-03 | 94.3 → 94.2 | 148 → 148 | 275 → 275 | 16.6 → 16.6 |

### ERP

| Ölçüm | Değer |
|---|---|
| Kuyruk mesajı: toplam / gönderildi / bekleyen / başarısız | 270 / 270 / 0 / 0 |
| Tekrar denenen mesaj / toplam deneme | 9 / 309 |
| ERP'ye ulaşan istek / teyit | 276 / 270 |
| ERP'nin tanıyıp işlemediği tekrar (409) | 6 (yanıt 3 kez kaybettirildi) |
| Kaybolan teyit (kapanış var, ERP'de yok) | 0 |
| İki kez işlenen teyit | 0 |
| ERP'deki adet MES'tekinden farklı | 0 |

### Kesinti ve toparlanma

| Ölçüm | Değer |
|---|---|
| ERP | 120 dk kesinti: 3 mesaj, ERP döndükten 16 dk sonra kuyruk boş; 30 dk kesinti: 3 mesaj, ERP döndükten 3 dk sonra kuyruk boş |
| OPC UA yeniden bağlanma (gerçek sn) | 10 dk kopma → 2.5 sn, 25 dk kopma → 14.6 sn, 5 dk kopma → 14.1 sn |
| Uygulama yeniden başlatma → /health (gerçek sn) | 9.9 |
| Veritabanı kaybı: RPO (simülasyon dk) | 13.8 (hedef ≤ 15) |
| Veritabanı kaybı: RTO (gerçek sn) | 9.4 (hedef ≤ 3600) |
| Kayıp pencerede yeniden girilen: kapanış / operatör kaydı | 3 / 0 |
| Geri gelmeyen makine duruş kaydı | 0 |
| Alınan yedek / iki yedek arası en uzun süre (sim dk) | 3024 / 15.3 |
| Erişilebilirlik (planlı 10 dk yeniden başlatma, simülasyon süresine oran) | %99.98 |

### Yanıt süresi, hata, kaynak

| Ölçüm | Değer |
|---|---|
| HTTP isteği / P50 / P95 / en uzun (ms) | 5264 / 5 / 17 / 1479 |
| 5xx yanıt | 0 |
| Log'da error / critical satırı | 0 |
| Bellek (çalışma kümesi) | gün 1.0–13.0: ilk 50 MB, en çok 249 MB, son 237 MB, eğim +0.3 MB/sim gün<br>gün 13.0–19.7: ilk 50 MB, en çok 240 MB, son 235 MB, eğim +3.8 MB/sim gün<br>gün 19.7–31.1: ilk 34 MB, en çok 248 MB, son 248 MB, eğim +1.7 MB/sim gün |
| CPU (toplam süreç sn / gerçek süre sn) | 660 / 2171 |

### /metrics örnekleri (deploy/monitoring alarm koşulları)

| Ölçüm | Değer |
|---|---|
| Okunan / okunamayan örnek | 722 / 0 |
| En büyük yedek yaşı (alarm > 1800 sn) | 57098 sn |
| Başarısız ERP mesajı (alarm > 0) | 0 |
| Makine bağlantısı kopuk görünen örnek | 14 |
| Geri yükleme testi başarısız görünen örnek | 0 |

## Olay zaman çizelgesi

| Gün | Simülasyon saati | Olay |
|---|---|---|
| 01.00 | 02.11 08:00 | Pilot simülasyonu başladı |
| 04.67 | 06.11 00:01 | ERP yanıtı kaybolacak (teyit işlenir, MES tekrar gönderir) |
| 06.40 | 07.11 17:36 | OPC UA bağlantısı koptu (10 dk) |
| 06.41 | 07.11 17:46 | OPC UA geri geldi; yeniden bağlanma 2.5 sn (gerçek) |
| 09.32 | 10.11 15:40 | ERP kesintisi başladı (120 dk) |
| 09.40 | 10.11 17:40 | ERP geri geldi |
| 13.00 | 14.11 08:00 | Uygulama durduruldu (yeniden başlatma, 10 dk) |
| 13.01 | 14.11 08:10 | Uygulama açıldı: 9.9 sn |
| 14.67 | 16.11 00:01 | ERP yanıtı kaybolacak (teyit işlenir, MES tekrar gönderir) |
| 16.60 | 17.11 22:24 | OPC UA bağlantısı koptu (25 dk) |
| 16.62 | 17.11 22:49 | OPC UA geri geldi; yeniden bağlanma 14.6 sn (gerçek) |
| 19.69 | 21.11 00:35 | VERİTABANI KAYBI: FabrikaVerimlilik_oto_20261120_212112Z.db.enc yedeğinden geri yükleniyor |
| 19.69 | 21.11 00:35 | Geri yükleme bitti: RTO 9.4 sn (gerçek), RPO 13.8 dk (simülasyon); yeniden girilen: 3 kapanış, 0 operatör kaydı; geri gelmeyen makine kaydı: 0 |
| 23.33 | 24.11 16:01 | ERP kesintisi başladı (30 dk) |
| 23.35 | 24.11 16:31 | ERP geri geldi |
| 26.00 | 27.11 08:01 | ERP yanıtı kaybolacak (teyit işlenir, MES tekrar gönderir) |
| 27.40 | 28.11 17:36 | OPC UA bağlantısı koptu (5 dk) |
| 27.40 | 28.11 17:41 | OPC UA geri geldi; yeniden bağlanma 14.1 sn (gerçek) |
| 31.09 | 02.12 10:07 | Pilot simülasyonu bitti |

## Sınırlar ve gerçek pilotta ayrıca bakılacaklar

- Gerçek PLC: etiket eşlemesi, sayaç sıfırlanması / taşması, sinyal sıçraması, saat farkı, sertifika değişimi.
- MES üretim adedini PLC sayacından almıyor; vardiya formundaki sayım elle sayımla karşılaştırılmalı.
- Gerçek ERP (SAP / Logo): ana veri eşleşmesi, iptal / düzeltme kuralları, gerçek hata yanıtları.
- Fabrika ağı: gecikme, paket kaybı, uzun kopmalar, güvenlik duvarı.
- Sunucu: elektrik kesintisi, disk dolması, bozulan veritabanı dosyası, ayrı diskteki yedek; PostgreSQL ile tekrar.
- Kullanıcılar: tabletten giriş süresi, yanlış / unutulan giriş, vardiya devri alışkanlıkları.
- Gerçek saatte uzun süreli çalışma (bellek, log ve yedek birikimi).
