# Pilot planı: 1 hat, 1 PLC, 1 ERP bağlantısı, 3 vardiya, 30 gün

> Plan henüz uygulanmadı. Hedef değerler öneridir; pilot başlamadan fabrika ile birlikte kesinleştirilir.

## Kapsam ve roller

| Konu | Karar |
|---|---|
| Hat | Tek hat; duruşu ölçülebilen, tek iş emriyle çalışan |
| PLC | Tek PLC, salt okunur ([PLC-DEVREYE-ALMA.md](PLC-DEVREYE-ALMA.md)) |
| ERP | Önce test şirketi ([ERP-ENTEGRASYON.md](ERP-ENTEGRASYON.md)) |
| Süre | Hazırlık 2 hafta + 30 gün pilot, 3 vardiya |
| Kişiler | Fabrika sorumlusu, vardiya mühendisleri, operatörler, otomasyon, BT, ERP danışmanı, geliştirici |

**Pilot boyunca mevcut kayıt yöntemi (kâğıt / Excel) sürer; MES'e dayanılarak karar verilmez.**

## Başlamadan önce

- [ ] PLC kabul testleri tamam
- [ ] ERP adaptörü test şirketinde çalışıyor
- [ ] PostgreSQL ve otomatik yedek açık, geri yükleme bir kez denendi ([FELAKET-KURTARMA.md](FELAKET-KURTARMA.md))
- [ ] Ağ ayrımı ve güvenlik duvarı uygulandı, yönetici hesaplarında MFA açık ([GUVENLIK.md](GUVENLIK.md))
- [ ] Gerçek kullanıcılar açıldı, demo hesapları ve hızlı giriş kapalı
- [ ] Kullanıcılara 30 dakikalık eğitim
- [ ] Mevcut durum ölçüsü (1 hafta elle OEE) alındı

## Başarı ölçütleri

| Ölçüt | Hedef |
|---|---|
| Üretim adedi: sistem ile elle sayım farkı (vardiya) | ≤ %1 |
| Duruş süresi: 5 dk ve üstü duruşların yakalanması | ≥ %95; süre farkı ≤ 1 dk |
| Vardiyaların sistemde kapatılması | ≥ %95, vardiya bitiminden sonraki 1 saat içinde |
| ERP teyitleri | %100 ulaşmış ya da nedeni kayıtlı; çift teyit 0 |
| Uygulama erişilebilirliği | ≥ %99 (30 günde en çok ~7 saat kesinti) |
| Kullanıcı | Operatörlerin çoğu duruş girişini 30 saniyede yapabiliyor |

## Günlük kontrol listesi (sabah, 10 dk)

- [ ] `/health` Healthy mi
- [ ] PLC bağlantısı kesilmiş mi (dashboard, log)
- [ ] Dünkü 3 vardiya kapatılmış mı
- [ ] ERP kuyruğunda bekleyen / başarısız mesaj var mı
- [ ] Son yedek 24 saatten yeni mi
- [ ] Güvenlik olaylarında beklenmeyen kayıt var mı (`/Security`)
- [ ] Sorun ve istekler not edildi mi

## Veri doğrulama

Her vardiyada bir kişi bağımsız olarak doldurur: parça sayımı (ya da palet / koli), fire sayımı, 5 dakikayı geçen
duruşların başlangıç, bitiş ve nedeni. Gün sonunda sistemle karşılaştırılır:

| Tarih | Vardiya | Elle üretim | Sistem | Fark % | Elle duruş dk | Sistem | ERP teyidi | Açıklama |
|---|---|---|---|---|---|---|---|---|
| | | | | | | | | |

Farkın nedeni (sayaç, saat, giriş hatası, yazılım) yazılmadan satır kapatılmaz. İlk hafta her vardiya, sonrasında
fark hedefin içindeyse günde bir vardiya.

## Geri dönüş planı

Tetikleyiciler: veri farkının 3 gün üst üste hedef dışında kalması, yanlış ERP kaydı, üretimi ya da PLC'yi etkileyen
herhangi bir durum, 4 saatten uzun kesinti.

1. `Erp:Enabled=false` yapıp uygulamayı yeniden başlatın; ERP adaptörünü durdurun. Yanlış teyitleri ERP'de iptal edin.
2. `Machines:Enabled=false` yapın. PLC'ye yazma yapılmadığı için hattın çalışması etkilenmez.
3. Kâğıt / Excel kaydı zaten sürdüğünden üretim takibi kesintisiz devam eder.
4. Veritabanı yedeğini ve logları saklayın; neden bulunup test ortamında yeniden üretilmeden tekrar açmayın.

## Pilot sonu

Ölçüt tablosu doldurulur; "genişlet / düzeltip tekrarla / bırak" kararı gerekçesiyle yazılır.
