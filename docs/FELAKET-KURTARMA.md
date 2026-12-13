# Felaket kurtarma planı

## Hedefler

| Hedef | Değer | Nasıl karşılanır | Nasıl izlenir |
|---|---|---|---|
| **RPO** (en fazla veri kaybı) | 15 dakika | `Backup:IntervalMinutes=15` ile otomatik yedek | Kurumsal Kontrol Merkezi'nde kırmızı/yeşil rozet, `/health` |
| **RTO** (en fazla kesinti) | 1 saat | Aşağıdaki geri yükleme adımları | Günlük geri yükleme testinin süresi + tatbikat |

Ekrandaki RTO yalnızca yedeği **açma ve doğrulama** süresini ölçer. Arızayı fark etme, sunucu hazırlama ve karar
süreleri buna dahil değildir; bunlar tatbikatla ölçülür.

## Kurulum

| Ayar (ortam değişkeni) | Varsayılan | Anlamı |
|---|---|---|
| `Backup__Enabled` | `false` | Otomatik yedek. Herkese açık demoda (`Demo:QuickLogin=true`) her zaman kapalıdır. |
| `Backup__IntervalMinutes` | `15` | Yedek aralığı. 15'ten büyük değer RPO hedefini karşılamaz. |
| `Backup__RetentionHourly` | `24` | Yedek bulunan son N saatin her birinin en yeni yedeği saklanır. |
| `Backup__RetentionDaily` | `14` | Yedek bulunan son N günün her birinin en yeni yedeği saklanır. |
| `Backup__EncryptionKey` | boş | Verilirse yedekler AES-256-GCM ile şifrelenir. |
| `Backup__RemoteDirectory` | boş | Her yedek buraya da kopyalanır (ağ paylaşımı, rclone klasörü). |
| `Storage__BackupDirectory` | `Backups/` | Yerel yedek klasörü. |

- Her yedek **tam yedektir**. Ayrı bir "günlük tam yedek" işi yoktur; günlük saklananı tutma politikası ayırır.
- Saat içindeki ara yedekler bir sonraki temizlikte silinir: geriye dönük nokta seçimi saatlik çözünürlüktedir.
- Elle alınan yedekler otomatik silinmez.
- **Anahtarı yedeklerden ayrı bir yerde saklayın** (parola kasası). Anahtar kaybolursa yedekler açılamaz. Uzun ve
  rastgele bir değer kullanın. Anahtar değişirse eski yedekler için eskisini de saklayın.
