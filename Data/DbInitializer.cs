using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// Veritabanını uygulama açılışında hazırlar. Sıra önemlidir:
///  1) Eski (migration öncesi) veritabanı varsa tek seferlik köprüden geçirilir.
///  2) Bekleyen migration'lar uygulanır: şemanın TEK sahibi migration'lardır.
///  3) Boş tablolar için örnek (demo) veriler yazılır.
/// </summary>
public static class DbInitializer
{
    /// <summary>
    /// Demo kullanıcıların ilk şifresi. Hesaplar "ilk girişte şifre değiştir" işaretiyle
    /// oluşturulduğu için bu şifre yalnızca ilk girişte bir kez kullanılabilir.
    /// </summary>
    public const string DemoInitialPassword = "1234";

    private static readonly HashSet<string> DemoUserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "selin.dogan", "zeynep.koc", "mehmet.kaya", "ali.yilmaz"
    };

    /// <summary>Veritabanını hazırlar ve (gerekirse) ilk kullanıcıları ve örnek verileri yazar.</summary>
    /// <param name="db">Hedef veritabanı bağlamı.</param>
    /// <param name="logger">Kurulum adımlarının yazıldığı günlük; şifre asla yazılmaz.</param>
    /// <param name="initialPassword">İlk hesapların geçici şifresi; ilk girişte değiştirilmesi zorunludur.</param>
    /// <param name="seedDemoOperations">
    /// Son 30 günün örnek vardiya kapanışlarını ve duruş / fire kayıtlarını üretir (yalnızca boş veritabanında).
    /// Geliştirme ve Docker demosu içindir; gerçek kurulumda kapalı tutulur, aksi halde sahte üretim verisi oluşur.
    /// </param>
    /// <param name="seedDemoData">
    /// true: 4 demo kullanıcı (her rolden) ve örnek personel / izin kayıtları. false (gerçek kurulum):
    /// yalnızca tek bir "admin" hesabı açılır, hiçbir örnek kayıt yazılmaz.
    /// Örnek veriler YALNIZCA ilk kurulumda yazılır; sonradan bir tablo boşaltılırsa geri gelmez.
    /// </param>
    /// <param name="demoDays">Örnek geçmişin gün sayısı (Seed:DemoDays). 30'dan büyükse büyük veri ölçümü için
    /// günde onlarca duruş / fire, iş emirleri ve denetim izi de yazılır (bkz. docs/PERFORMANS.md).</param>
    public static async Task InitializeAsync(AppDbContext db, ILogger logger, string? initialPassword = DemoInitialPassword,
        bool seedDemoOperations = false, bool seedDemoData = true, int demoDays = 30)
    {
        LegacyDatabaseUpgrader.UpgradeIfNeeded(db, logger);

        await db.Database.MigrateAsync();

        // WAL: okuma ve yazma birbirini beklemez; ayar veritabanı dosyasında kalıcıdır.
        if (db.Database.IsSqlite())
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;");

        // Zaman damgalarını UTC'ye çeviren geçiş, özetin içindeki zamanı değiştirdiği için zinciri sıfırlar;
        // zincir burada en eski kayıttan yeniden kurulur ve bu bir denetim kaydıyla duyurulur.
        var rechained = await AuditChain.RebuildIfUnchainedAsync(db, "zaman damgaları UTC'ye çevrildi / zincir öncesi kayıtlar");
        if (rechained > 0)
            logger.LogInformation("{Count} denetim kaydı hash zincirine bağlandı.", rechained);

        // Çapa veritabanı dışına (uygulama loguna) yazılır: kuyruktan silme ya da zincirin yeniden yazılması
        // sonradan bu değerle tespit edilebilir (Denetim İzi ekranı → çapa kontrolü).
        if (await AuditChain.LatestAnchorAsync(db) is { } anchor)
            logger.LogInformation("Denetim zinciri çapası: #{Id} {Hash} ({CreatedAt:u})", anchor.Id, anchor.Hash, anchor.CreatedAt);

        // İlk kurulum: hiç kullanıcı yok. Örnek veriler yalnızca bu durumda yazılır.
        var freshInstall = !await db.SystemUsers.AnyAsync();

        // Kurulumda yazılan / düzeltilen kayıtlar yeni olay değildir: ERP'ye teyit gitmez, canlı bildirim düşmez.
        var suppressed = db.SuppressIntegrationEvents;
        db.SuppressIntegrationEvents = true;
        try
        {
            await SeedProductionLinesAsync(db);
            await SeedUsersAsync(db, initialPassword, seedDemoData);
            await SeedThresholdsAsync(db);
            if (freshInstall && seedDemoData)
                await SeedPortalDemoDataAsync(db);
            if (freshInstall && seedDemoData && seedDemoOperations)
                await SeedDemoOperationsAsync(db, FactoryTime.Now, demoDays);
            await LinkUsersToEmployeesAsync(db, logger);
            await BackfillLossClassesAsync(db, logger);
            await RecalculateStoredOeeAsync(db, logger);
        }
        finally
        {
            db.SuppressIntegrationEvents = suppressed;
        }
    }

    /// <summary>
    /// Kayıp sınıfı ve neden kodu alanları sonradan eklendi: boş olan eski duruş kayıtları neden metninden doldurulur
    /// (AppDbContext kaydederken doldurur). İdempotenttir.
    /// </summary>
    private static async Task BackfillLossClassesAsync(AppDbContext db, ILogger logger)
    {
        var downtimeKey = ListFilter.Normalize(OperationRecordService.CategoryDowntime);
        var records = await db.OperationTaskRecords.Where(r => r.CategoryKey == downtimeKey && (r.LossClass == "" || r.ReasonCode == "")).ToListAsync();
        if (records.Count == 0)
            return;
        foreach (var r in records)
            db.Entry(r).State = EntityState.Modified;
        await db.SaveChangesAsync();
        logger.LogInformation("{Count} duruş kaydına kayıp sınıfı / neden kodu yazıldı.", records.Count);
    }

    /// <summary>
    /// Kapanışta saklanan OEE puanını tek formülle (OeeCalculator) yeniden hesaplar. Formül düzeltildiğinde
    /// (performans artık duruş süresini dışarıda bırakır) eski kayıtlardaki puan, raporlardaki değerle aynı olsun
    /// diye gereklidir. Puan, kayıttaki adet ve sürelerden türetilen bir alandır; ham veriye dokunulmaz.
    /// İdempotenttir: yalnızca farklı olan kayıtlar güncellenir.
    /// </summary>
    private static async Task RecalculateStoredOeeAsync(AppDbContext db, ILogger logger)
    {
        var closures = await db.ShiftClosures.ToListAsync();
        var changed = 0;
        foreach (var c in closures)
        {
            var oee = ShiftClosureService.CalculateOee(c).Oee;
            if (Math.Abs(c.OeeScore - oee) > 0.05)
            {
                c.OeeScore = oee;
                changed++;
            }
        }

        if (changed > 0)
        {
            // Kilitli kayıtlarda türetilmiş alan değişti: kim / ne zaman / neden, denetim izinde görünsün.
            new AuditTrail(db).Add(new AuditActor("Sistem (açılış)", "Sistem"), "Veri Bütünlüğü", "OEE Puanları Yeniden Hesaplandı",
                $"{changed} kapanışın kayıtlı OEE puanı güncel formülle (OeeCalculator) yeniden hesaplandı; adet ve süreler değişmedi.");
            await db.SaveChangesAsync();
            logger.LogInformation("{Count} vardiya kapanışının OEE puanı güncel formülle yeniden hesaplandı.", changed);
        }
    }

    /// <summary>
    /// Eski veritabanlarını yeni kullanıcı modeline taşır (her açılışta çalışır, idempotenttir):
    /// boş güvenlik damgalarını doldurur, personel kartına bağlı olmayan kullanıcıları
    /// ad-soyad eşleşmesiyle bağlar ve eski "Beklemede" izin durumunu "Bekliyor"a çevirir.
    /// </summary>
    private static async Task LinkUsersToEmployeesAsync(AppDbContext db, ILogger logger)
    {
        // Demo operatör Ali Yılmaz'ın personel kartı eski kurulumlarda yoktu (yalnızca demo hesabı varsa).
        if (await db.SystemUsers.AnyAsync(u => u.UserName == "ali.yilmaz") &&
            await db.EmployeeRecords.AnyAsync() &&
            !await db.EmployeeRecords.AnyAsync(e => e.Code == "OP-105" || e.FullName == "Ali Yılmaz"))
        {
            db.EmployeeRecords.Add(AliYilmazEmployee());
            await db.SaveChangesAsync();
        }

        var users = await db.SystemUsers.ToListAsync();
        var employees = await db.EmployeeRecords.ToListAsync();
        var linkedIds = users.Where(u => u.EmployeeId.HasValue).Select(u => u.EmployeeId!.Value).ToHashSet();
        var changed = 0;

        foreach (var user in users)
        {
            if (string.IsNullOrWhiteSpace(user.SecurityStamp))
            {
                user.SecurityStamp = SystemUser.NewSecurityStamp();
                changed++;
            }

            // Ad-soyad eşleştirmesi YALNIZCA eski kurulumlardan gelen demo hesaplar içindir. Sonradan açılan
            // hesaplar admin tarafından elle bağlanır: aynı adlı yeni bir personel kartı, bir hesaba sessizce
            // başkasının izin / PDKS kayıtlarını açmamalı.
            if (user.EmployeeId is null && DemoUserNames.Contains(user.UserName))
            {
                var match = employees.Where(e => !linkedIds.Contains(e.Id) &&
                                                 string.Equals(e.FullName.Trim(), user.FullName.Trim(), StringComparison.CurrentCultureIgnoreCase))
                                     .ToList();
                // Yalnızca tek ve kesin eşleşme bağlanır; belirsiz durumda admin elle bağlar.
                if (match.Count == 1)
                {
                    user.EmployeeId = match[0].Id;
                    linkedIds.Add(match[0].Id);
                    changed++;
                }
            }
        }

        // Sicil ile ad uyuşmazlığı: personel kartı tek doğru kaynaktır (eski serbest metin girişlerinden kalma).
        var namesByCode = employees.GroupBy(e => e.Code.Trim().ToUpperInvariant())
                                   .Where(g => g.Count() == 1)
                                   .ToDictionary(g => g.Key, g => g.First().FullName);
        foreach (var att in await db.AttendanceRecords.ToListAsync())
            if (namesByCode.TryGetValue(att.Code.Trim().ToUpperInvariant(), out var name) && att.EmployeeName != name)
            { att.EmployeeName = name; changed++; }
        foreach (var lv in await db.LeaveRequestRecords.ToListAsync())
            if (namesByCode.TryGetValue(lv.Code.Trim().ToUpperInvariant(), out var name) && lv.EmployeeName != name)
            { lv.EmployeeName = name; changed++; }

        var legacyPending = await db.LeaveRequestRecords.Where(l => l.Status == "Beklemede").ToListAsync();
        foreach (var leave in legacyPending)
            leave.Status = LeaveStatus.Pending;
        changed += legacyPending.Count;

        if (changed > 0)
        {
            await db.SaveChangesAsync();
            logger.LogInformation("Kullanıcı-personel verisi tutarlı hale getirildi ({Count} değişiklik).", changed);
        }
    }

    private static EmployeeRecord AliYilmazEmployee() => new()
    {
        Code = "OP-105", FullName = "Ali Yılmaz", Role = "Saha Personeli", TeamName = "B Ekibi",
        Branch = "Merkez Fabrika", ShiftName = "2. Vardiya", IsActive = true
    };

    private static async Task SeedProductionLinesAsync(AppDbContext context)
    {
        // Hatların tek kaynağı bu tablodur. Eksik varsayılan hat (eski kurulumlarda HAT-03) eklenir;
        // admin'in pasife aldığı hat yeniden aktifleştirilmez.
        var defaultLines = new[]
        {
            new ProductionLine { Code = "HAT-01", Name = "Montaj Hattı 1", TargetUnitsPerHour = 60, IsActive = true },
            new ProductionLine { Code = "HAT-02", Name = "Montaj Hattı 2", TargetUnitsPerHour = 60, IsActive = true },
            new ProductionLine { Code = "HAT-03", Name = "Kaynak Hattı", TargetUnitsPerHour = 45, IsActive = true },
            new ProductionLine { Code = "PAK-01", Name = "Paketleme Hattı 1", TargetUnitsPerHour = 90, IsActive = true }
        };
        var existingLineCodes = (await context.ProductionLines.Select(l => l.Code).ToListAsync())
            .Select(c => c.Trim().ToUpperInvariant()).ToHashSet();
        var missingLines = defaultLines.Where(l => !existingLineCodes.Contains(l.Code)).ToList();
        if (missingLines.Count > 0)
        {
            context.ProductionLines.AddRange(missingLines);
            await context.SaveChangesAsync();
        }
    }

    /// <summary>Gerçek kurulumda açılan tek hesap. İlk girişte şifre değişir; diğer hesaplar Kullanıcı Yönetimi'nden açılır.</summary>
    public const string BootstrapAdminUserName = "admin";

    private static async Task SeedUsersAsync(AppDbContext db, string? initialPassword, bool demoUsers)
    {
        if (await db.SystemUsers.AnyAsync())
            return;

        // Canlı ortamda Program.cs ilk şifreyi yapılandırmadan verir; verilmediyse kurulum durur:
        // README'de yazan "1234" ile kimse Admin olamaz.
        if (string.IsNullOrWhiteSpace(initialPassword))
        {
            throw new InvalidOperationException(
                "İlk kurulum: kullanıcı hesaplarının ilk şifresi verilmedi. Canlı ortamda Seed__InitialPassword " +
                "ortam değişkenini en az 8 karakterlik bir değerle ayarlayın (ilk girişte değiştirilmesi zorunludur).");
        }

        SystemUser User(string userName, string fullName, string role, string label) => new()
        {
            UserName = userName,
            FullName = fullName,
            RoleCode = role,
            RoleLabel = label,
            PasswordHash = UserAuthService.HashPassword(userName, initialPassword),
            IsActive = true,
            MustChangePassword = true
        };

        if (!demoUsers)
        {
            // Tek hesap, tek şifre: ilk şifreyi bilen tek kişi kurulumu yapan yöneticidir.
            db.SystemUsers.Add(User(BootstrapAdminUserName, "Sistem Yöneticisi", AppRoles.Admin, "Sistem Yöneticisi"));
            await db.SaveChangesAsync();
            return;
        }

        db.SystemUsers.AddRange(
            User("selin.dogan", "Selin Doğan", AppRoles.Admin, "Fabrika Müdürü / Admin"),
            User("zeynep.koc", "Zeynep Koç", AppRoles.Engineer, "Vardiya Mühendisi"),
            User("mehmet.kaya", "Mehmet Kaya", AppRoles.Worker, "Hat Operatörü"),
            User("ali.yilmaz", "Ali Yılmaz", AppRoles.Worker, "Düz İşçi / Saha Personeli"));

        await db.SaveChangesAsync();
    }

    private static async Task SeedThresholdsAsync(AppDbContext db)
    {
        if (await db.ThresholdRules.AnyAsync())
            return;

        db.ThresholdRules.AddRange(EnterpriseGovernanceService.DefaultThresholdRules());
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Portal modülleri için örnek veriler. Eskiden PortalController'ın constructor'ında
    /// duruyordu ve HER istekte 12 ayrı "veri var mı?" sorgusu çalıştırıyordu; artık
    /// yalnızca uygulama açılışında bir kez çalışır.
    /// </summary>
    /// <summary>
    /// Gerçekçi demo: 3 hat × 3 vardiya × son 30 gün kapanış ve aynı dönemin duruş / fire kayıtları.
    /// Sabit tohumlu rastgele sayı üretici kullanılır; her kurulumda aynı veri oluşur (ekran görüntüleri tekrarlanabilir).
    /// Kaynak hattı (HAT-03) bilerek daha zayıf: dashboard'daki hedef altı uyarısı ve simülatör anlamlı görünsün.
    /// <paramref name="now"/> fabrika saatidir; kayıtlara UTC olarak yazılır. Duruş / fire kayıtları kendi vardiyasının
    /// kapanışına bağlanır (gerçek kapanıştaki gibi). Kapanıştaki toplam duruş, kayıtlı büyük arızalardan fazladır:
    /// kısa mikro duruşlar ayrı kayıt olarak açılmaz.
    /// </summary>
    internal static async Task SeedDemoOperationsAsync(AppDbContext db, DateTime now, int days = 30)
    {
        var bulk = days > 30; // büyük veri ölçümü (Seed:DemoDays): günde onlarca kayıt, iş emirleri, denetim izi
        if (await db.ShiftClosures.AnyAsync())
            return;

        var rnd = new Random(2026);
        var lines = new (string Code, int UnitsPerHour, double Speed, int DowntimeBase)[]
        {
            ("HAT-01", 60, 0.95, 18),
            ("HAT-02", 60, 0.93, 25),
            ("HAT-03", 45, 0.86, 42)
        };
        var engineers = new[] { "Zeynep Koç (MH-202)", "Selin Doğan (SF-301)" };
        var nowUtc = FactoryTime.ToUtc(now);
        var closuresByWindow = new Dictionary<(string Line, DateOnly Date, int No), ShiftClosureRecord>();

        for (var dayOffset = days; dayOffset >= 1; dayOffset--)
        {
            var day = DateOnly.FromDateTime(now.Date.AddDays(-dayOffset));
            foreach (var line in lines)
            {
                foreach (var shiftNo in ShiftCalendar.ShiftNumbers)
                {
                    var window = ShiftCalendar.Of(day, shiftNo);
                    var closedAt = window.EndUtc.AddMinutes(-5); // vardiya bitmeden hemen önce kapatılır
                    if (closedAt > nowUtc)
                        continue;

                    const int breakMinutes = 30, plannedMinutes = ShiftClosureService.ShiftMinutes - breakMinutes;
                    var planned = line.UnitsPerHour * plannedMinutes / 60;
                    // Çoğu vardiyada kısa duruşlar; ara sıra uzun bir arıza.
                    var downtime = Math.Clamp(line.DowntimeBase + rnd.Next(-12, 18) + (rnd.NextDouble() < 0.08 ? rnd.Next(60, 140) : 0), 0, 300);
                    var capacity = planned * (plannedMinutes - downtime) / (double)plannedMinutes;
                    var produced = (int)Math.Round(capacity * Math.Clamp(line.Speed + (rnd.NextDouble() - 0.5) * 0.08, 0.7, 1.0));
                    var scrap = (int)Math.Round(produced * (0.005 + rnd.NextDouble() * (line.Code == "HAT-03" ? 0.035 : 0.015)));

                    var closure = new ShiftClosureRecord
                    {
                        ShiftCode = window.Code,
                        ShiftName = window.Name,
                        ShiftDate = window.Date,
                        ShiftNo = window.ShiftNo,
                        LineCode = line.Code,
                        ClosedAt = closedAt,
                        ClosedBy = engineers[rnd.Next(engineers.Length)],
                        PlannedUnits = planned,
                        ProducedUnits = produced,
                        ScrapUnits = scrap,
                        DowntimeMinutes = downtime,
                        BreakMinutes = breakMinutes,
                        OeeScore = OeeCalculator.Calculate(plannedMinutes, downtime, planned, produced, scrap).Oee,
                        IsLocked = true,
                        Notes = "Vardiya kapanışı onaylandı ve kilitlendi."
                    };
                    if (bulk)
                        closure.WorkOrderNo = BulkWorkOrderNo(line.Code, window.Date);
                    db.ShiftClosures.Add(closure);
                    closuresByWindow[(line.Code, window.Date, window.ShiftNo)] = closure;
                }
            }
        }

        // Duruş nedenleri gerçekçi bir Pareto dağılımıyla (ilk iki neden kaybın çoğunu oluşturur).
        var downtimeReasons = new (string Title, int Weight, int Min, int Max)[]
        {
            ("Rulman arızası", 30, 25, 90),
            ("Malzeme bekleme", 24, 10, 45),
            ("Kalıp değişimi uzaması", 16, 15, 40),
            ("Sensör hatası", 12, 5, 25),
            ("Operatör eksikliği", 10, 20, 60),
            ("Planlı bakım taşması", 8, 15, 35)
        };
        var scrapReasons = new[] { "Ölçü sapması", "Kaynak dikiş hatası", "Yüzey çiziği", "Eksik montaj" };
        var owners = new[] { "Mehmet Kaya", "Onur Kılıç", "Zeynep Koç", "Ali Yılmaz" };

        var counter = 100;
        for (var dayOffset = days; dayOffset >= 0; dayOffset--)
        {
            var day = now.Date.AddDays(-dayOffset);
            var events = bulk ? rnd.Next(22, 40) : rnd.Next(1, 3);
            for (var e = 0; e < events; e++)
            {
                var createdAt = FactoryTime.ToUtc(day.AddHours(rnd.Next(6, 23)).AddMinutes(rnd.Next(0, 60)));
                if (createdAt > nowUtc)
                    continue;

                var isScrap = rnd.NextDouble() < 0.3;
                var line = lines[rnd.Next(lines.Length)].Code;
                string title; int impact;
                if (isScrap)
                {
                    title = scrapReasons[rnd.Next(scrapReasons.Length)];
                    impact = rnd.Next(3, 25);
                }
                else
                {
                    var pick = rnd.Next(downtimeReasons.Sum(r => r.Weight));
                    var reason = downtimeReasons.First(r => (pick -= r.Weight) < 0);
                    title = reason.Title;
                    impact = rnd.Next(reason.Min, reason.Max);
                }

                counter++;
                var shift = ShiftCalendar.Containing(createdAt);
                closuresByWindow.TryGetValue((line, shift.Date, shift.ShiftNo), out var ownerClosure);
                db.OperationTaskRecords.Add(new OperationTaskRecord
                {
                    ShiftClosure = ownerClosure,
                    Code = $"{(isScrap ? "FIR" : "DUR")}-{counter}",
                    Category = isScrap ? OperationRecordService.CategoryScrap : OperationRecordService.CategoryDowntime,
                    Title = title,
                    LineCode = line,
                    ImpactMinutesOrQty = impact,
                    Owner = owners[rnd.Next(owners.Length)],
                    Status = dayOffset > 5 ? OperationRecordService.Closed : (rnd.NextDouble() < 0.5 ? OperationRecordService.Open : OperationRecordService.InReview),
                    CreatedAt = createdAt
                });
            }
        }

        // ERP'den gelmiş gibi açık iş emirleri: yeni kapanışlar bunlara sayılır (ERP entegrasyonu ekranı boş kalmasın).
        var today = DateOnly.FromDateTime(now);
        db.WorkOrders.AddRange(
            new WorkOrder { OrderNo = "WO-2026-1001", ProductCode = "PRD-A100", ProductName = "Ön panel braketi", LineCode = "HAT-01", IdealCycleSeconds = 60,
                Quantity = 2400, DueDate = today.AddDays(3), Revision = 1, ReceivedAt = nowUtc, UpdatedAt = nowUtc },
            new WorkOrder { OrderNo = "WO-2026-1002", ProductCode = "PRD-B220", ProductName = "Montaj kelepçesi", LineCode = "HAT-02", IdealCycleSeconds = 60,
                Quantity = 1800, DueDate = today.AddDays(2), Revision = 1, ReceivedAt = nowUtc, UpdatedAt = nowUtc },
            new WorkOrder { OrderNo = "WO-2026-1003", ProductCode = "PRD-C310", ProductName = "Sensör gövdesi", LineCode = "HAT-03", IdealCycleSeconds = 80,
                Quantity = 1200, DueDate = today.AddDays(4), Revision = 1, ReceivedAt = nowUtc, UpdatedAt = nowUtc });

        await db.SaveChangesAsync();

        if (bulk)
            await SeedBulkHistoryAsync(db, rnd, now, days, lines.Select(l => (l.Code, l.UnitsPerHour)).ToArray());
    }

    private static string BulkWorkOrderNo(string line, DateOnly day) => $"WO-{day:yyyyMMdd}-{line[^2..]}";

    /// <summary>
    /// Büyük veri ölçümü için geçmiş: her hat ve gün için bir iş emri ve zaman sırasıyla denetim izi
    /// (girişler, kapanış, duruş kaydı, ERP teyidi). Yalnızca Seed:DemoDays 30'dan büyükse çalışır.
    /// </summary>
    private static async Task SeedBulkHistoryAsync(AppDbContext db, Random rnd, DateTime now, int days,
        (string Code, int UnitsPerHour)[] lines)
    {
        db.ChangeTracker.Clear();
        var users = new[] { ("Zeynep Koç (MH-202)", "Vardiya Mühendisi"), ("Selin Doğan (SF-301)", "Vardiya Mühendisi"),
            ("Mehmet Kaya (OP-101)", "Operatör"), ("Ali Yılmaz (OP-104)", "Operatör"), ("admin", "Yönetici") };
        for (var dayOffset = days; dayOffset >= 1; dayOffset--)
        {
            var day = DateOnly.FromDateTime(now.Date.AddDays(-dayOffset));
            var dayStart = FactoryTime.ToUtc(day.ToDateTime(TimeOnly.MinValue));
            foreach (var line in lines)
                db.WorkOrders.Add(new WorkOrder
                {
                    OrderNo = BulkWorkOrderNo(line.Code, day), ProductCode = $"PRD-{line.Code[^1]}{rnd.Next(100, 400)}",
                    ProductName = "Seri üretim parçası", LineCode = line.Code, Quantity = line.UnitsPerHour * 24,
                    DueDate = day.AddDays(2), Revision = 1, ReceivedAt = dayStart.AddDays(-2), UpdatedAt = dayStart.AddDays(-2),
                    Status = rnd.NextDouble() < 0.02 ? WorkOrderStatus.Cancelled : WorkOrderStatus.Released
                });

            // Gün içinde zaman sırasıyla 400 olay: zincir Id sırasına göre kurulur.
            var second = 0;
            for (var i = 0; i < 400; i++)
            {
                second = Math.Min(second + rnd.Next(1, 400), 86399);
                var (user, role) = users[rnd.Next(users.Length)];
                var line = lines[rnd.Next(lines.Length)].Code;
                var (module, action, detail) = rnd.Next(10) switch
                {
                    < 5 => ("Kimlik", "Giriş", "Başarılı giriş."),
                    < 7 => ("Duruş / Fire", "Kayıt Eklendi", $"{line} kaydı eklendi."),
                    < 8 => ("Duruş / Fire", "Kayıt Güncellendi", $"{line} kaydının durumu güncellendi."),
                    < 9 => ("Vardiya Kapanışı", "Vardiya Kapatıldı", $"{line} vardiyası kapatıldı ve kilitlendi."),
                    _ => ("ERP", "Teyit Gönderildi", $"{line} üretim teyidi kuyruğa alındı.")
                };
                db.AuditLogs.Add(new AuditLogRecord
                {
                    CreatedAt = dayStart.AddSeconds(second), UserName = user, Role = role,
                    Module = module, Action = action, Detail = detail
                });
            }
            if (dayOffset % 30 == 0 || dayOffset == 1)
            {
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task SeedPortalDemoDataAsync(AppDbContext db)
    {
        var today = FactoryTime.Today;
        if (!db.AttendanceRecords.Any())
        {
            db.AttendanceRecords.AddRange(
                new AttendanceRecord { EmployeeName = "Selin Doğan", Code = "SF-301", Branch = "Merkez Fabrika", WorkDate = today, ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = new TimeOnly(7, 54), CheckOut = new TimeOnly(16, 5), Status = "Zamanında" },
                new AttendanceRecord { EmployeeName = "Onur Kılıç", Code = "OP-104", Branch = "Merkez Fabrika", WorkDate = today, ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = new TimeOnly(8, 14), CheckOut = null, Status = "Geç Kalma" },
                new AttendanceRecord { EmployeeName = "Zeynep Koç", Code = "MH-202", Branch = "Montaj Tesisi", WorkDate = today, ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = new TimeOnly(7, 58), CheckOut = new TimeOnly(15, 20), Status = "Erken Çıkış" },
                new AttendanceRecord { EmployeeName = "Burak Şahin", Code = "OP-109", Branch = "Merkez Fabrika", WorkDate = today, ShiftName = "2. Vardiya (16:00-00:00)", CheckIn = new TimeOnly(15, 55), CheckOut = new TimeOnly(0, 2), Status = "Zamanında" }
            );
        }

        if (!db.BranchLocations.Any())
        {
            db.BranchLocations.AddRange(
                new BranchLocation { Code = "SUB-01", Name = "Merkez Fabrika", City = "Adana", Manager = "Selin Doğan", LineCount = 4, IsActive = true },
                new BranchLocation { Code = "SUB-02", Name = "Montaj Tesisi", City = "Adana", Manager = "Zeynep Koç", LineCount = 3, IsActive = true },
                new BranchLocation { Code = "SUB-03", Name = "Lojistik & Sevkiyat Merkezi", City = "Mersin", Manager = "Burak Şahin", LineCount = 2, IsActive = true }
            );
        }

        if (!db.EmployeeRecords.Any())
        {
            db.EmployeeRecords.AddRange(
                new EmployeeRecord { Code = "OP-101", FullName = "Mehmet Kaya", Role = "Operatör", TeamName = "A Ekibi", Branch = "Merkez Fabrika", ShiftName = "1. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "MH-202", FullName = "Zeynep Koç", Role = "Vardiya Mühendisi", TeamName = "A Ekibi", Branch = "Montaj Tesisi", ShiftName = "1. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "OP-104", FullName = "Onur Kılıç", Role = "Operatör", TeamName = "B Ekibi", Branch = "Merkez Fabrika", ShiftName = "2. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "SF-301", FullName = "Selin Doğan", Role = "Üretim Şefi", TeamName = "Vardiya Liderleri", Branch = "Merkez Fabrika", ShiftName = "Genel", IsActive = true },
                AliYilmazEmployee()
            );
        }

        if (!db.ShiftTeams.Any())
        {
            db.ShiftTeams.AddRange(
                new ShiftTeam { Code = "EKP-A", Name = "A Ekibi (Gündüz Montaj)", Leader = "Zeynep Koç", LineAssigned = "HAT-01", MemberCount = 14, IsActive = true },
                new ShiftTeam { Code = "EKP-B", Name = "B Ekibi (Akşam Kaynak)", Leader = "Onur Kılıç", LineAssigned = "HAT-02", MemberCount = 12, IsActive = true },
                new ShiftTeam { Code = "EKP-L", Name = "Vardiya Liderleri & Bakım", Leader = "Selin Doğan", LineAssigned = "Tüm Hatlar", MemberCount = 6, IsActive = true }
            );
        }

        if (!db.WorkSchedulePlans.Any())
        {
            db.WorkSchedulePlans.AddRange(
                new WorkSchedulePlan { Code = "V-01", Name = "1. Vardiya (Gündüz)", StartTime = new TimeOnly(8, 0), EndTime = new TimeOnly(16, 0), BreakMinutes = 45, OvertimeMultiplier = 1.5m, IsActive = true },
                new WorkSchedulePlan { Code = "V-02", Name = "2. Vardiya (Akşam)", StartTime = new TimeOnly(16, 0), EndTime = new TimeOnly(0, 0), BreakMinutes = 45, OvertimeMultiplier = 1.5m, IsActive = true },
                new WorkSchedulePlan { Code = "V-03", Name = "3. Vardiya (Gece)", StartTime = new TimeOnly(0, 0), EndTime = new TimeOnly(8, 0), BreakMinutes = 30, OvertimeMultiplier = 1.75m, IsActive = true }
            );
        }

        if (!db.OvertimePolicies.Any())
        {
            db.OvertimePolicies.AddRange(
                new OvertimePolicy { Code = "KRL-01", Title = "Hafta İçi Fazla Mesai", Multiplier = 1.50m, MaxDailyHours = 3, BreakPolicy = "Her 4 saatte 15 dk mola", IsActive = true },
                new OvertimePolicy { Code = "KRL-02", Title = "Gece Vardiyası Ek Primi", Multiplier = 1.75m, MaxDailyHours = 2, BreakPolicy = "30 dk yemek + 15 dk çay molası", IsActive = true },
                new OvertimePolicy { Code = "KRL-03", Title = "Resmi Tatil / Pazar Mesaisi", Multiplier = 2.00m, MaxDailyHours = 8, BreakPolicy = "45 dk yemek + 2x15 dk mola", IsActive = true }
            );
        }

        if (!db.LeaveRequestRecords.Any())
        {
            db.LeaveRequestRecords.AddRange(
                new LeaveRequestRecord { Code = "OP-104", EmployeeName = "Onur Kılıç", LeaveType = "Yıllık İzin", StartDate = new DateOnly(2026, 12, 2), EndDate = new DateOnly(2026, 12, 4), Days = 3, Reason = "Şehir dışı planlı izin", Status = "Bekliyor" },
                new LeaveRequestRecord { Code = "OP-101", EmployeeName = "Mehmet Kaya", LeaveType = "Mazeret İzni", StartDate = new DateOnly(2026, 11, 20), EndDate = new DateOnly(2026, 11, 20), Days = 1, Reason = "Resmi işlem", Status = "Onaylandı" },
                new LeaveRequestRecord { Code = "MH-202", EmployeeName = "Zeynep Koç", LeaveType = "Rapor / Sağlık", StartDate = new DateOnly(2026, 11, 15), EndDate = new DateOnly(2026, 11, 16), Days = 2, Reason = "Doktor raporu", Status = "Onaylandı" }
            );
        }

        if (!db.OperationTaskRecords.Any())
        {
            db.OperationTaskRecords.AddRange(
                new OperationTaskRecord { Code = "GRV-01", Category = "Görev", Title = "2. vardiyada rulman sıcaklığını 65 C altında izle", LineCode = "HAT-01", ImpactMinutesOrQty = 15, Owner = "Selin Doğan", Status = "Açık" },
                new OperationTaskRecord { Code = "GRV-02", Category = "Görev", Title = "Sensör kalibrasyon kontrolü yap", LineCode = "HAT-02", ImpactMinutesOrQty = 20, Owner = "Zeynep Koç", Status = "Kapandı" },
                new OperationTaskRecord { Code = "DUR-01", Category = "Duruş", Title = "Rulman sıkışması ve hat duruşu", LineCode = "HAT-01", ImpactMinutesOrQty = 30, Owner = "Mehmet Kaya", Status = "Kapandı" },
                new OperationTaskRecord { Code = "FIR-02", Category = "Fire", Title = "Ölçü sapması nedeniyle hurda adet", LineCode = "HAT-01", ImpactMinutesOrQty = 12, Owner = "Zeynep Koç", Status = "İnceleniyor" }
            );
        }

        if (!db.MasterDataCodes.Any())
        {
            db.MasterDataCodes.AddRange(
                new MasterDataCode { Code = "HAT-01", Type = "Üretim Hattı", Description = "Montaj Hattı 1 (Standart Gövde)", IsActive = true },
                new MasterDataCode { Code = "URN-101", Type = "Ürün Kodu", Description = "Standart Gövde A1", IsActive = true },
                new MasterDataCode { Code = "DUR-01", Type = "Duruş Nedeni", Description = "Mekanik / Rulman Arızası", IsActive = true },
                new MasterDataCode { Code = "FIR-01", Type = "Fire Nedeni", Description = "Ölçü / Tolerans Sapması", IsActive = true }
            );
        }

        if (!db.SupportTicketRecords.Any())
        {
            db.SupportTicketRecords.AddRange(
                new SupportTicketRecord { TicketNo = "SUP-101", Subject = "Vardiya kapanışında fire adedi doğrulaması", Module = "Vardiya Yönetimi", Requester = "Mehmet Kaya", Priority = "Orta", Status = "Yanıtlandı" },
                new SupportTicketRecord { TicketNo = "SUP-102", Subject = "CSV raporunda tarih formatı kontrolü", Module = "Raporlar", Requester = "Zeynep Koç", Priority = "Düşük", Status = "Açık" }
            );
        }

        await db.SaveChangesAsync();
    }
}
