# FabrikaVerimlilik MES

> **Canlı demo / Live demo:** **https://fabrikaverimlilik-demo.onrender.com**
> Kurulum gerektirmez; giriş sayfasındaki tek tıkla demo kartlarını kullanın. Ücretsiz sunucu uykudaysa ilk açılış ~1 dakika sürer; veriler her açılışta sıfırlanır. Demoda kullanıcı yönetimi işlemleri kapalı. ERP ve makine simülatörleri uygulamanın içinde çalışır; API dokümanı `/swagger` adresinde salt okunurdur.
> _No install: use the one-click demo cards on the login page. On the free tier the first load after idle takes ~1 minute; data resets on every restart. The ERP and machine simulators run in-process; read-only API docs at `/swagger`._

## English summary

A portfolio **MES / OEE system** built with ASP.NET Core MVC (.NET 10), EF Core 10 and SQLite (default) or PostgreSQL.

- **Shift closing and OEE lock:** a locked record is final; correcting it goes through a revision flow (unlock with a reason, edit, lock again).
- **Tamper-evident audit trail:** every entry is chained to the previous one with SHA-256.
- **REST API** with OpenAPI, and a **SignalR** live dashboard.
- **OPC UA machine connection:** downtime records open automatically; a PLC simulator is included.
- **ERP integration:** work order API, transactional outbox, ordered retries, and a fake ERP to try it against.

```bash
dotnet run    # requires the .NET 10 SDK, then open http://localhost:5277
```

**650+ automated tests** (5 need PostgreSQL) (unit/service and end-to-end). GitHub Actions CI builds, tests, checks code coverage,
scans packages for vulnerabilities and verifies the Docker image on every push to `main` and every pull request.