- Yerel disk gidince yedek de gider: canlı kurulumda `Backup__RemoteDirectory` başka bir makineyi göstermelidir.
- Sunucu dışı kopya için S3 / Azure yolu: [README → Yedekleme](../README.md#yedekleme-ve-felaket-kurtarma).

Dosya adları UTC'dir: `FabrikaVerimlilik_oto_20261212_101500Z.db.enc`. Yanında `.sha256` (bütünlük) 
`.rows.json` (satır sayıları) bulunur.

## Otomatik geri yükleme testi

Günde bir kez en yeni yedek geçici klasöre açılır: SHA-256, şifre çözme, `PRAGMA integrity_check`, satır sayıları.
Sonuç denetim izine ve ekrana yazılır.

PostgreSQL'de yedek aynı sunucuda geçici bir veritabanına (`fv_geri_test_…`) gerçekten geri yüklenir, satır sayıları
yedek anındaki anlık görüntüyle karşılaştırılır ve veritabanı silinir. Bunun için bağlantı kullanıcısının **CREATEDB**
yetkisi olmalıdır (`ALTER ROLE fabrika CREATEDB;`); yoksa test "başarısız" görünür. Büyük veritabanında bu test sunucuya
günde bir kez ek yük bindirir.

## Geri yükleme: SQLite

1. Olayı ve geri dönülecek zamanı kaydedin. Uygulamayı durdurun (`docker compose stop` ya da servisi kapatın).
2. Yedek klasöründen (`Storage:BackupDirectory`, ayarlı değilse uygulama klasöründeki `Backups/`; yoksa uzak kopyadan)
   sorun öncesine ait en yeni yedeği seçin. `.sha256` ve `.rows.json` dosyaları yedeğin yanında olmalı; `.sha256`
   yoksa yedek açılmaz.
3. Şifreliyse anahtarı ortam değişkenine verin (PowerShell):
   ```powershell
   $env:Backup__EncryptionKey = Read-Host "Yedek anahtarı"
   ```
4. Uygulama klasöründe yedeği açın. Komut SHA-256 doğrulamadan dosya üretmez ve var olan dosyanın üstüne yazmaz:
   ```powershell
   dotnet FabrikaVerimlilik.dll yedek-ac <yedek-dosyası> geri.db
   ```
   Kaynak koddan: `dotnet run --project FabrikaVerimlilik.csproj -- yedek-ac <yedek-dosyası> geri.db`
5. Bozuk veritabanı hâlâ duruyorsa **silmeyin**, kenara alın: `FabrikaVerimlilik.db`, `-wal` ve `-shm` dosyalarının üçünü de taşıyın
   (eski `-wal` yeni dosyaya uygulanırsa veri bozulur).
6. `geri.db` dosyasını `FabrikaVerimlilik.db` adıyla (ya da `ConnectionStrings:DefaultConnection` yoluna) koyun.
7. Uygulamayı **aynı** `Backup__EncryptionKey` ayarıyla başlatın (anahtarsız başlarsa yeni yedekler şifresiz alınır ve
   günlük test eski şifreli yedeği açamaz); `GET /health`, giriş, son vardiya kapanışları ve denetim zinciri ekranını kontrol edin.

### Docker ile (denenmedi)

Veritabanı ve yedekler `/app/data` volume'ündedir. Anahtar PowerShell ortamında ayarlıyken (adım 3):

```powershell
docker compose stop web
```
```powershell
docker compose run --rm -e Backup__EncryptionKey web yedek-ac /app/data/backups/<yedek-dosyası> /app/data/geri.db
```
```powershell
docker compose run --rm --entrypoint sh web -c "cd /app/data && mkdir -p bozuk && (mv FabrikaVerimlilik.db* bozuk/ 2>/dev/null; mv geri.db FabrikaVerimlilik.db)"
```
```powershell
docker compose start web
```

## Geri yükleme: PostgreSQL

1. Uygulamayı durdurun.
2. Yedeği seçip SQLite adım 3-4'teki gibi açın (hedef ad: `geri.dump`).
3. Önce **boş** bir veritabanına yükleyin; bozuk olanın üstüne yazmayın:
   ```powershell
   createdb -h localhost -U fabrika fabrika_geri
   ```
   ```powershell
   pg_restore -h localhost -U fabrika -d fabrika_geri --exit-on-error geri.dump
   ```
4. Satır sayılarını kontrol edin, sonra `ConnectionStrings__Postgres` ayarını `Database=fabrika_geri` yapın.
5. Uygulamayı başlatıp SQLite adım 7'deki kontrolleri yapın.

Otomatik PostgreSQL yedeği için uygulamanın çalıştığı makinede `pg_dump` (sunucuyla aynı ya da daha yeni sürüm)
PATH'te olmalıdır. Depodaki Docker imajında PostgreSQL 17 araçları vardır; bulunamazsa yedek alınmaz ve bu hem loglanır
hem ekranda yazar.

## Geri yükleme sonrası ERP mutabakatı

Yedekten sonra ERP'ye gitmiş teyitlerin kapanışları veritabanında yoktur. Yeniden girilen kapanış aynı
`Idempotency-Key` ile gönderilir; ERP onu tekrar sayıp **ilk aldığı değerleri korur**. Geri yüklemeden sonra, yedek
saatinden sonraki vardiyaların teyitleri ERP ekranından tek tek karşılaştırılmalıdır
([pilot simülasyonu](PILOT-RAPORU.md) bunu gösterdi).

## Geri yükleme sonrası ERP

Yedekten sonra ERP'ye gitmiş teyitlerin kapanışları veritabanında yoktur. Yeniden girilen kapanış aynı değerlerle
aynı `Idempotency-Key`'i üretir (ERP tekrarı tanır); farklı değerlerle yeni anahtar üretir ve ERP'deki kaydın
[yerine geçmesi](ERP-ENTEGRASYON.md) gerekir.

## Tatbikat kaydı

| Tarih | Kapsam | Süre | Sonuç |
|---|---|---|---|
| 12.12.2026 | SQLite, geliştirici makinesi, demo verisi (0,3 MB): `yedek-ac` → dosya değişimi → `/health` Healthy | 1,4 sn | Başarılı. İnsan adımları, sunucu hazırlama ve gerçek veri boyutu dahil değil. |

### 12.12.2026 — SQLite, veritabanı silinmiş

Ortam: geliştirici makinesi, yayınlanmış (Release) uygulama, geçici klasör, Production ayarları, demo verisi (272 KB),
şifreli otomatik yedek. Adımlar betikle uygulandı.

1. Uygulama durduruldu, `FabrikaVerimlilik.db*` silindi.
2. `yedek-ac` ile şifreli yedek açıldı (SHA-256 doğrulandı), dosya `FabrikaVerimlilik.db` adıyla yerine kondu.
3. 22 tablo / 385 satır yedektekiyle aynı (başlatmadan önce ve sonra).
4. Uygulama başlatıldı: `/health` Healthy, giriş yapıldı, denetim zinciri sağlam.

**Süre (çökmeden `/health` Healthy'ye): 1,8 sn.** İnsan adımları (arızayı fark etme, yedeği seçme, anahtarı bulma,
sunucu hazırlama) ve gerçek veri boyutu dahil değildir; 1 saat hedefi için insanla yapılan tatbikat ayrıca gerekir.
"Kaynak koddan" `dotnet run ... -- yedek-ac` komutu da denendi.

## Sorumlular

İsimleri kurulumda doldurun.

| Rol | Görev | Kişi |
|---|---|---|
| Olay sorumlusu (Fabrika Müdürü / Admin) | Geri yükleme kararı, veri kaybı penceresinin duyurulması | |
| Sistem sorumlusu (BT) | Yedek ayarları, geri yükleme, uzak kopya, anahtar | |
| Yedek sorumlu | Sistem sorumlusu yoksa aynı görevler | |
| Üretim sorumlusu | Kayıp aralıktaki kayıtların yeniden girilmesi | |

## Kontrol listesi

**Kurulumda**
- [ ] `Backup__Enabled=true`, anahtar ayarlı ve kasada
- [ ] Uzak kopya başka bir makinede / bulutta
- [ ] Ekranda RPO rozeti yeşil

**Haftalık**
- [ ] Son başarılı geri yükleme testi 24 saatten yeni
- [ ] Uzak kopyada güncel dosya var, disk dolmuyor

**Üç ayda bir (tatbikat)**
- [ ] Ayrı bir makinede bu belgeyle baştan geri yükleme yapıldı
- [ ] Toplam süre ölçüldü (hedef ≤ 1 saat): ______
- [ ] Belge güncellendi

**Olaydan sonra**
- [ ] Kaybedilen aralık belirlendi, kayıtlar yeniden girildi
- [ ] Neden ve alınan önlem yazıldı
