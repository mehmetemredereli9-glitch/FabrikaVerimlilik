# FabrikaVerimlilik: Proje Özeti

> Tek sayfalık özet: mülakatta ve CV'de projeyi anlatmak için.
> Canlı demo: https://fabrikaverimlilik-demo.onrender.com

## Ne?

Küçük ve orta ölçekli fabrikalar için bir **MES/OEE platformu**. Makinelerden canlı veri okur (OPC UA). Duruş ve fireyi kaydeder, vardiya kapanışlarından **OEE, MTBF/MTTR ve SPC** hesaplar. Üretim teyitlerini **ERP'ye kayıpsız** gönderir.

## Hangi sorunu çözüyor?

Birçok fabrikada OEE hâlâ Excel'de, vardiya sonunda elle tutuluyor. Veri geç geliyor, duruş nedenleri kayboluyor ve ERP'ye yanlış adet gidiyor. Bu sistem veriyi makineden alıyor, operatör tabletten 3 dokunuşla kayıt giriyor, yönetici aynı anda dashboard'da görüyor.

## Teknoloji

| Katman | Seçim |
|---|---|
| Uygulama | ASP.NET Core MVC (.NET 10), SignalR (canlı ekran) |
| Veri | EF Core 10; SQLite (tek makine) ya da PostgreSQL (ayrı migration seti) |
| Makine | OPC UA 2.x istemcisi: SignAndEncrypt, sertifika güveni, abonelik |
| Entegrasyon | REST API (OpenAPI/Swagger), ERP outbox kuyruğu |
| Altyapı | Docker, GitHub Actions CI, Render (yalnızca CI yeşilse dağıtır) |
| İzleme | OpenTelemetry, Prometheus `/metrics`, Grafana paneli, alarm kuralları |

## Öne çıkan mühendislik kararları

1. **ERP'ye kayıpsız gönderim (transactional outbox).**
   - Vardiya kapanışı ve ERP mesajı aynı veritabanı işleminde yazılır.
   - Gönderim `Idempotency-Key` taşır, yani aynı mesaj iki kez işlenmez.
   - Hata olursa üstel aralıklarla yeniden denenir. Aynı vardiyanın mesajları sırayla gider.
   - ERP saatlerce kapalı kalsa bile veri kaybolmaz.
2. **OEE'yi doğru hesaplamak.**
   - OEE = Kullanılabilirlik × Performans × Kalite. Fabrika takvimine göre hesaplanır; gece vardiyası doğru güne yazılır.
   - SPC'de σ, ardışık farklardan (MR̄/1,128) hesaplanır. Böylece süreçteki sıçramalar kontrol limitlerini genişletip kendini gizleyemez.
3. **Güvenlik.**
   - Rol bazlı yetki ve her rol × işlem kombinasyonunu sınayan bir test.
   - MFA (TOTP ve kurtarma kodları).
   - Kilitlenme ve kullanıcı adı sızdırmayan hata mesajları.
   - Zincirlenmiş (değiştirilemez) denetim izi, CSRF koruması ve hız sınırı.
   - OPC UA'da şifresiz bağlantı üretimde reddedilir.
4. **Felaket kurtarma.**
   - 15 dakikada bir AES-GCM ile şifreli yedek alınır, SHA-256 ve `integrity_check` ile doğrulanır.
   - Her gün otomatik geri yükleme testi yapılır.
   - Hedef RPO 15 dk, RTO 1 saat. PostgreSQL yedeği CI'da gerçekten geri yüklenerek test edilir.
5. **Büyük veriyle performans.**
   - Türkçe arama için ayrı, indeksli bir arama sütunu kullanılır.
   - 2 yıllık veride, 100 kullanıcı aynı anda bağlanırken P95 **314 ms'den 28 ms'ye** indi.

## Kalite

- **650'yi aşkın otomatik test:** birim, entegrasyon, yetki matrisi, PostgreSQL.
- **Bağımsız OPC UA sunucusu:** bağlantı, CI'da Microsoft'un `opc-plc` sunucusuna karşı test edilir. Bu sunucuyu biz yazmadık.
- **Derleme:** her derleme 0 uyarıyla geçmek zorunda (`-warnaserror`). Bağımlılıklarda bilinen açık taraması yapılır.
- **Yük testi:** k6 ile 50, 100 ve 500 kullanıcı ve 5 dakikalık dayanıklılık testi.
- **30 günlük simülasyon pilotu:** 270 vardiya kapanışında 0 kayıp ya da çift kayıt; ERP kesintilerinde 0 kayıp mesaj; yedekten dönüşte RPO 13,8 dk ve RTO 9,4 sn; OEE gerçek değerden en çok 0,2 puan sapıyor. Pilot 3 gerçek hata buldu, üçü de düzeltildi. Ayrıntılar [PILOT-RAPORU.md](PILOT-RAPORU.md)'de.

## Dürüst sınırlar

- **Gerçek ortam:** gerçek PLC, gerçek ERP ve gerçek fabrika pilotu yapılmadı. Hepsi simülatörle ve bağımsız test sunucularıyla doğrulandı. Devreye alma adımları [PLC-DEVREYE-ALMA.md](PLC-DEVREYE-ALMA.md) ve [PILOT-PLANI.md](PILOT-PLANI.md) belgelerinde.
- **Tek sunucu:** sistem tek bir sunucu için tasarlandı; tek fabrika için bu yeterli. Çok sunucuya geçmek için SignalR backplane ve dağıtık kilit gerekir.

## Mülakatta sık sorulanlar: kısa cevaplar

- **"ERP çökerse ne olur?"** Mesajlar kuyrukta bekler, tekrar denenir ve iki kez işlenmez. 30 günlük simülasyon pilotunda ERP kesintileri sırasında 270 teyidin hiçbiri kaybolmadı, hiçbiri iki kez işlenmedi.
- **"Makine bağlantısı koparsa?"** Sistem artan aralıklarla yeniden bağlanır. Ekranda bağlantı durumu görünür ve izleme alarmı çalar.
- **"Neden SQLite?"** Tek makinede sıfır kurulumla çalışıyor. Ölçek gerekince aynı kod PostgreSQL ile çalışıyor; ikisi de CI'da test ediliyor.
- **"En zor kısım neydi?"** Vardiya kapanışlarının eşzamanlılığı ve ERP'ye sıralı, kayıpsız gönderim: outbox, idempotency ve iyimser kilit.
