# İzleme

## Açma

İki bağımsız kapı vardır; ikisi de varsayılan **kapalıdır** (canlı demo dahil).

| Ayar | Ne açar |
|---|---|
| `Monitoring__Enabled=true` + `Monitoring__Token` (en az 16 karakter) | Prometheus için `GET /metrics` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | İzler (trace), metrikler ve loglar OTLP ile gönderilir |

`/metrics` yalnızca `Authorization: Bearer <Monitoring:Token>` ile yanıt verir, aksi halde 401. Kapalıyken uç hiç yoktur.
Anahtarsız açmaya çalışırsanız uygulama açılışta hata verir. Projedeki tek ön sürüm paket `OpenTelemetry.Exporter.Prometheus.AspNetCore`'dur: kararlı sürümü henüz
yayımlanmadı. `/metrics` varsayılan kapalıdır ve anahtar ister. OTLP'ye geçmek çekme modelini, alarm kurallarını
(`up`) ve pilot ölçümünü değiştireceği için paket kararlı sürümü çıkana kadar tutulur.

## Hazır yığın (Prometheus + Grafana)

Depo kökünden (PowerShell):

```powershell
$env:FV_INITIAL_PASSWORD="EnAz8Karakter1"; $env:FV_METRICS_TOKEN="en-az-16-karakterlik-anahtar"; $env:FV_GRAFANA_PASSWORD="EnAz8Karakter1"
docker compose -f docker-compose.yml -f deploy/monitoring/docker-compose.monitoring.yml up --build
```

Grafana http://localhost:3000 (kullanıcı `admin`, panel "FabrikaVerimlilik" hazır gelir), alarmlar
http://localhost:9090/alerts. İkisi de yalnızca bu bilgisayardan erişilir. Makine ve ERP grafikleri ilgili özellik
açıksa dolar. Alarm bildirimi (e-posta, Teams) için Alertmanager kurulmadı; kurulumda eklenmelidir.

CI her push'ta bu yığını ayağa kaldırıp Prometheus'un veri okuduğunu ve panelin yüklendiğini kontrol eder.

## Ölçülenler

Anlık değerler 15 saniyede bir tazelenir. Kapalı özelliğin (ERP, makine, yedek) ölçümü hiç üretilmez.

| Metrik (Prometheus adı) | Anlamı |
|---|---|
| `fv_erp_outbox_messages{status}` | ERP kuyruğu: `pending`, `failed`, `sent` (son 24 saat) |
| `fv_machine_connected{line}` | OPC UA bağlantısı: 1 / 0. Bağlantı tek sunucuya olduğundan hatlar birlikte düşer |
| `fv_backup_age_seconds` | En yeni yedeğin yaşı; hiç yedek yoksa `+Inf` |
| `fv_backup_restore_test_success` | Son geri yükleme testi: 1 / 0 |
| `fv_alarms_open{severity}` | Ana sayfadaki OEE uyarıları (`danger`: genel, `warning`: hat; son 7 gün) |
| `fv_shift_closures_total{line,result}` | Vardiya kapanışı denemeleri |
| `fv_logins_total`, `fv_erp_messages_total`, `fv_locked_record_edits_blocked_total` | Giriş, ERP gönderim denemesi, kilitli kayda müdahale |
| `http_server_request_duration_seconds`, `http_client_request_duration_seconds` | Gelen ve giden istek süreleri |

## Alarm eşikleri

| Alarm | Koşul | Neden |
|---|---|---|
| `YedekEski` | yaş > 30 dk | Yedek 15 dakikada bir alınır (RPO); 30 dk, art arda iki turun kaçtığını gösterir |
| `ErpBasarisizMesaj` | başarısız > 0 | Mesaj ancak tüm denemeler tükenince ya da ERP reddedince başarısız olur: elle müdahale şart, aynı vardiyanın sonraki teyitleri bekler |
| `MakineBaglantisiKopuk` | 5 dk kopuk | Uygulama en çok 30 sn'de bir yeniden bağlanır; kısa ağ kesintisi alarm üretmesin, duruşlar uzun süre kaçmasın |
| `SunucuHataOraniYuksek` | 5xx > %5, 5 dk | Tekil hata gürültüdür; 5 dakika boyunca her 20 istekten biri başarısızsa arıza vardır |
| `UygulamaErisilemiyor` | 2 dk ölçüm yok | Uygulama kapalıyken diğer alarmların hiçbiri çalmaz |

## Sağlık uçları

Ayrı bir `/health/ready` **eklenmedi**: `GET /health` zaten veritabanını, makine bağlantısını, ERP kuyruğunu ve yedeği
kontrol ediyor. Veritabanı okunamazsa `Unhealthy` (503); diğerleri `Degraded` (200) döner, çünkü uygulama onlarsız da
istek karşılayabilir ve trafikten çekilmemelidir. İkinci bir uç aynı kontrolleri tekrar ederdi. Hangi parçanın
bozulduğu yukarıdaki metriklerden görülür.