The rest of this README is in Turkish. See [design decisions](#tasarım-kararları--design-decisions).

[![CI](https://github.com/mehmetemredereli9-glitch/FabrikaVerimlilik/actions/workflows/ci.yml/badge.svg)](https://github.com/mehmetemredereli9-glitch/FabrikaVerimlilik/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
![SQLite](https://img.shields.io/badge/veritaban%C4%B1-SQLite-003B57)

Bir üretim tesisi için **Üretim Yürütme Sistemi (MES)**: vardiya kapanışı ve OEE (Toplam Ekipman Etkinliği)
takibi, duruş/fire Pareto analizi, PDKS (giriş-çıkış), izin ve vardiya planlama, rol bazlı yetki ve denetim izi.

| | |
|---|---|
| **Kimin için** | 3 vardiyalı, birden çok üretim hattı olan bir fabrikada **vardiya mühendisi**, **üretim müdürü** ve **operatör**. |
| **Ana senaryo** | Makine durunca duruş kaydı **OPC UA üzerinden kendiliğinden açılır** (operatör de elle girebilir) → vardiya sonunda mühendis gün + vardiyayı seçer, kayıplar kayıtlardan **otomatik gelir** → OEE hesaplanır ve kapanış **kilitlenir** → üretim, ERP'den gelen **iş emrine** sayılır ve teyit ERP'ye **kayıpsız** gider → müdür dashboard'da ve raporda izler. Kilitli veriye dokunmak **gerekçe** ister; her değişiklik önceki / yeni değerleriyle **hash zincirli denetim izinde**. |
| **Kanıt** | 650'yi aşkın otomatik test (gece yarısı, eşzamanlı kapanış, kilit / revizyon, yedekten dönüş, rol yetkileri), CI'da kod kapsamı + paket ve imaj güvenlik taraması + temiz kurulumla çalışan Docker imajı. |
| **Kapsam dışı (bilerek)** | Gerçek PLC ile saha denemesi (makine bağlantısı simülatörle doğrulandı), bordro, çok sunuculu kurulum: [Bilinen sınırlar](#bilinen-sınırlar). |

![Demo: rol bazlı giriş, OPC UA ile canlı OEE, alarm merkezi, operatör ekranı, MTBF/MTTR ve SPC, ERP mesaj kuyruğu, şifreli yedek, MFA ve güvenlik denetim izi](docs/demo.gif)

<sub>30 saniyelik tur: rol bazlı giriş → canlı OEE (OPC UA) → alarm merkezi → operatör ekranından duruş kaydı → MTBF / MTTR ve SPC → ERP mesaj kuyruğu → şifreli otomatik yedek → güvenlik denetim izi → Kullanım Rehberi. Görüntüler uygulamanın gerçek ekranlarıdır (demo verisi, PLC ve ERP simülatörleriyle). Video: [docs/demo.mp4](docs/demo.mp4).</sub>

---

## İçindekiler
- [Öne çıkanlar](#öne-çıkanlar)
- [30 günlük simülasyon pilotu](#30-günlük-simülasyon-pilotu)
- [Ekran görüntüleri](#ekran-görüntüleri)
- [Hızlı başlangıç](#hızlı-başlangıç)
- [Demo kullanıcılar ve roller](#demo-kullanıcılar-ve-roller)
- [Mimari](#mimari)
- [OEE nasıl hesaplanıyor?](#oee-nasıl-hesaplanıyor)
- [Güvenlik](#güvenlik)
- [REST API](#rest-api)
- [Makine bağlantısı (OPC UA)](#makine-bağlantısı-opc-ua)
- [ERP entegrasyonu](#erp-entegrasyonu)
- [Testler](#testler)
- [Veritabanı ve geçişler](#veritabanı-ve-geçişler)
- [Proje yapısı](#proje-yapısı)
- [Tasarım kararları](#tasarım-kararları--design-decisions)
- [Üretim hazırlığı](#üretim-hazırlığı)
- [Bilinen sınırlar](#bilinen-sınırlar)
- [Bakım: güvenlik ve paket güncelleme](#bakım-güvenlik-ve-paket-güncelleme)

---

## Öne çıkanlar

| Alan | Ne yapıyor? |
|---|---|
| **Vardiya kapanışı & OEE kilidi** | Mühendis gün + vardiyayı seçer (1: 08-16, 2: 16-24, 3: 00-08); form, o hat ve vardiya saatlerinde açılmış **duruş / fire kayıtlarını bulup toplamları önerir**. Kapanışta bu kayıtlar kapanışa **bağlanır**: bir kayıp iki vardiyada sayılamaz, kilitli kapanışa bağlı kayıt değiştirilemez / silinemez, mühendis öneriden farklı değer girerse fark denetim izine yazılır. OEE hesaplanır ve kayıt **kilitlenir**. Kilidi açmak **gerekçe** ister (kim / ne zaman / neden denetim izinde); yeniden kapatma revizyon olarak kilitlenir ve **önceki → yeni** değerler denetim izine yazılır (vardiyanın günü korunur, bağlar yenilenir). Aynı hat + vardiya iki kez kapatılamaz; iki mühendis aynı anda kapatırsa veritabanı yarışı çözer, kaybeden anlaşılır bir çakışma mesajı alır (testli). |
| **Dashboard (MES)** | Üstte fabrika durumu (çalışan / duran makine, aktif vardiya, PLC bağlantısı) ve hızlı işlemler; ortada OEE ve bileşenleri; **alarm merkezi**; altta canlı makineler, trend, hat performansı, Pareto ve öncelikli aksiyonlar. Operatör **kendi hattını**, mühendis önce problemleri, yönetici önce performansı görür. "Duruşu azaltırsak OEE ne olur?" simülatörü. |
| **Operatör ekranı** | Tablet için büyük dokunma hedefli duruş ve fire girişi (`/Portal/Operator`). |
| **Ortak arayüz standardı** | Tarih / vardiya / hat filtresi, tablolarda cihazda hatırlanan kolon seçimi; kurallar: [docs/TASARIM.md](docs/TASARIM.md). |
| **Üretim & OEE raporu** | Tarih / hat / vardiya filtreli rapor, hat ve vardiya kırılımı, Excel uyumlu CSV dışa aktarma. |
| **Üretim hatları (tek kaynak)** | Hatlar tek bir tablodan yönetilir; pasife alınan hatta yeni kapanış ve duruş/fire kaydı açılamaz. |
| **PDKS & izin** | Günlük giriş-çıkış kaydı, geç kalma / erken çıkış listesi; izin talebi, **çakışan izin engeli**, **dört göz ilkesi** (kimse kendi iznini onaylayamaz). |
| **Haftalık vardiya çizelgesi** | Gerçek kadrodan otomatik rotasyon (iki vardiya arasında en az **11 saat dinlenme**), elle gün bazında değişiklik, onaylı izinlerin çizelgeye otomatik yansıması, geçen hafta / bu hafta karşılaştırması. |
| **Kullanıcı yönetimi** | Hesap açma (tek seferlik geçici şifre), rol değiştirme, kilit açma, şifre sıfırlama; son aktif Admin korunur. |
| **Denetim izi** | Kritik her işlem (kapanış, onay, silme, rapor indirme, yetki değişikliği...) kim / ne zaman / ne yaptı olarak kaydedilir. Kayıtlar **SHA-256 hash zinciriyle** birbirine bağlıdır: veritabanında elle değiştirilen ya da aradan silinen kayıt ekranda tespit edilir (sınırları için Güvenlik bölümüne bakın). |
| **REST API + Swagger** | Vardiya kapanışı, OEE özeti ve hatlar için sürümlü JSON API; ekranlarla aynı iş kuralları. |
| **Makine bağlantısı (OPC UA)** | Uygulama hatların makinelerine OPC UA ile bağlanır: makine durunca **duruş kaydını kendisi açar** (nedeniyle: kalıp sıkışması, malzeme bekleme...), yeniden çalışınca **gerçek süreyi** yazar. Dashboard'daki makine kartında hat durumu ve üretim sayacı canlı akar. Gerçek PLC yerine projedeki **OPC UA simülatörüyle** (`tools/PlcSimulator`) çalışır; ayrıntı: [Makine bağlantısı](#makine-bağlantısı-opc-ua). |
| **ERP entegrasyonu** | ERP iş emirlerini API'ye gönderir; vardiya kapanınca üretim iş emrine sayılır ve **üretim teyidi** ERP'ye gider. Teyit kapanışla **aynı işlemde** kuyruğa yazılır (transactional outbox): ERP kapalıysa artan aralıkla yeniden denenir, iki kez gitse ERP tekrarı tanır (idempotency), reddedilirse yönetici görür ve yeniden dener. Sahte ERP'yle (`tools/ErpSimulator`) uçtan uca çalışır; ayrıntı: [ERP entegrasyonu](#erp-entegrasyonu). |
| **Canlı ekran (SignalR)** | Bir vardiya kapandığında, duruş / fire girildiğinde ya da kilit açıldığında açık olan tüm ekranlara **anında bildirim** düşer; dashboard **sayfa yenilenmeden** güncellenir ve değişen göstergeler kısa süre vurgulanır. Kilit açma gibi yönetim olaylarını yalnızca yönetici ve mühendis görür. Üst çubuktaki nokta bağlantı durumunu gösterir, kopan bağlantı kendiliğinden yeniden kurulur. |

Sol menü beş açılır kapanır gruptur (Genel, Üretim Yönetimi, Analiz ve Raporlama, Kurumsal Yönetim, Sistem); en altta rol bazlı **Kullanım Rehberi** ve terimler sözlüğü vardır.

## 30 günlük simülasyon pilotu

**Bu bir simülasyondur; gerçek fabrikada yapılmamıştır.** Uygulama, OPC UA makine simülatörü ve sahte ERP ayrı süreçler
olarak 30 simülasyon günü (270 vardiya kapanışı) koşturuldu; arada ERP kesintisi, bağlantı kopması, yeniden başlatma ve
veritabanı kaybı yaşatıldı.

| Ölçüm | Sonuç |
|---|---|
| Kayıp ya da çift kayıt (361 makine duruşu, 611 operatör girişi) | **0** (veritabanı kaybındaki 3 kapanış yeniden girildi) |
| ERP kesintilerinde kaybolan mesaj | **0** (270 teyit, çift işlenen 0) |
| Yedekten dönüş | **RPO 13,8 dk** (hedef ≤ 15), **RTO 9,4 sn** (yalnızca geri yükleme ve açılış) |
| Toparlanma | OPC UA ≤ 15 sn, uygulama ≤ 10 sn, ERP kuyruğu ≤ 16 dk |
| OEE doğruluğu | Gerçek değerden en çok **0,2 puan** fark |

Pilot üç gerçek hata buldu (biri: makine dururken vardiya kapatılınca o hattın sonraki duruşları hiç kaydedilmiyordu); üçü de
düzeltildi. Yöntem, sınırlar ve tüm tablolar: **[docs/PILOT-RAPORU.md](docs/PILOT-RAPORU.md)**

Mülakat için tek sayfalık özet: **[docs/PROJE-OZETI.md](docs/PROJE-OZETI.md)**

## Ekran görüntüleri

| Dashboard | Vardiya kapanışı |
|---|---|
| ![Dashboard](docs/screenshots/dashboard.png) | ![Vardiya kapanışı](docs/screenshots/shift-closures.png) |

| Üretim & OEE raporu | Swagger (REST API) |
|---|---|
| ![Rapor](docs/screenshots/report.png) | ![Swagger](docs/screenshots/swagger.png) |

| Koyu tema | Operatör ekranı (tablet / telefon) |
|---|---|
| ![Koyu tema](docs/screenshots/dashboard-dark.png) | <img src="docs/screenshots/mobile.png" alt="Telefonda operatör ekranı" width="260"> |

## Hızlı başlangıç

### .NET ile
Gereksinim: [.NET 10 SDK](https://dotnet.microsoft.com/download)

```bash
git clone https://github.com/mehmetemredereli9-glitch/FabrikaVerimlilik.git
cd FabrikaVerimlilik
dotnet run
```

Uygulama çalışırken kendi tarayıcınızda `http://localhost:5277` adresini açın. Veritabanı ilk açılışta geçişlerle (migrations) sıfırdan kurulur ve
örnek verilerle (son 30 günün 3 hat × 3 vardiya kapanışı, duruş / fire kayıtları) doldurulur; ayrıca bir kurulum
adımı yoktur. Geliştirme ortamında giriş ekranında tek tıkla
demo girişi ve `http://localhost:5277/swagger` API arayüzü açıktır.

### Docker ile
```bash
FV_INITIAL_PASSWORD=EnAz8Karakter1 docker compose up --build        # bash
$env:FV_INITIAL_PASSWORD="EnAz8Karakter1"; docker compose up --build  # PowerShell
```

<details>
<summary>Docker, gerçek kurulum ve ters vekil ayrıntıları</summary>

`http://localhost:8080` (container çalışırken kendi bilgisayarınızda) — Uygulama bu sefer canlı ortam ayarlarıyla çalışır (hızlı demo girişi ve Swagger kapalı).
Compose dosyası demo içindir (`Seed__DemoData=true`): demo hesaplar ve 30 günlük örnek veri, **sizin verdiğiniz**
ilk şifreyle oluşur; aşağıdaki geliştirme şifresi burada geçersizdir. Veritabanı, yedekler ve oturum anahtarları
`fv-data` volume'unda kalıcıdır.

**Gerçek kurulum** (`Seed__DemoData` verilmez): yalnızca tek bir `admin` hesabı, `Seed__InitialPassword` ile verilen
ilk şifreyle açılır (ilk girişte değiştirmek zorunlu); hiçbir örnek kayıt yazılmaz. Diğer hesaplar Kullanıcı
Yönetimi'nden, her biri kendi tek seferlik şifresiyle açılır. Şifre verilmezse uygulama hesap açmayı reddeder.

Ters vekil sunucu (Nginx, Traefik...) arkasında `Security__KnownProxies` ile vekilin IP adres(ler)i verilmelidir
(virgülle ayrılmış, tek tek IP): böylece giriş hız sınırı gerçek istemci IP'sine göre çalışır ve HTTPS doğru algılanır.

</details>

## Demo kullanıcılar ve roller

Geliştirme ortamında (`dotnet run`) ilk şifre hepsi için `1234`'tür ve **ilk girişte değiştirilmesi zorunludur** (yeni şifre en az 8 karakter,
harf + rakam içermeli ve kullanıcı adını içeremez).

| Kullanıcı | Rol | Görebildikleri |
|---|---|---|
| `selin.dogan` | **Admin** (Fabrika Müdürü) | Her şey: kullanıcı ve personel yönetimi, hatlar, kilit açma, denetim izi, yedekleme |
| `zeynep.koc` | **Engineer** (Vardiya Mühendisi) | Vardiya kapanışı, raporlar, izin onayı, PDKS kaydı, görevler |
| `mehmet.kaya`, `ali.yilmaz` | **Worker** (Operatör) | **Kendi** izin ve giriş-çıkış kayıtları, izin talebi; hat panosu (dashboard), görev ve duruş / fire bildirimi. Vardiya kapanışları, raporlar ve personel verileri kapalıdır. |

Yetki iki katmanda uygulanır: menü rolüne göre çizilir **ve** her controller/işlem sunucuda `[Authorize(Roles=...)]`
ile korunur. Ana ekranların her biri her rol için uçtan uca testlerle doğrulanır (yetki matrisi).

## Mimari

```mermaid
flowchart LR
    B[Tarayıcı<br/>açık / koyu tema, mobil] -->|Cookie oturumu<br/>antiforgery, CSP| MVC[MVC Controller'lar<br/>ince: istek → servis → görünüm]
    C[API istemcisi / Swagger] -->|JSON, ProblemDetails| API[REST API<br/>/api/v1]
    MVC --> S
    API --> S
    subgraph S[Servis katmanı: iş kuralları, birim testli]
        SC[ShiftClosureService<br/>kapanış, kilit, gerekçe, öneri]
        OEE[OeeCalculator]
        CAL[ShiftCalendar + FactoryTime<br/>vardiya penceresi, UTC]
        REC[OperationRecordService<br/>RecordDeletionService]
        RPT[ShiftReportService / DashboardService]
        USR[UserAuthService / UserManagementService]
        AT[AuditTrail + AuditChain<br/>SHA-256 zincir, çapa]
    end
    CLK[[TimeProvider]] -.-> S
    MET[[AppMetrics]] -.-> OTEL[(OpenTelemetry<br/>OTLP → Aspire / Grafana)]
    S --> EF[(EF Core 10<br/>SQLite)]
    EF -.->|kayıt başarılıysa| LIVE[LiveUpdateInterceptor]
    LIVE --> HUB[SignalR hub<br/>/hubs/live]
    PLC[[PLC / tools/PlcSimulator<br/>OPC UA sunucusu]] -->|OPC UA okuma| MON[MachineMonitorService<br/>arka plan]
    MON --> S
    HUB -.->|bildirim + canlı dashboard| B
    MIG[Migrations] --> EF
    H[/health/] --> EF
```
- **Kurallar serviste:** Çekirdek iş kuralları (vardiya kapanışı ve kilit, OEE, duruş / fire kayıtları, kullanıcı
  yönetimi, kayıt silme, vardiya çizelgesi, son admin koruması...) servislerdedir ve birim testlidir. Ekran ve API
  **aynı servisi** çağırır; API ayrı bir arka kapı değildir. Basit tanım ekranları (şube, ana veri kodu, destek talebi)
  doğrudan EF ile çalışır. Ortak kurallar tek yerde: form giriş kuralları `InputRules`, liste arama / filtre `ListFilter`,
  "şimdi" `TimeProvider`.
- **Arayüz:** Bootstrap 5.3 üzerine tek tema dosyası (`wwwroot/css/app.css`), **açık / koyu tema** (tercih tarayıcıda
  saklanır, ilk açılışta işletim sistemine uyar), telefon ve tablette açılır kapanır menü. Yazı tipi ve simgeler
  sunucudan gelir (CDN yok; CSP ile uyumlu, sayfada gömülü betik yok).
- **Canlı ekran tek noktadan:** Bildirimleri servisler değil, veritabanı katmanındaki tek bir yakalayıcı
  (`LiveUpdateInterceptor`, EF Core `SaveChangesInterceptor`) üretir. Böylece ekran, REST API ve toplu işlemler aynı
  bildirimi üretir; olay kayıttan önce toplanır, **yalnızca kayıt başarılıysa** gönderilir (çakışan kapanış bildirim
  üretmez), toplu işlemler tek özet bildirime iner, SignalR'a ulaşılamazsa işlem bozulmaz. Bildirim metni ekrana
  `textContent` ile yazılır (HTML olarak yorumlanmaz).
- **Tek OEE formülü:** `OeeCalculator` her yerde (kapanış, dashboard, rapor, API) kullanılır. Dönem OEE'si vardiya
  yüzdelerinin ortalaması değil, **toplam adet ve sürelerden** hesaplanır.
- **Zaman: veritabanı UTC, ekran fabrika saati.** Tüm zaman damgaları UTC saklanır; ekran, CSV, "bugün" ve dönem
  filtreleri fabrika saatine göredir (`Factory:TimeZone`, varsayılan `Europe/Istanbul`, bkz. `FactoryTime`). Sunucu
  hangi saat diliminde çalışırsa çalışsın gece vardiyası ve gün sınırları değişmez. Raporlar kapanış anına değil
  vardiyanın **üretim gününe** göre filtreler: gece yarısından sonra kapatılan akşam vardiyası kendi gününde sayılır.
  Vardiya takvimi (`ShiftCalendar`) gece yarısı ve geçiş anları dahil birim testlidir.
- **Tek denetim yazıcısı:** Tüm denetim kayıtları `AuditTrail` üzerinden yazılır; hash zinciri `AppDbContext.SaveChanges` içinde, iş verisiyle aynı işlemde (transaction) hesaplanır.
- **Şemanın tek sahibi migration'lardır:** Uygulama kodu tablo yaratmaz; eski veritabanları açılışta güvenle yükseltilir.

## OEE nasıl hesaplanıyor?

```
Planlanan süre    = Vardiya süresi (480 dk) − Mola − Planlı duruş (bakım, kurulum)
Çalışma süresi    = Planlanan süre − Plansız duruş
İdeal hız         = 1 / İdeal çevrim süresi (iş emri); yoksa hattın saatlik hedefi
Kullanılabilirlik = Çalışma süresi / Planlanan süre
Performans        = Üretilen / (İdeal hız × Çalışma süresi)   (%100 üstü kırpılmaz, "şüpheli veri" uyarısı)
Kalite            = (Üretilen − Fire) / Üretilen
OEE               = Kullanılabilirlik × Performans × Kalite   (= sağlam adet / teorik adet)
```
Örnek (480 dk vardiya, 30 dk mola → 450 dk; 20 dk duruş, ideal 450 adet, üretim 410, fire 5): %95,6 × %95,3 × %98,8 = **%90,0**
(405 sağlam / 450 ideal). Mola ve sabit planlı duruş `Shift:BreakMinutes` / `Shift:PlannedStopMinutes` ayarlarından,
kapanış formunda vardiya bazında değiştirilebilir.

Performans, duruşta geçen süre için üretim beklemez; böylece duruş hem kullanılabilirlikte hem performansta
iki kez cezalandırılmaz (standart OEE tanımı).

- **İdeal hız ana veriden gelir** (ERP iş emrindeki ideal çevrim süresi, yoksa hattın saatlik hedefi), kapanış formundan değil:
  plan adedini düşük girip performansı %100'e sabitlemek mümkün değildir.
- Dashboard, rapor, API ve maliyet ekranı **yalnızca kilitli** kapanışları sayar; kilidi açılıp düzeltilmekte olan
  kayıt hesaba girmez.

## Analitik

Üretim & OEE Raporu ekranında:

- **Kayıp dağılımı:** her duruş neden metninden *Arıza*, *Planlı* ya da *Malzeme / Organizasyon* sınıfına ayrılır
  (formda değiştirilebilir). **MTBF / MTTR yalnızca arızaları ve yalnızca kapanmış vardiyaları sayar;**
  MTBF = (planlanan süre − malzeme / organizasyon beklemesi − arıza duruşu) / arıza sayısı.
- **Olay zamanı:** duruş / fire kaydı girildiği ana değil olayın olduğu ana (`OccurredAt`, UTC) aittir; vardiya
  eşlemesi, kapanış önerisi, Pareto ve MTBF bunu kullanır. Formda boş bırakılırsa "şimdi"dir; `CreatedAt` giriş anı
  olarak saklanır. Kilitli vardiyaya geriye dönük ve 5 dakikadan ileri tarihli kayıt reddedilir.
- **Kayıt kodu benzersiz:** veritabanında benzersiz index; operatör ekranının ürettiği kod çakışırsa yenisiyle denenir.
- **Duruş nedeni kodlu:** kayıt formları nedeni listeden seçer, serbest metin yalnızca nottur; Pareto koda göre gruplar.
- **SPC, hat başına:** OEE için tekil değer kartı (σ = MR̄ / 1,128), fire oranı için p kartı (değişken limit). Western
  Electric kuralları (1 nokta 3σ dışında; 3'ün 2'si 2σ, 5'in 4'ü 1σ dışında; 8 nokta aynı tarafta) kural adıyla işaretlenir.
  Limitler bir başlangıç döneminden hesaplanıp sabitlenebilir (aşama I / aşama II).
- **Hat / ürün bazında fire:** ürün, kapanışa bağlı ERP iş emrinden gelir.

Çözümlü örnekler `AnalyticsTests`, `SpcTests` ve `OeeWorkedExamplesTests` içindedir.

## Güvenlik

İsteğe bağlı **iki adımlı doğrulama** (TOTP, QR, kurtarma kodları; `Security__RequireAdminMfa=true` ile yöneticiye zorunlu) ve
**Güvenlik Olayları** ekranı vardır. ASVS L2 kontrol listesi, testle doğrulanan yetki matrisi, sır yönetimi ve ağ ayrımı:
[docs/GUVENLIK.md](docs/GUVENLIK.md).

| Konu | Uygulama |
|---|---|
| Şifre saklama | PBKDF2 (`PasswordHasher`); eski SHA-256 hash'ler ilk başarılı girişte otomatik yükseltilir |
| Kaba kuvvet | Hesap başına 5 hatalı denemede 15 dk kilit + IP başına dakikada 30 giriş sınırı (rate limiting, `Security:LoginRateLimitPerMinute` ile ayarlanır) |
| Kullanıcı adı sızıntısı | Yanlış şifre, olmayan kullanıcı ve kilitli hesap **aynı** mesajı alır (kilit bilgisi yalnızca denetim izinde); olmayan hesapta da şifre doğrulaması kadar süre harcanır, yanıt süresi de bir şey ele vermez |
| Oturum | HttpOnly + SameSite=Strict + Secure çerez, 8 saat kayan süre; rol ya da bağlı personel kartı değişince / hesap pasife alınınca / şifre sıfırlanınca **açık oturum anında düşer** (güvenlik damgası) |
| İlk kurulum | Canlı ortamda hesaplar yalnızca yapılandırmadan verilen ilk şifreyle (`Seed__InitialPassword`, en az 8 karakter) açılır; ilk girişte değiştirmek zorunludur |
| CSRF | Tüm formlarda antiforgery token; API yalnızca `application/json` kabul eder |
| XSS | Razor otomatik kodlama + **Content-Security-Policy `script-src 'self'`**: sayfalarda gömülü JavaScript yok, kütüphaneler yerelde (CDN yok) |
| Diğer başlıklar | `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`, `Permissions-Policy`, HSTS |
| CSV enjeksiyonu | `=`, `+`, `-`, `@` ile başlayan hücreler Excel'de formül olarak çalışmasın diye kaçırılır |
| Yetki | Rol bazlı yetki her işlemde sunucuda; operatör yalnızca kendi kayıtlarını görür (KVKK: izin nedenleri sağlık bilgisi içerebilir). Personel kartı pasife alınan çalışanın hesabı giriş yapamaz ve açık oturumu düşer |
| Hatalar | Canlıda iç ayrıntı göstermeyen hata sayfası; API'de RFC 9457 ProblemDetails |
| Denetim izi bütünlüğü | Her kayıt bir öncekinin özetini içeren SHA-256 zinciriyle yazılır (`AuditChain`); Denetim İzi ekranı zinciri doğrular ve ilk bozuk kaydı gösterir (zincir başladıktan sonra özeti boşaltılmış kayıt da kırılma sayılır). **Çapa:** zincir anahtarsızdır; veritabanına tam yazma erişimi olan biri zinciri baştan hesaplayabilir ya da sondaki kayıtları silebilir ve zincir bunu tek başına göstermez. Bu yüzden son özet (çapa) veritabanı **dışına** çıkarılır: uygulama her açılışta loga yazar, Denetim İzi ekranı gösterir; saklanan çapa ekrana girilince zincirde yoksa silme / yeniden yazma tespit edilir (testli). Çapanın düzenli olarak bir dış sisteme (WORM depolama, e-posta) otomatik gönderilmesi sıradaki adımdır. |
| Dört göz ilkesi | Kimse kendi izin talebini onaylayamaz; personel kartına bağlı olmayan hesap onay veremez; yönetici kendi hesabını başka bir karta bağlayamaz; her karar denetim izine yazılır |
| Bağımlılıklar | CI her derlemede doğrudan ve dolaylı paketleri bilinen açıklara karşı tarar |

## Makine bağlantısı (OPC UA)

MES'in asıl verisi makineden gelir. Uygulama, hatların makinelerine (PLC) **OPC UA** ile bağlanır; OPC UA,
endüstride makine verisini okumak için kullanılan açık standarttır (Siemens, Beckhoff, B&R... PLC'leri destekler).

**Ne olur?**

| Makinede | Uygulamada |
|---|---|
| Hat duruyor (`HAT-02.Running = false`, `StopReason = 1`) | `MKN-HAT02-261213163512 · Kalıp sıkışması (makine)` duruş kaydı **kendiliğinden açılır**, tüm ekranlara canlı bildirim gider |
| Hat yeniden çalışıyor | Kaydın süresi gerçek duruşla yazılır (ör. 4 dk), denetim izine "Makine Duruşu Kapandı" düşer |
| Sayaç artıyor (`HAT-02.ProducedCount`) | Dashboard'daki makine kartında sayaç canlı akar |
| Bağlantı koptu | Uygulama çalışmaya devam eder (elle kayıt mümkün), kart "Bağlantı yok" der, `/health` **Degraded** döner, artan aralıkla yeniden bağlanılır |

Vardiya sonunda kapanış formu bu kayıtları da bulup önerir: kayıp artık operatörün hatırladığı değil, makinenin söylediğidir.

**Denemek için** iki pencere açın:

```bash
# 1) Makine simülatörü (gerçek bir OPC UA sunucusu, opc.tcp://localhost:4840)
dotnet run --project tools/PlcSimulator -- --fast      # --fast: sık ve kısa duruşlar (demo)

# 2) Uygulama, makine bağlantısı açık
dotnet run -- --Machines:Enabled=true
```

Simülatör penceresinde **1 / 2 / 3** tuşu o hattı durdurur / çalıştırır: dashboard'da kart kırmızıya döner, bildirim
düşer, duruş kaydı açılır.

**Tasarım notları**

- Kurallar `MachineDowntimeRecorder`'da ve birim testli: aynı duruş için iki kayıt açılmaz, uygulama yeniden başlarsa
  yarım kalan kayıt tamamlanır, kayıt kilitli bir kapanışa bağlandıysa makine de değiştiremez, pasif hat yok sayılır.
- OPC UA'ya özgü kod tek bir sınıfta (`OpcUaMachineConnector`, `IMachineConnector` arkasında); izleme ve kurallar
  protokolden bağımsız. MQTT / Modbus gibi başka bir kaynak aynı arayüzle eklenebilir.
- Okuma varsayılan olarak periyodiktir (2 sn, tek istekte tüm hatlar). `UseSubscription: true` ile OPC UA aboneliği
  (`MonitoredItem`) kullanılır; bağlantı koparsa abonelik yeniden kurulur.
- Yalnızca kalitesi `Good` olan değer kullanılır. Duruşun başlangıç ve bitişi PLC'nin `SourceTimestamp`'idir; damga
  boşsa, gelecekteyse ya da 24 saatten eskiyse sunucu zamanı alınır. PLC saati NTP ile eşitlenmelidir.
- Bağlantı koparsa 2, 4, 8, 16, sonra 30 sn aralıkla yeniden denenir.
- Simülatörle ve **bağımsız OPC UA sunucusuna (Microsoft opc-plc) karşı CI'da doğrulandı:** Sign & Encrypt, kullanıcı
  adı/şifre, elle güvenilen sunucu sertifikası, artan sayaç okuma ve sunucu yeniden başlayınca yeniden bağlanma
  (`OpcPlcTests`). **Gerçek bir PLC'de hâlâ denenmedi.** Gerçek PLC'de sinyal adları PLC programındaki etiketlerle
  eşleştirilir (`MachineSignals`) ya da `Machines:Tags` ile sinyal başına PLC düğümü verilir.

### Gerçek PLC'ye bağlanma

**Güvenlik modları** (`Machines:Security:Mode`)

| Mod | Anlamı |
|---|---|
| `SignAndEncrypt` (varsayılan) | Mesajlar imzalı ve şifreli |
| `Sign` | İmzalı, şifresiz (içerik ağda okunabilir) |
| `None` | Güvenlik yok. Development dışında uygulama **başlamaz** |

Sunucunun sunduğu uç noktalardan en güçlü politika seçilir: `Aes256_Sha256_RsaPss`, `Basic256Sha256`,
`Aes128_Sha256_RsaOaep`. SHA-1 kullanan eski politikalar kabul edilmez.

**Sertifika değişimi** (bir kez)

1. PLC'de OPC UA sunucusunu `Sign & Encrypt` uç noktasıyla açın, bir okuma kullanıcısı tanımlayın.
2. Uygulamayı başlatın. İstemci sertifikası yoksa `pki/own` altında kendiliğinden oluşur; PLC'nin tanınmayan
   sertifikası reddedilir ve `pki/rejected/certs` klasörüne yazılır.
3. PLC sertifikasının parmak izini PLC'nin kendi ekranındakiyle karşılaştırın, sonra dosyayı `pki/rejected/certs`
   klasöründen `pki/trusted/certs` klasörüne taşıyın.
4. `pki/own/certs` altındaki uygulama sertifikasını PLC'nin güvenilen istemciler listesine ekleyin.
5. Bağlantı kendiliğinden kurulur. Uygulama sertifikasının bitimine 30 günden az kalınca loga uyarı yazılır;
   yenilemek için `pki/own` içeriğini silip 4. adımı tekrarlayın.

PLC sertifikası `Endpoint`'teki ad ya da IP adresini içermelidir.

**Örnek `appsettings`**

```json
"Machines": {
  "Enabled": true,
  "Endpoint": "opc.tcp://192.168.1.10:4840",
  "NamespaceUri": "urn:PLC-ad-alani",
  "Lines": [ "HAT-01" ],
  "UseSubscription": false,
  "Username": "mes-okuma",
  "Security": {
    "Mode": "SignAndEncrypt",
    "AutoAcceptUntrustedCertificates": false,
    "PkiPath": "pki"
  }
}
```

Şifreyi dosyaya yazmayın: `Machines__Password` ortam değişkeniyle verin. `Username` boşsa anonim bağlanılır.
Kullanıcı girişi simülatörde `--user ad:şifre` ile denenebilir.
Güvenilen / reddedilen klasörleri ayrı yerde tutmak için `Security:TrustedPath` ve `Security:RejectedPath` kullanın.
Docker'da `PkiPath` kalıcı bir birime (volume) verilmelidir; yoksa her kurulumda sertifika yenilenir.

`AutoAcceptUntrustedCertificates: true` yalnızca simülatör içindir (`appsettings.Development.json`); gerçek ortamda
sahte bir sunucunun kabul edilmesine yol açar.

## ERP entegrasyonu

MES'te üretim yapılır, ERP'de (SAP, Logo, Netsis...) ise planlanır ve stoğa / maliyete yansır. İki sistem arasında
iki yönlü bir sözleşme var:

| Yön | Ne gider? | Nasıl? |
|---|---|---|
| **ERP → MES** | İş emri: ürün, hat, adet, teslim günü | ERP, `PUT /api/v1/erp/work-orders/{no}` çağırır (makine kimliği: `X-Api-Key`) |
| **MES → ERP** | Üretim teyidi: iş emrine sayılan iyi adet, fire, duruş, OEE | Vardiya kilitlenince **outbox** kuyruğuna yazılır, arka plan servisi ERP'ye gönderir |

Vardiya kapanınca kapanış, hattın **teslimi en yakın açık iş emrine** bağlanır; iş emrinin ilerlemesi (iyi adet, kalan,
yüzde, durum: Serbest → Üretimde → Tamamlandı) kilitli kapanışlardan hesaplanır, ayrıca saklanmaz. Kapanış formu
mühendise hangi iş emrine sayılacağını ve kalan adedi önceden gösterir.

```mermaid
sequenceDiagram
    participant ERP
    participant API as MES API
    participant DB as Veritabanı
    participant D as ERP gönderici
    ERP->>API: PUT /work-orders/WO-1001 (rev 1)
    API->>DB: iş emri (sürüm kontrolü)
    API-->>ERP: 201 Created
    Note over DB: Mühendis vardiyayı kapatır
    DB->>DB: kapanış + outbox mesajı (aynı işlem)
    loop her 5 sn
        D->>DB: zamanı gelen mesajlar
        D->>ERP: POST /production-confirmations (Idempotency-Key)
        alt 2xx / 409
            D->>DB: Gönderildi
        else 5xx / zaman aşımı
            D->>DB: 10 sn, 20 sn, 40 sn... sonra yeniden
        else 400 / 422
            D->>DB: Başarısız (yönetici ekranda görür)
        end
    end
```

**Güvenilirlik garantileri** (her biri testli):

| Sorun | Çözüm |
|---|---|
| Kapanış kaydedildi ama ERP'ye haber gitmedi (uygulama tam o an çöktü) | **Transactional outbox:** mesaj kapanışla **aynı veritabanı işleminde** yazılır (`ErpOutboxInterceptor`). Ya ikisi birden kaydolur ya hiçbiri. |
| ERP kapalı / yavaş | Mesaj kuyrukta bekler; üstel artan aralıkla (10 sn → en çok 1 saat) 12 kez denenir. Kapanış hiç beklemez. |
| Aynı teyit iki kez gitti (ağ tekrarı) | Her mesajın sabit bir `Idempotency-Key`'i var (`HAT-02/VRD-20261208-1:1:9F2C41AB` (hat/vardiya:sıra:içerik özeti)); ERP ikinciyi `409` ile geri çevirir ve yanıtta aynı anahtar varsa MES bunu başarı sayar. Anahtarsız bir `409` (ör. iş emri ERP'de kapalı) iş kuralı çatışmasıdır: başarı sayılmaz, mesaj Başarısız olur. |
| Düzeltme, asıl teyitten önce gitti | Aynı vardiyanın mesajları **sırayla** gider: önceki gitmeden (ya da yönetici vazgeçmeden) sonraki gönderilmez; ERP kararsızken bile 3. mesaj 2.'yi geçemez. Sırası gelmeyenler sorguda elenir, kuyruğu tıkamaz: diğer vardiyalar etkilenmez. |
| ERP mesajı reddetti (`422`: malzeme yok, iş emri kapalı...) | Tekrar denemek anlamsız: mesaj **Başarısız** olur, denetim izine ve yöneticilerin ekranına canlı bildirim düşer. Admin sorun giderilince **Yeniden dene**, teyit ERP'ye elle girildiyse gerekçe yazıp **Vazgeç** der (mesaj silinmez, vardiyanın sıradaki mesajları gider). |
| Aynı vardiya / iş emri aynı anda iki kez yazıldı | Teyidin sıra numarası benzersiz anahtarla korunur, iş emri sürümü iyimser eşzamanlılık belirteciyle: ikinci yazma kaydedilmez, anlaşılır bir `409` / çakışma mesajı alır (testli). |
| Demo verisi / geçmiş kayıtlar | Kurulumda yazılan geçmiş kapanışlar ERP'ye gönderilmez; yalnızca uygulama çalışırken kilitlenen kapanışlar teyit üretir. |
| Kapanış düzeltildi / silindi | Kilit açılıp yeniden kapatma **düzeltme teyidi** (`isCorrection`), ERP'ye gitmiş kapanışın silinmesi **iptal mesajı** gönderir. |
| ERP aynı iş emrini tekrar / eski sürümle gönderdi | `PUT` tekrar güvenlidir: aynı sürüm + aynı içerik değişiklik yapmaz (`200`), eski sürüm `409`, aynı sürüm farklı içerik `409`. |
| Üretimi başlamış iş emri ERP'de iptal edildi / hattı değişti | `409`: MES'teki üretim kaydı sessizce yetim kalmaz; planlama ile konuşulması gerekir. |

**Güvenlik:** ERP ucu kullanıcı oturumunu kabul etmez (bir Admin'in tarayıcısı bile iş emri yazamaz); yalnızca
`X-Api-Key` ile gelen ERP sistemi girer. Anahtar sabit zamanlı karşılaştırılır, tanımlı değilse uç kapalıdır, istek
sayısı sınırlıdır (dakikada 120). Giden çağrılar ERP'nin anahtarıyla (`Bearer`) imzalanır. Anahtarlar
`appsettings.json`'da boştur; canlıda ortam değişkeniyle verilir (`Erp__InboundApiKey`, `Erp__OutboundApiKey`).

**İzleme:** *ERP: İş Emirleri & Teyitler* ekranı (Admin, Mühendis) iş emirlerini ilerleme çubuklarıyla, kuyruğu
durum filtresiyle gösterir; `/health` başarısız mesaj ya da 15 dakikadan eski bekleyen mesaj varsa **Degraded** döner;
`fv.erp_messages` ölçümü OpenTelemetry'ye gider.

**Denemek için** Windows'ta proje klasöründeki `erp-demo.cmd`'ye çift tıklayın ya da iki pencere açın (gerçek ERP yerine projedeki sahte ERP, `tools/ErpSimulator`):

```bash
# 1) Sahte ERP (http://localhost:5300): açılışta 3 iş emri gönderir, gelen teyitleri listeler
dotnet run --project tools/ErpSimulator

# 2) Uygulama, ERP gönderimi açık
dotnet run -- --Erp:Enabled=true
```

Vardiya kapatın: teyit birkaç saniye içinde sahte ERP'nin sayfasına (http://localhost:5300) düşer. Sayfadaki düğmeler ya da konsoldaki tuşlarla: **D** ERP'yi "kapatır"
(mesajlar kuyrukta bekler, ekranda deneme sayısı ve sonraki deneme saati görünür; **D** ile açınca hepsi sırayla gider),
**R** sonraki mesajı reddeder (Başarısız → Yeniden dene), **W / U / C** yeni iş emri gönderir / günceller / iptal eder.

Gerçek bir SAP / Logo sistemine **bağlanmadı**; sözleşme (uçlar, başlıklar, durum kodları) bu tür entegrasyonlarda
kullanılan kalıplarla tasarlandı ve sahte ERP'ye karşı uçtan uca çalışır. Gerçek ERP'de alan eşlemesi
(malzeme kodu, iş merkezi) ve çoğu zaman araya bir entegrasyon katmanı (SAP PI/CPI, ara tablo) gerekir.

## REST API

Kimlik doğrulama web arayüzüyle aynı oturum çereziyle yapılır. Geliştirme ortamında `/swagger` adresinden denenebilir.

| Yöntem | Uç nokta | Rol | Açıklama |
|---|---|---|---|
| GET | `/api/v1/me` | Hepsi | Oturumdaki kullanıcı ve rolü |
| GET | `/api/v1/lines` | Hepsi | Üretim hatları |
| GET | `/api/v1/oee/summary?from&to&line&shift` | Admin, Engineer | Dönem OEE'si; hat ve vardiya kırılımı |
| GET | `/api/v1/shift-closures?from&to&line&page&pageSize` | Admin, Engineer | Kapanışlar (sayfalı, `X-Total-Count`) |
| GET | `/api/v1/shift-closures/{id}` | Admin, Engineer | Tek kapanış |
| POST | `/api/v1/shift-closures` | Admin, Engineer | Vardiya kapatır → `201` / kilitliyse `409` / geçersizse `400` |
| PUT | `/api/v1/erp/work-orders/{no}` | ERP sistemi (`X-Api-Key`) | İş emri oluşturur / günceller → `201` / `200` / eski sürüm `409` / geçersizse `400` |
| GET | `/api/v1/erp/work-orders/{no}` | ERP sistemi (`X-Api-Key`) | İş emri ve ilerlemesi (iyi adet, kalan, durum) |

Oturumsuz istek giriş sayfasına yönlendirilmez, `401` alır; tüm hatalar `application/problem+json` döner.

## Testler

Yük testi sonuçları ve sınırları: [docs/PERFORMANS.md](docs/PERFORMANS.md).

```bash
dotnet test tests/FabrikaVerimlilik.Tests
```

**650'yi aşkın test** (5'i PostgreSQL ister, bağlantı verilmezse atlanır), iki katman:

- **Birim / servis testleri** (gerçek motorla, bellekte SQLite): OEE formülü, vardiya kilidi ve revizyon,
  rapor toplamları, duruş / fire kayıt kuralları ve dönem filtresi, vardiya takvimi ve saat dilimi (gece yarısı /
  vardiya geçiş anları; saate bağlı kurallar `FakeTimeProvider` ile sabit saatte), eşzamanlı kapanış yarışı, kilit açma
  gerekçesi ve revizyon izi, izleme ölçümleri, duruş kayıtlarının kapanışa bağlanması, UTC veri geçişi, denetim izi hash zinciri ve çapası (kurcalama, kuyruktan silme ve zinciri yeniden yazma tespiti), veritabanı hatalarının ayrımı, şifre politikası, hesap kilitleme, kullanıcı yönetimi kuralları, vardiya çizelgesi, CSV güvenliği,
  veritabanı kurulumu ve eski şemadan yükseltme.
- **Uçtan uca testler** (`WebApplicationFactory`): uygulamanın tamamı bellekte başlatılır ve gerçek HTTP istekleri
  gönderilir — ana ekranlar × her rol için yetki matrisi, gerçek giriş akışı (antiforgery + cookie + zorunlu şifre
  değişikliği), API durum kodları, form iş kuralları, güvenlik başlıkları ve sayfalarda gömülü betik kalmadığı.
  Canlı ekran gerçek SignalR istemcisiyle test edilir: oturumsuz bağlantı reddedilir, API'den kapatılan vardiya
  bağlı operatör ekranına düşer, yönetim olayları operatöre gitmez.
- **Makine bağlantısı:** OPC UA yerine sahte makine ile — durunca kayıt açılması, süre yazılması (yukarı yuvarlama),
  tekrar eden okumada ve uygulama yeniden başlarken mükerrer kayıt olmaması, kilitli kapanışa bağlı kaydın makine
  tarafından değiştirilmemesi, bağlantı kopup geri geldiğinde izlemenin devam etmesi, sağlık kontrolü.
- **ERP entegrasyonu:** sahte ERP istemcisiyle — teyidin kapanışla aynı işlemde kuyruğa yazılması, düzeltme ve iptal
  mesajları, iş emrine bağlama ve ilerleme, iş emri sürüm kuralları, artan aralıkla yeniden deneme, aynı vardiyanın
  mesajlarının sırası, reddedilen mesaj ve yeniden deneme, HTTP sözleşmesi (başlıklar, durum kodu eşlemesi), sağlık
  kontrolü; uçtan uca: API anahtarı (oturum açmış kullanıcı bile giremez), tekrar güvenli `PUT`, `201/200/400/404/409`.

**Kod kapsamı** (satır, migration'lar ve üretilen kod hariç): iş kuralları (`Services`) **%84**, veri katmanı **%97**,
uygulama geneli **%72**. CI bu değerler eşiğin (80 / 90 / 70) altına düşerse kırılır (`tools/coverage_gate.py`).
Kapsam bir hedef değil, alarm: asıl güvence, yukarıdaki riskli senaryoların her birinin ayrı testi olmasıdır.

Testler gerçek veritabanına dokunmaz. GitHub Actions `main`'e her push'ta ve her PR'da derler, testleri çalıştırır,
**kod kapsamı raporu** üretir (özet çalıştırma sayfasında, HTML rapor `coverage-report` artifact'ında), paketleri
güvenlik açıklarına karşı tarar ve Docker imajının derlendiğini doğrular.

**Tarayıcı testleri (E2E):** `tests/FabrikaVerimlilik.E2E` (Playwright) dört rolün girişi, canlı bağlantı, operatör kaydı, vardiya kapanışı, SPC grafiği, menü, tema ve MFA sayfasını gerçek Chromium'da sınar; Playwright tarayıcısı kurulu değilse atlanır, CI'da ayrı "E2E" işinde koşar.

**CodeQL:** `.github/workflows/codeql.yml` C# ve JavaScript kodunu `security-extended` sorgularıyla her push, PR ve haftada bir tarar; bulgular ve gerekçeleri [docs/CODEQL.md](docs/CODEQL.md) dosyasında.

## Veritabanı ve geçişler

- EF Core 10 + SQLite (WAL modu, varsayılan) ya da PostgreSQL ([aşağıda](#postgresql)). SQLite bağlantı dizesi `appsettings.json` → `ConnectionStrings:DefaultConnection`.
- Şema değişikliği:
  ```bash
  dotnet ef migrations add <Ad> --context AppDbContext
  ```
  Uygulama açılışta bekleyen geçişleri kendisi uygular.
- **Geçişler neden birleştirilmiyor (squash)?** Her geçiş, sahadaki bir veritabanının geçmişidir. Eski geçişler silinip
  tek geçişe indirilirse, eski sürümle kurulmuş bir veritabanı yeni sürüme yükseltilemez. Veri düzelten geçişler
  (ör. saatleri UTC'ye çevirme) de bu yüzden ayrı ve testlidir (`UtcMigrationTests`, `DatabaseSetupTests`).
- Yönetici, **Kurumsal Kontrol Merkezi** ekranından tutarlı bir yedek alabilir (`VACUUM INTO`; WAL'daki son
  yazılanlar dahil). Yedeğin **geri yüklenebildiği** de test edilir: yedek dosyası uygulamanın veritabanı olarak
  açılır; şema güncel, veri eksiksiz, bütünlük kontrolü ve denetim zinciri sağlam olmalıdır (`BackupRestoreTests`).
  Geri yükleme adımları: [docs/FELAKET-KURTARMA.md](docs/FELAKET-KURTARMA.md).
- **Sağlık kontrolü:** `GET /health` oturum gerektirmeden `Healthy` / `Unhealthy` döner (veritabanı okunabiliyor mu).
  Ters vekil, Docker ya da izleme aracı için; hata ayrıntısı dışarı verilmez, loga yazılır. CI her push'ta imajı boş bir
  volume ile canlı ortam ayarlarında başlatıp bu uç noktayı kontrol eder (temiz kurulum kanıtı).
- **İzleme (OpenTelemetry):** uygulama kendi ölçümlerini üretir: kapanış sayısı (kapatıldı / revize / çakışma /
  reddedildi), kapanış OEE dağılımı, giriş denemeleri, kilitli kayda engellenen müdahaleler. `OTEL_EXPORTER_OTLP_ENDPOINT`
  verilirse bu ölçümler, ASP.NET Core / EF Core metrikleri, istek izleri ve loglar OTLP ile dışarı aktarılır.
  Tek komutla yerel pano: `docker compose --profile izleme up --build` → http://localhost:18888 (ayrıntı
  `docker-compose.yml` başında). Pano kurmadan: `dotnet-counters monitor -n FabrikaVerimlilik --counters FabrikaVerimlilik`.
- **Prometheus + Grafana:** `/metrics` (ayarla açılır, anahtar ister), hazır panel ve alarm kuralları:
  [docs/IZLEME.md](docs/IZLEME.md).
- **Hata kaydı:** beklenmeyen hatalar loglanır; kullanıcı iç ayrıntı görmez, hata sayfasında **istek kimliği** görür
  (loglarda ve izlerde aynı kimlikle bulunur). Veritabanı hataları ayrıştırılır: yalnızca gerçek çakışma (aynı vardiya
  iki kez) kullanıcıya "çakışma" olarak gösterilir, diğerleri gizlenmez.
- Oturum anahtarı klasörü (`Storage:DataProtectionKeys`) yazılamıyorsa uygulama açılışta **net bir hata mesajıyla**
  durur; aksi halde form içeren her sayfa sebebi belirsiz 500 hatası verirdi.
- Veritabanı dosyası depoya **girmez** (`.gitignore`); her kurulum kendi veritabanını oluşturur.

### Yedekleme ve felaket kurtarma

Hedef: **RPO 15 dakika, RTO 1 saat**. Plan, ayarlar ve geri yükleme adımları:
[docs/FELAKET-KURTARMA.md](docs/FELAKET-KURTARMA.md).

`Backup__Enabled=true` ile 15 dakikada bir yedek alınır (tutma politikası, isteğe bağlı AES-GCM şifreleme, SHA-256,
günlük otomatik geri yükleme testi). Bulut SDK'sı yoktur: `Backup__RemoteDirectory` bir klasörü gösterir, o klasör
[rclone](https://rclone.org) ile buluta kopyalanır (zamanlanmış görev / cron, 15 dakikada bir; `rclone config` ile bir
kez uzak hedef tanımlanır):

```bash
rclone copy /yedek/uzak s3uzak:fabrika-yedek        # AWS S3 ve uyumluları
rclone copy /yedek/uzak azureuzak:fabrika-yedek     # Azure Blob Storage
```

Bu yol kullanılırsa sunucu dışı kopyanın gecikmesi rclone aralığı kadardır. `copy` uzaktaki eski dosyaları silmez;
buluttaki saklama süresini depolama yaşam döngüsü kuralıyla ayarlayın.

### PostgreSQL

Varsayılan SQLite'tır. PostgreSQL için ayarlar (`appsettings.json` ya da ortam değişkeni):

```bash
Database__Provider=Postgres
ConnectionStrings__Postgres="Host=localhost;Database=fabrika;Username=fabrika;Password=...;Maximum Pool Size=50;Minimum Pool Size=1"
```

Docker ile: `FV_DB_PROVIDER=Postgres docker compose --profile postgres up --build` (PowerShell: `$env:FV_DB_PROVIDER="Postgres"`).

- İki sağlayıcının **ayrı migration setleri** vardır; model aynıdır. Şema değişikliğinde ikisi de üretilir:
  ```bash
  dotnet ef migrations add <Ad> --context AppDbContext
  # PostgreSQL seti için sağlayıcı ayarı verilmelidir (sunucuya bağlanılmaz). PowerShell: $env:Database__Provider="Postgres"; ...
  Database__Provider=Postgres ConnectionStrings__Postgres="Host=localhost" dotnet ef migrations add <Ad> --context PostgresAppDbContext -o Migrations/Postgres
  ```
- Yedek (elle ve otomatik) `pg_dump` PATH'teyse alınır; değilse alınmaz ve ekranda yazar. Geri yükleme elledir:
  [docs/FELAKET-KURTARMA.md](docs/FELAKET-KURTARMA.md#geri-y%C3%BCkleme-postgresql).
- SQLite'taki veriler PostgreSQL'e **taşınmaz**; PostgreSQL boş veritabanıyla kurulur.
- Testler: `FV_TEST_POSTGRES` (veritabanı oluşturma yetkili sunucu bağlantı dizesi) verilirse PostgreSQL testleri de çalışır,
  verilmezse atlanır. CI bunları `postgres:17` servisiyle koşar.

## Proje yapısı

```
Controllers/        MVC ekranları (Portal/* modülleri) ve Api/* (REST)
Hubs/               SignalR canlı güncelleme kanalı
Services/Machines/  Makine bağlantısı: OPC UA istemcisi, izleme servisi, duruş kaydı kuralları
Services/Erp/       ERP entegrasyonu: iş emirleri, outbox gönderici, HTTP istemcisi, API anahtarı doğrulama
Services/           İş kuralları: vardiya kapanışı, OEE, rapor, dashboard, çizelge, kullanıcı, denetim izi
Data/               DbContext, açılış (migrate + örnek veri), eski veritabanı yükseltici
Migrations/         EF Core geçişleri (şemanın tek kaynağı)
Models/             Entity'ler
Views/              Razor görünümleri
wwwroot/            app.css (tema), js/ (site, theme, dashboard, live...), img/icons.svg, fonts/ (Inter), lib/ (Bootstrap, Chart.js, SignalR istemcisi)
tests/              xUnit: servis testleri + Integration/ (uçtan uca, güvenlik)
tools/              PlcSimulator (OPC UA makine simülatörü), ErpSimulator (sahte ERP), CI yardımcıları (kod kapsamı eşiği)
.github/workflows/  CI (E2E dahil), CodeQL, pilot
```

## Tasarım kararları / Design decisions

Her kararın bir getirisi ve bir bedeli var. Kapsam dışı bırakılanlar ayrıca [Bilinen sınırlar](#bilinen-sınırlar) bölümünde.

| Karar | Neden | Bedeli |
|---|---|---|
| **Varsayılan veritabanı SQLite, isteğe bağlı PostgreSQL** | SQLite ayrı sunucu gerektirmez: `dotnet run` ile kurulur, testler gerçek motorla bellekte çalışır; PostgreSQL ayarla seçilir. | İki migration seti birlikte tutulur. SQLite tek uygulama örneği için uygundur. |
| **Outbox, kapanışla aynı `SaveChanges` içinde yazılır** (`ErpOutboxInterceptor`) | Ya kapanış ve mesaj birlikte kaydolur ya hiçbiri. Ekran, API ve toplu işlemler ayrıca kod yazmadan aynı kurala uyar. | Teyit anında gitmez, arka plan servisini bekler. EF değişiklik izleyicisini atlayan yazmalar (`ExecuteUpdate` / `ExecuteDelete`) mesaj üretmez. |
| **Aynı vardiyanın mesajları sırayla gider** | Düzeltme ya da iptal, asıl teyidin önüne geçemez. | Başarısız bir mesaj, yönetici **Yeniden dene** ya da **Vazgeç** diyene kadar o vardiyanın sonraki mesajlarını bekletir. |
| **`409` yalnızca aynı `Idempotency-Key` yanıtta varsa başarıdır** | Başka bir `409` (ör. iş emri ERP'de kapalı) başarı sayılsaydı teyit sessizce kaybolurdu. | ERP'nin yanıtta anahtarı geri yazması gerekir; yazmazsa gerçek bir tekrar da **Başarısız** görünür. |
| **İş emrinde iyimser eşzamanlılık** (`WorkOrder.Revision`) | Kayıt kilitlemeden, eski ya da aynı anda gelen bir yazmanın yenisini ezmesi engellenir. | ERP sürüm numarasını doğru yönetmeli ve `409` alınca isteği yeniden değerlendirmelidir. |
| **Vardiya kapanışında iyimser eşzamanlılık** (`ShiftClosureRecord.Revision`) | Kilidi açık kaydı iki kişi düzeltirse son kaydeden sessizce kazanmaz: form ve API okunan sürümü gönderir, eskiyse istek reddedilir (`409`). | API istemcisi revizyondan önce kaydı okuyup `revision` değerini göndermek zorundadır; reddedilen kullanıcı sayfayı yenileyip tekrar girer. |
| **Liste filtreleri ve sayfalama SQL'de** (Türkçe harf kuralı veritabanı fonksiyonu `tr_norm`) | Ekran açmak tüm tabloyu belleğe çekmez; büyük listeler 50 satırlık sayfalarla gelir, Türkçe büyük-küçük harf eşleşmesi aynı kalır. | Büyük tablolarda (kapanış, duruş / fire, denetim izi) Türkçe normalleştirilmiş arama sütunları (`SearchKey`, `CategoryKey` vb.) kaydederken doldurulur; eşitlik filtreleri indeks kullanır. Ortada geçen metin araması (`%x%`) indeks kullanamaz, sütunu tarar; küçük ana veri tablolarında hâlâ `tr_norm` çalışır ([PERFORMANS.md](docs/PERFORMANS.md#büyük-veri)). Yazdırma ve "Tümünü Seç" yalnızca görünen sayfayı kapsar. |
| **Ekranlara tipli view model** (`Models/ViewModels`, `ViewBag` yok) | Yanlış ad ya da tip ekranda sessizce boş kalmaz, derlemede hata verir; her ekranın neye ihtiyacı olduğu tek yerde görünür. | Ekrana yeni bir alan eklemek için view model, controller ve view birlikte değişir. |
| **Demoda simülatörler uygulama içinde** (`Demo:InProcessSimulators`) | Ücretsiz sunucuda ikinci servis gerekmeden outbox, yeniden deneme, otomatik duruş ve makine kartı canlı görünür. | Sahte ERP'nin sözleşmesi `tools/ErpSimulator`'da bir kez daha durur; OPC UA katmanı demoda çalışmaz. |
| **Kurulum verisi ERP'ye gönderilmez** (`SuppressIntegrationEvents`) | Geçmiş / örnek kapanışlar "yeni olay" değildir; ERP eski vardiyalarla dolmaz, canlı bildirim de gitmez. | Kurulumda yazılan geçmiş ERP'de hiç görünmez; gerekirse ayrı bir aktarım gerekir. |
| **Kapanış OEE ile birlikte kilitlenir** | Raporlar yalnızca onaylanmış veriyi sayar; her düzeltme gerekçeli ve izlenebilir olur. | Küçük bir hata için bile kilit açıp yeniden kapatmak gerekir; kilidi açık kayıt o sırada raporlarda görünmez. |
| **Denetim izi SHA-256 ile zincirlenir** | Geçmiş bir kaydın sonradan değiştirilmesi fark edilir. | Denetim yazmaları sıraya girer (süreç içi kilit). Zincir anahtarsız olduğu için baştan yazmayı yakalamak dışarıda saklanan çapaya bağlıdır. |

## Üretim hazırlığı

Dürüst durum: uygulama **henüz bir fabrikada kullanılmadı**.

| Yapıldı (testli ya da yerelde denendi) | Pilot bekliyor (doğrulanmadı) |
|---|---|
| Kapanış, OEE, rapor, analitik, yetki matrisi, MFA | Gerçek kullanıcılarla 30 günlük kullanım |
| OPC UA bağlantısı simülatörle uçtan uca | Gerçek PLC, etiket eşlemesi, sertifika değişimi |
| ERP sözleşmesi ve outbox sahte ERP ile | SAP / Logo adaptörü ve ana veri eşleştirmesi |
| Yedekleme, geri yükleme tatbikatı (yerel) | Fabrika sunucusunda yedek hedefi ve tatbikat |
| Yük testi (tek makine, küçük veri) | Gerçek veri hacmi ve ağında performans |
| Güvenlik önlemleri ve öz değerlendirme | Ağ ayrımı, sızma testi, KVKK süreçleri |

Belgeler: [PLC devreye alma](docs/PLC-DEVREYE-ALMA.md) · [ERP entegrasyonu](docs/ERP-ENTEGRASYON.md) ·
[Pilot planı](docs/PILOT-PLANI.md) · [Güvenlik](docs/GUVENLIK.md) · [Felaket kurtarma](docs/FELAKET-KURTARMA.md)

## Bilinen sınırlar

Bu bir portföy projesi; aşağıdakiler bilerek kapsam dışında bırakıldı ve sıradaki adımlardır:

- **PostgreSQL:** ekrandan yedek / geri yükleme yoktur (`pg_dump`), SQLite verisi otomatik taşınmaz, sıralama kuralı veritabanının
  collation ayarına bağlıdır.
- **Makine bağlantısı gerçek PLC'de denenmedi;** simülatörle uçtan uca çalışır. Yalnızca duruş / sayaç / neden sinyalleri okunur; `PollSeconds`'tan kısa duruşlar (abonelikte
  de) kaçabilir. Hız, sıcaklık gibi proses verileri ve makine tarafında duruş geçmişi kapsam dışıdır.
- **ERP entegrasyonu gerçek bir ERP'ye bağlanmadı;** sahte ERP'yle uçtan uca çalışır. Bir vardiyada hat tek iş
  emri üretir varsayılır (vardiya içinde iş emri değişimi / parçalı teyit yok); malzeme tüketimi (backflush) ve
  stok hareketi gönderilmez. ERP gönderici **tek uygulama örneği** içindir: birden çok örnekte mesajların
  sahiplenilmesi (ör. `LockedUntil` kiralama sütunu ya da `FOR UPDATE SKIP LOCKED`) gerekir; Idempotency-Key ERP
  tarafında çift işlemeyi yine önler. `Erp:Enabled=false` iken kilitlenen kapanışlar sonradan kuyruğa alınmaz.
- **Vardiya takvimi sabittir** (3 × 8 saat, 08 / 16 / 00). Farklı vardiya düzeni (ör. 2 × 12) için `ShiftCalendar`
  yapılandırılabilir hale getirilmelidir.
- **Duruş kaydının vardiyası, kaydın açıldığı ana göre** bulunur. Vardiya bittikten sonra geriye dönük girilen bir
  arıza, girildiği vardiyaya düşer; arıza başlangıç saati ayrı bir alan olarak sıradaki adımdır.
- **Vardiya devir onayı** iki farklı yetkili gerektirir; tek yöneticili kurulumda devir onaylanamaz.
- **Denetim zinciri anahtarsızdır;** dışarıda saklanan çapa ile kurcalama tespit edilir, ama çapanın dış sisteme
  otomatik gönderimi yoktur (ayrıntı Güvenlik bölümünde).
- **Tek uygulama örneği için tasarlandı:** süreç içi kilit (denetim zinciri, eşzamanlı kapanış) tek sunucuda
  doğrudur. Birden çok örnek / yüksek erişilebilirlik için (PostgreSQL desteklense de) veritabanı seviyesinde kilit
  (ör. `SELECT ... FOR UPDATE` ya da advisory lock) gerekir; iş kuralları servislerde olduğu için değişiklik veri
  katmanıyla sınırlı kalır. Canlı ekran da tek örnek içindir: birden çok örnekte SignalR için ortak bir ileti
  katmanı (Redis backplane ya da Azure SignalR) gerekir.
- **Bordro ve izin bakiyesi bilerek kapsam dışıdır:** proje bir MES / OEE uygulamasıdır; yarım kalmış bir
  bordro modülü yerine çıkarılmıştır. İzin talebi, çakışma kontrolü ve onay akışı ise tam çalışır.
- **Haftalık çizelge** sabit V1 / V2 / V3 pencereleriyle 8 günlük bir döngü önerir; "Standart Çalışma Planları"
  tablosundaki tanımları henüz kullanmaz.
- **Destek talepleri** tüm kullanıcılara açık bir iç bildirim listesidir (kişiye özel değildir).
- `Security__KnownProxies` tek tek IP adresi kabul eder, ağ aralığı (CIDR) kabul etmez.

## Bakım: güvenlik ve paket güncelleme

Bilinen açık var mı?
```bash
dotnet list package --vulnerable --include-transitive
```

Güncel sürümler:
```bash
dotnet list package --outdated
```
Microsoft paketleri (`Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore.*`) hedef çerçeveyle aynı ana
sürümde tutulur: proje **.NET 10 (LTS)** kullandığı için `10.0.x` sürümlerine güncellenir; `11.x` paketleri .NET 11
gerektirir. Sürümler `.csproj` içinde bilerek sabittir: herkes (ve CI) birebir aynı paketlerle derler.
`System.Security.Cryptography.Pkcs` doğrudan kullanılmaz; EF araçlarının dolaylı getirdiği açıklı sürümü ezmek
için listededir.

## Lisans / License

[MIT](LICENSE) © 2026 Mehmet Emre Dereli. Kodu kullanabilir, değiştirebilir ve dağıtabilirsiniz; lisans metninin korunması yeterlidir.

---

Yönetim Bilişim Sistemleri bitirme dönemi portfolyo projesi — [GitHub](https://github.com/mehmetemredereli9-glitch)
