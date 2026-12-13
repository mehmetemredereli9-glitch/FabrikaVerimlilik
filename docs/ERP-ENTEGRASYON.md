# ERP entegrasyonu: SAP, Logo, Netsis, Dynamics

> **Hazırlık belgesidir.** Uygulama hiçbir gerçek ERP'ye bağlanmadı; yalnızca `tools/ErpSimulator` ile denendi.
> ERP tablo, servis ve alan adları sürüme ve kuruluma göre değişir; aşağıdakiler başlangıç noktasıdır ve ERP
> danışmanıyla doğrulanmalıdır.

## 1. Bugün var olan sözleşme

| Yön | Uç | Kimlik |
|---|---|---|
| ERP → MES | `PUT /api/v1/erp/work-orders/{no}`: `productCode`, `productName`, `lineCode`, `quantity`, `dueDate`, `revision`, `cancelled` | `X-Api-Key` |
| MES → ERP | `POST {Erp:BaseUrl}{Erp:ConfirmationPath}` (outbox) | `Authorization: Bearer`, `Idempotency-Key` |

Üretim teyidi alanları (`ErpProductionConfirmation`): `messageId`, `type`, `sequence`, `isCorrection`, `occurredAt`,
`plantCode`, `workOrderNo`, `lineCode`, `shiftCode`, `shiftDate`, `shiftNo`, `goodQuantity`, `scrapQuantity`,
`plannedQuantity`, `downtimeMinutes`, `oee`, `confirmedBy`.

ERP'ler bu biçimi doğrudan konuşmaz; araya küçük bir **adaptör** (ERP'nin REST / SOAP / BAPI servisine çeviren servis
ya da SAP CPI gibi bir entegrasyon katmanı) gerekir. MES tarafı değişmeden kalır.

## 2. Ana veri eşleştirmesi

| MES | SAP | Logo | Netsis | Dynamics 365 (F&O) |
|---|---|---|---|---|
| `plantCode` | Üretim yeri (`WERKS`) | Fabrika / işyeri | İşletme / şube | Site |
| `lineCode` | İş merkezi (`ARBPL`) | İş istasyonu | İş merkezi / istasyon | Resource / resource group |
| `productCode` | Malzeme no (`MATNR`) | Malzeme kodu | Stok kodu | Item number |
| `workOrderNo` | Üretim siparişi (`AUFNR`) | Üretim emri | İş emri | Production order |

Pilot öncesi iki liste çıkarılır: (a) her MES hattının ERP iş merkezi, (b) üretilen her ürünün malzeme kodu ve ölçü
birimi. Eşleşmeyen kayıt adaptörde reddedilir (422), varsayılan bir değere yazılmaz.

## 3. Mesajlar

| Mesaj | Durum | ERP karşılığı (SAP örneği) | Not |
|---|---|---|---|
| Üretim teyidi (iyi adet, fire) | **Var** (`ProductionConfirmation`) | `BAPI_PRODORDCONF_CREATE_TT` / CO11N | Vardiya kilitlenince gider |
| Teyit düzeltmesi | **Var** (`isCorrection=true`, `sequence` 2+) | Önceki teyidin iptali + yeni teyit | Adaptör önceki ERP teyit numarasını saklamalıdır |
| Teyit iptali | **Var** (`ProductionConfirmationCancelled`) | Teyit iptali (CO13) | |
| Fire | Teyidin içinde (`scrapQuantity`) | Teyitte fire miktarı + neden | Neden kodu **gönderilmiyor** |
| Malzeme tüketimi | **Yok** | Teyitte backflush ya da `BAPI_GOODSMVT_CREATE` (261) | Pilotta ERP'nin backflush'ı kullanılması önerilir; MES'e reçete taşınmaz |
| Duruş | Dakika toplamı teyitte | İsteğe bağlı (PM bildirimi / faaliyet süresi) | |

## 4. İş emri revizyonları

- ERP her değişiklikte `revision` değerini artırır. Aynı sürüm ve içerik tekrar gelirse değişiklik olmaz (`200`).
- Eski sürüm ya da aynı sürüm farklı içerik: `409`.
- Üretimi başlamış iş emri iptal edilemez, hattı değiştirilemez (`409`); ERP'de teknik kapatma kullanılır.
- ERP sürüm numarası tutmuyorsa adaptör, değişiklik zamanına göre artan bir sayı üretmelidir.

## 5. Hata yönetimi (outbox ile eşleşme)

| Adaptörün yanıtı | MES ne yapar | Adaptör ne zaman kullanmalı |
|---|---|---|
| `2xx` | Gönderildi | ERP teyidi kaydetti |
| `409` + gövdede aynı `Idempotency-Key` | Başarı (tekrar) | Bu anahtar **aynı değerlerle** daha önce işlendi |
| `400` / `404` / `422` / anahtarsız `409` | **Başarısız**: elle "Yeniden dene" ya da gerekçeyle "Vazgeç" | İş kuralı hatası: malzeme yok, sipariş kapalı, dönem kapalı |
| `5xx`, `429`, `401`, `403`, zaman aşımı | Artan aralıkla 12 deneme (~5,5 saat), sonra Başarısız | Geçici hata |

**Aynı anahtar farklı değerlerle gelirse adaptör `409` değil `422` dönmelidir** (iyi adet, fire, plan, duruş, iş emri
karşılaştırılır). Bu, MES yedekten döndükten sonra kapanış farklı girildiğinde olur; `409` dönülürse fark sessizce
kaybolur. Yönetici mesajdan **Vazgeç**er, kapanışın kilidini açıp yeniden kapatır: sıra 2 (düzeltme) gider.

Adaptör `Idempotency-Key` değerini ERP belge numarasıyla birlikte **kalıcı** saklamalıdır; çift teyit stoğu bozar.
Hata cümlesi `ProblemDetails.title` alanında dönerse ERP ekranında görünür. Aynı vardiyanın mesajları sırayla gider.

## 6. Önerilen ilk hedef: Logo ya da SAP

- Pilot fabrika hangisini kullanıyorsa o. İkisi de yoksa **Logo** (Türkiye'deki orta ölçekli üreticide yaygın).
- Sıra: (1) iş emrini ERP'den okuyup MES'e gönderen adaptör, (2) yalnızca iyi adet ve fire teyidi, (3) düzeltme ve
  iptal, (4) gerekirse tüketim.
- Önce ERP'nin **test şirketinde**, en az bir hafta; her gün kuyruk, ERP belgeleri ve elle sayım karşılaştırılır.

## Bilinen sınırlar

Vardiyada hat başına tek iş emri varsayılır (vardiya içi emir değişimi ve parçalı teyit yok). `Erp:Enabled=false`
iken kilitlenen kapanışlar sonradan kuyruğa alınmaz. Gönderici tek uygulama örneği içindir.
