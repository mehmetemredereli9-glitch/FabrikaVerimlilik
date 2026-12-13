# Güvenlik

Bu belge uygulamadaki güvenlik önlemlerinin durumunu, yetki matrisini ve fabrika kurulumunda yapılması gerekenleri
anlatır. **Bağımsız bir denetim ya da sızma testi yapılmadı**; aşağıdaki liste geliştiricinin kendi değerlendirmesidir.

## 1. OWASP ASVS 4.0 — L2 kontrol listesi (özet)

Bölüm başlıkları ASVS 4.0.3'tendir; maddeler tek tek değil, konu bazında özetlenmiştir.
Durum: **Var** = uygulamada var ve çoğu testli, **Kısmi**, **Yok**, **Kurulum** = işletmenin yapması gerekir.

| Bölüm | Konu | Durum | Açıklama |
|---|---|---|---|
| V1 Mimari | Tehdit modeli, güvenlik mimarisi belgesi | Kısmi | Bu belge ve ağ ayrımı (bölüm 5) var; resmi tehdit modeli yok. |
| V2 Kimlik doğrulama | Şifre politikası, PBKDF2 özet, genel hata mesajı | Var | `PasswordPolicy`, `UserAuthService`. |
| V2 | Kaba kuvvet koruması | Var | 5 hatalı denemede 15 dk kilit; IP başına dakikada 30 deneme. |
| V2 | Sızdırılmış şifre listesiyle karşılaştırma | Yok | Dış servis ya da yerel liste gerekir. |
| V2 | İki adımlı doğrulama (TOTP, kurtarma kodları) | Var | İsteğe bağlı; `Security:RequireAdminMfa=true` ile yöneticiye zorunlu. |
| V2 | Kimlik bilgisi kurtarma | Var | Yönetici geçici şifre verir / MFA sıfırlar; e-posta ile kurtarma yok. |
| V3 Oturum | HttpOnly, SameSite=Strict, Secure çerez; 8 saat hareketsizlikte düşme | Var | Şifre, rol, aktiflik, MFA değişince oturumlar düşer. |
| V3 | Mutlak oturum süresi | Yok | Süre kullanım oldukça uzar (sliding). |
| V4 Erişim denetimi | Varsayılan ret, rol bazlı yetki, CSRF koruması | Var | Matris bölüm 2'de, testle doğrulanır. |
| V5 Girdi / çıktı | Razor kaçışlaması, parametreli sorgu (EF), CSV formül koruması | Var | |
| V5 | CSP, gömülü betik yok | Var | `style-src` için `unsafe-inline` var (Kısmi). |
| V6 Kriptografi | Kriptografik rastgele üretici, AES-256-GCM yedek, DataProtection | Var | |
| V6 | Veritabanı dosyasının şifrelenmesi | Kurulum | Disk şifrelemesi (BitLocker / LUKS) ya da PostgreSQL tarafında. |
| V7 Kayıt / izleme | Denetim izi (SHA-256 zinciri), güvenlik olayları ekranı | Var | `/Security`; şifre ve kodlar kayda yazılmaz. |
| V7 | Uyarı / SIEM aktarımı | Kısmi | OpenTelemetry ile log aktarılabilir; hazır alarm kuralı yok. |
| V8 Veri koruma | Hassas veri için saklama / silme politikası | Kısmi | Personel silme kuralları var; KVKK envanteri işletmeye ait. |
| V9 İletişim | TLS | Kurulum | Ters vekil ya da platform TLS'i; HSTS uygulamada açık. |
| V10 Kötü amaçlı kod | Bağımlılık taraması | Kısmi | `dotnet list package --vulnerable` elle; otomatik tarama yok. |
| V11 İş mantığı | Vardiya kilidi, eşzamanlılık denetimi, idempotent ERP mesajları | Var | |
| V12 Dosya | Kullanıcıdan dosya yükleme yok | Uygulanmaz | |
| V13 API | Kimlik doğrulamalı API, ERP için API anahtarı ve hız sınırı | Var | |
| V14 Yapılandırma | Güvenlik başlıkları, sırların depoda tutulmaması | Var | Demo hesapları ve hızlı giriş yalnızca geliştirme / demo içindir. |

## 2. Yetki matrisi

Koddaki `[Authorize]` özniteliklerinden üretilir; `AuthorizationMatrixTests` tablonun kodla aynı olduğunu ve her
satırın gerçek istekle beklendiği gibi davrandığını denetler. Bazı işlemlerde ek olarak kayıt bazlı kural vardır
(ör. operatör yalnızca kendi kaydını görür); bu tabloda görünmez.

<!-- matris -->
| İşlem | Admin | Engineer | Worker | Anonim |
|---|:-:|:-:|:-:|:-:|
| `GET /Account/AccessDenied` | ✓ | ✓ | ✓ | ✓ |
| `GET /Account/ChangePassword` | ✓ | ✓ | ✓ | – |
| `POST /Account/ChangePassword` | ✓ | ✓ | ✓ | – |
| `GET /Account/Login` | ✓ | ✓ | ✓ | ✓ |
| `POST /Account/Login` | ✓ | ✓ | ✓ | ✓ |
| `POST /Account/Logout` | ✓ | ✓ | ✓ | – |
| `POST /Account/Mfa` | ✓ | ✓ | ✓ | ✓ |
| `POST /Account/MfaDisable` | ✓ | ✓ | ✓ | – |
| `POST /Account/MfaEnable` | ✓ | ✓ | ✓ | – |
| `GET /Account/MfaSetup` | ✓ | ✓ | ✓ | – |
| `POST /Account/QuickLogin` | ✓ | ✓ | ✓ | ✓ |
| `POST /Enterprise/AcknowledgeHandover` | ✓ | – | – | – |
| `POST /Enterprise/AddAction` | ✓ | – | – | – |
| `POST /Enterprise/AddHandover` | ✓ | – | – | – |
| `POST /Enterprise/BackupDatabase` | ✓ | – | – | – |
| `POST /Enterprise/CloseAction` | ✓ | – | – | – |
| `GET /Enterprise/ExportCostCsv` | ✓ | – | – | – |
| `GET /Enterprise/Index` | ✓ | – | – | – |
| `POST /Enterprise/SaveThresholds` | ✓ | – | – | – |
| `GET /Error` | ✓ | ✓ | ✓ | ✓ |
| `GET /Error/{code:int}` | ✓ | ✓ | ✓ | ✓ |
| `GET /Home/Index` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddAttendance` | ✓ | ✓ | – | – |
| `POST /Portal/AddBranch` | ✓ | – | – | – |
| `POST /Portal/AddDowntimeRecord` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddLeaveRequest` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddMasterCode` | ✓ | – | – | – |
| `POST /Portal/AddOperatorRecord` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddOvertimeRule` | ✓ | – | – | – |
| `POST /Portal/AddPersonnel` | ✓ | – | – | – |
| `POST /Portal/AddSchedule` | ✓ | – | – | – |
| `POST /Portal/AddStation` | ✓ | – | – | – |
| `POST /Portal/AddSupportTicket` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddTask` | ✓ | ✓ | ✓ | – |
| `POST /Portal/AddTeam` | ✓ | – | – | – |
| `GET /Portal/Attendance` | ✓ | ✓ | ✓ | – |
| `GET /Portal/AuditLogs` | ✓ | – | – | – |
| `GET /Portal/Branches` | ✓ | – | – | – |
| `POST /Portal/BulkToggleShiftLock` | ✓ | – | – | – |
| `POST /Portal/CleanupDuplicateClosures` | ✓ | – | – | – |
| `POST /Portal/CloseShift` | ✓ | ✓ | – | – |
| `POST /Portal/DeleteRecord` | ✓ | – | – | – |
| `POST /Portal/DiscardErpMessage` | ✓ | – | – | – |
| `GET /Portal/DownloadWeeklyScheduleCsv` | ✓ | – | – | – |
| `GET /Portal/DowntimeAnalysis` | ✓ | ✓ | ✓ | – |
| `POST /Portal/EditTask` | ✓ | ✓ | – | – |
| `GET /Portal/Erp` | ✓ | ✓ | – | – |
| `GET /Portal/ExportDowntimeCsv` | ✓ | ✓ | ✓ | – |
| `GET /Portal/ExportShiftClosuresCsv` | ✓ | ✓ | – | – |
| `GET /Portal/LateArrivals` | ✓ | ✓ | ✓ | – |
| `GET /Portal/LeaveRequests` | ✓ | ✓ | ✓ | – |
| `GET /Portal/Locations` | ✓ | – | – | – |
| `GET /Portal/MasterCodes` | ✓ | ✓ | ✓ | – |
| `GET /Portal/Operator` | ✓ | ✓ | ✓ | – |
| `GET /Portal/OvertimeRules` | ✓ | – | – | – |
| `GET /Portal/Personnel` | ✓ | – | – | – |
| `POST /Portal/RetryErpMessage` | ✓ | – | – | – |
| `POST /Portal/SaveShiftAssignment` | ✓ | – | – | – |
| `POST /Portal/SetLeaveStatus` | ✓ | ✓ | – | – |
| `GET /Portal/Settings` | ✓ | ✓ | ✓ | – |
| `GET /Portal/ShiftClosureSuggestion` | ✓ | ✓ | – | – |
| `GET /Portal/ShiftClosures` | ✓ | ✓ | – | – |
| `GET /Portal/Stations` | ✓ | – | – | – |
| `GET /Portal/Support` | ✓ | ✓ | ✓ | – |
| `GET /Portal/Tasks` | ✓ | ✓ | ✓ | – |
| `GET /Portal/Teams` | ✓ | – | – | – |
| `POST /Portal/ToggleBranch` | ✓ | – | – | – |
| `POST /Portal/TogglePersonnel` | ✓ | – | – | – |
| `POST /Portal/ToggleSchedule` | ✓ | – | – | – |
| `POST /Portal/ToggleShiftLock` | ✓ | – | – | – |
| `POST /Portal/ToggleStation` | ✓ | – | – | – |
| `POST /Portal/ToggleTask` | ✓ | ✓ | – | – |
| `GET /Portal/UserGuide` | ✓ | ✓ | ✓ | – |
| `GET /Portal/WorkSchedules` | ✓ | – | – | – |
| `POST /Reports/ClearSpcLimits` | ✓ | ✓ | – | – |
| `GET /Reports/ExportCsv` | ✓ | ✓ | – | – |
| `POST /Reports/FreezeSpcLimits` | ✓ | ✓ | – | – |
| `GET /Reports/Index` | ✓ | ✓ | – | – |
| `GET /Security/Index` | ✓ | – | – | – |
| `POST /Users/Create` | ✓ | – | – | – |
| `GET /Users/Edit` | ✓ | – | – | – |
| `POST /Users/Edit` | ✓ | – | – | – |
| `GET /Users/Index` | ✓ | – | – | – |
| `POST /Users/ResetMfa` | ✓ | – | – | – |
| `POST /Users/ResetPassword` | ✓ | – | – | – |
| `POST /Users/SetActive` | ✓ | – | – | – |
| `POST /Users/Unlock` | ✓ | – | – | – |
| `GET /api/v1/erp/work-orders/{orderNo}` | API anahtarı | – | – | – |
| `PUT /api/v1/erp/work-orders/{orderNo}` | API anahtarı | – | – | – |
| `GET /api/v1/lines` | ✓ | ✓ | ✓ | – |
| `GET /api/v1/me` | ✓ | ✓ | ✓ | – |
| `GET /api/v1/oee/summary` | ✓ | ✓ | – | – |
| `GET /api/v1/shift-closures` | ✓ | ✓ | – | – |
| `POST /api/v1/shift-closures` | ✓ | ✓ | – | – |
| `GET /api/v1/shift-closures/{id:int}` | ✓ | ✓ | – | – |
<!-- /matris -->

## 3. İki adımlı doğrulama

- Kurulum: sağ üst menü → **İki Adımlı Doğrulama** → QR kodu okutun, şifre ve kodu girin, 10 kurtarma kodunu saklayın.
- Zorunlu kılma: `Security__RequireAdminMfa=true`. Açık oturumlar bir sonraki girişte etkilenir.
- Telefon kaybı: kurtarma kodu; yoksa başka bir yönetici **Kullanıcı Yönetimi → MFA Sıfırla**.
- Tek yönetici her ikisini de kaybettiyse sunucuda: `dotnet FabrikaVerimlilik.dll mfa-sifirla <kullanıcı>`.
- Herkese açık demoda kurulum kapalıdır; demo hızlı girişinde MFA istenmez.
- Sunucu saati doğru olmalı (NTP); kod penceresi ±30 saniyedir.

## 4. Gizli anahtar yönetimi

Depoya gizli anahtar yazılmaz. Değerler ortam değişkeniyle verilir (`:` yerine `__`):

| Değer | Değişken |
|---|---|
| PostgreSQL bağlantısı | `ConnectionStrings__Postgres` |
| ERP API anahtarı | `Erp__InboundApiKey` |
| Yedek şifreleme anahtarı | `Backup__EncryptionKey` |
| Oturum / MFA anahtar halkası klasörü | `Storage__DataProtectionKeys` |

- `Storage__DataProtectionKeys` klasörü **kalıcı** olmalı ve veritabanından ayrı yedeklenmelidir. Kaybolursa MFA
  anahtarları çözülemez (kurtarma kodları çalışır, yönetici sıfırlayabilir) ve oturumlar düşer.
- Azure'da: değerler Key Vault'ta tutulup App Service / Container Apps "Key Vault reference" ile ortam değişkenine
  bağlanabilir; kod değişikliği gerekmez. Bu yol **denenmedi**.
- Linux / Docker'da: `docker secret` ya da yalnızca servis kullanıcısının okuyabildiği bir `.env` dosyası.

### Sertifika ve anahtar değişimi

| Ne | Ne zaman | Nasıl |
|---|---|---|
| HTTPS sertifikası | Süresi dolmadan 30 gün önce | Ters vekilde yenileyin (Let's Encrypt ise otomatik); uygulama yeniden başlatması gerekmez. |
| OPC UA istemci sertifikası | Yıllık ya da sızıntı şüphesinde | Yeni sertifikayı üretin, PLC güven listesine ekleyin, uygulamayı yeniden başlatın, eskisini PLC'den silin. |
| ERP API anahtarı | 6-12 ayda bir | Yeni anahtarı ERP ve uygulamaya birlikte verin; kısa bir bakım penceresi gerekir (tek anahtar desteklenir). |
| Yedek şifreleme anahtarı | Sızıntı şüphesinde | Yeni anahtar yeni yedekler içindir; eski anahtarı eski yedekler silinene kadar saklayın. |

## 5. Ofis ağı / OT ağı ayrımı

Uygulama sunucusu PLC ağına doğrudan ofisten erişilemeyecek şekilde bir ara bölgede (DMZ) durmalıdır.

```
Ofis ağı (BT) ──443──▶ [ DMZ: MES sunucusu ] ──4840──▶ OT ağı: PLC / OPC UA sunucuları
                              │
                              └──▶ ERP (yalnızca ERP sunucusunun adresi ve portu)
```

| Kaynak | Hedef | Port | Kural |
|---|---|---|---|
| Ofis / tablet ağı | MES (DMZ) | TCP 443 | İzin |
| MES (DMZ) | PLC (OT) | TCP 4840 (OPC UA; sunucuya göre değişebilir) | İzin; bağlantıyı yalnızca MES başlatır |
| MES (DMZ) | ERP | ERP'nin HTTPS portu | İzin |
| ERP | MES (DMZ) | TCP 443, yalnızca `/api/v1/erp/*` | İzin |
| Ofis ağı | OT ağı | hepsi | Engelle |
| OT ağı | İnternet | hepsi | Engelle |
| Diğer her şey | | | Engelle (varsayılan) |

OPC UA için `SignAndEncrypt` güvenlik modu ve kullanıcı adı ya da sertifika ile oturum kullanın; `None` yalnızca
yerel denemeler içindir. Bu ağ kurulumu gerçek bir fabrikada **henüz uygulanmadı**.
