using System.Globalization;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Enterprise;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Servis işlemlerinin sonucu: ekranda yeşil ya da kırmızı mesaj olarak gösterilir.</summary>
public sealed record EnterpriseResult(bool Success, string Message)
{
    public static EnterpriseResult Ok(string message) => new(true, message);
    public static EnterpriseResult Fail(string message) => new(false, message);
}

/// <summary>Kaydedilecek eşik ve birim maliyet değerleri.</summary>
public sealed record EnterpriseSettings(
    decimal MinimumOeeTarget,
    int MaxScrapThreshold,
    int MaxDowntimeThresholdMinutes,
    decimal HourlyDowntimeCostTry,
    decimal UnitScrapCostTry);

/// <summary>
/// Kurumsal Kontrol Merkezi: maliyet analizi, kök neden aksiyonları (CAPA), vardiya devir teslim,
/// eşik ayarları ve veritabanı yedeği. Tüm veriler veritabanında tutulur ve her değişiklik
/// denetim izine (AuditLogs) yazılır.
/// </summary>
public sealed class EnterpriseGovernanceService
{
    public static readonly string[] RootCauses = { "Duruş", "Fire", "Ekipman / Bakım", "Hammadde / Kalite" };

    public const string StatusOpen = "Açık";
    public const string StatusClosed = "Kapalı";

    /// <summary>Maliyet analizi son kaç günün vardiya kapanışlarını kapsar.</summary>
    public const int CostPeriodDays = 30;

    public const string MetricMinOee = "MinOeePercent";
    private const string MetricMaxScrap = "MaxScrapUnits";
    private const string MetricMaxDowntime = "MaxDowntimeMinutes";
    private const string AuditModule = "Kurumsal Kontrol Merkezi";

    private static readonly EnterpriseSettings DefaultSettings = new(82m, 10, 25, 4500m, 185m);
    private static readonly CultureInfo Tr = new("tr-TR");

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<EnterpriseGovernanceService> _logger;
    private readonly IConfiguration _configuration;

    private readonly TimeProvider _clock;

    public EnterpriseGovernanceService(AppDbContext db, AuditTrail audit, IWebHostEnvironment env,
        ILogger<EnterpriseGovernanceService> logger, IConfiguration configuration, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _env = env;
        _logger = logger;
        _configuration = configuration;
        _clock = clock ?? TimeProvider.System;
    }

    // ==================================================================================
    // Ekran modeli
    // ==================================================================================

    public async Task<EnterpriseControlViewModel> BuildControlViewModelAsync(string currentActor)
    {
        var settings = await LoadSettingsAsync();
        var since = _clock.FactoryToday().AddDays(-CostPeriodDays);

        var closures = await _db.ShiftClosures
            .AsNoTracking()
            .Where(c => c.IsLocked && c.ShiftDate >= since)
            .ToListAsync();

        // --- Hat bazlı maliyet: gerçek vardiya kapanışlarındaki duruş ve fire toplamlarından ---
        var lineCosts = closures
            .GroupBy(c => c.LineCode)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var downtime = g.Sum(c => c.DowntimeMinutes);
                var scrap = g.Sum(c => c.ScrapUnits);
                var downtimeCost = Math.Round(downtime * settings.HourlyDowntimeCostTry / 60m, 2);
                var scrapCost = Math.Round(scrap * settings.UnitScrapCostTry, 2);
                return new LineCostBreakdownItem
                {
                    LineCode = g.Key,
                    DowntimeMinutes = downtime,
                    ScrapUnits = scrap,
                    DowntimeCostTry = downtimeCost,
                    ScrapCostTry = scrapCost,
                    TotalCostTry = downtimeCost + scrapCost
                };
            })
            .ToArray();

        // --- Eşik uyarıları: her vardiya kapanışı eşiklerle karşılaştırılır ---
        var alerts = new List<string>();
        foreach (var g in closures.GroupBy(c => c.LineCode).OrderBy(g => g.Key))
        {
            var lowOee = g.Count(c => (decimal)c.OeeScore < settings.MinimumOeeTarget);
            var highScrap = g.Count(c => c.ScrapUnits > settings.MaxScrapThreshold);
            var highDowntime = g.Count(c => c.DowntimeMinutes > settings.MaxDowntimeThresholdMinutes);

            var parts = new List<string>();
            if (lowOee > 0) parts.Add($"{lowOee} vardiyada OEE hedefin (%{settings.MinimumOeeTarget.ToString("0.#", Tr)}) altında");
            if (highScrap > 0) parts.Add($"{highScrap} vardiyada fire eşiği ({settings.MaxScrapThreshold} adet) aşıldı");
            if (highDowntime > 0) parts.Add($"{highDowntime} vardiyada duruş eşiği ({settings.MaxDowntimeThresholdMinutes} dk) aşıldı");

            if (parts.Count > 0)
                alerts.Add($"{g.Key}: {string.Join(", ", parts)}.");
        }

        // --- Aksiyonlar ---
        var openActions = await _db.ActionItems
            .AsNoTracking()
            .Where(a => a.Status != StatusClosed)
            .ToListAsync();

        var overdueCount = openActions.Count(a => a.DueDate.Date < _clock.FactoryNow().Date);
        if (overdueCount > 0)
            alerts.Add($"{overdueCount} aksiyonun termin tarihi geçti.");

        var actions = await _db.ActionItems
            .AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Take(50)
            .ToArrayAsync();

        // --- Devir teslim ---
        var handovers = await _db.ShiftHandovers
            .AsNoTracking()
            .OrderByDescending(h => h.Id)
            .Take(20)
            .ToArrayAsync();

        var pendingHandovers = await _db.ShiftHandovers.CountAsync(h => !h.IsAcknowledged);

        return new EnterpriseControlViewModel
        {
            MinimumOeeTarget = settings.MinimumOeeTarget,
            MaxScrapThreshold = settings.MaxScrapThreshold,
            MaxDowntimeThresholdMinutes = settings.MaxDowntimeThresholdMinutes,
            HourlyDowntimeCostTry = settings.HourlyDowntimeCostTry,
            UnitScrapCostTry = settings.UnitScrapCostTry,
            DowntimeLossTry = lineCosts.Sum(l => l.DowntimeCostTry),
            ScrapLossTry = lineCosts.Sum(l => l.ScrapCostTry),
            TotalEstimatedLossTry = lineCosts.Sum(l => l.TotalCostTry),
            OpenActionCount = openActions.Count,
            OverdueActionCount = overdueCount,
            PendingHandoverCount = pendingHandovers,
            ThresholdAlerts = alerts.ToArray(),
            Actions = actions,
            Handovers = handovers,
            LineCosts = lineCosts,
            CostPeriodDays = CostPeriodDays,
            ClosedShiftCount = closures.Count,
            CurrentActor = currentActor
        };
    }

    // ==================================================================================
    // Kök neden aksiyonları (CAPA)
    // ==================================================================================

    public Task<List<string>> ActiveLineCodesAsync() => ProductionLineCatalog.ActiveCodesAsync(_db);

    public async Task<EnterpriseResult> CreateActionAsync(
        string? lineCode, string? shiftCode, string? rootCause, string? title,
        string? assigneeName, string? assigneeRole, DateTime dueDate, decimal estimatedCostTry,
        AuditActor actor)
    {
        var line = (lineCode ?? string.Empty).Trim().ToUpperInvariant();
        var shift = (shiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var cause = (rootCause ?? string.Empty).Trim();
        var cleanTitle = (title ?? string.Empty).Trim();
        var assignee = (assigneeName ?? string.Empty).Trim();

        var knownLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        if (!knownLines.Contains(line))
            return EnterpriseResult.Fail(ProductionLineCatalog.InvalidLineMessage(line, knownLines));
        if (!RootCauses.Contains(cause))
            return EnterpriseResult.Fail("Geçersiz kök neden kategorisi.");
        if (shift.Length is 0 or > 30)
            return EnterpriseResult.Fail("Vardiya kodu boş olamaz ve en fazla 30 karakter olabilir.");
        if (cleanTitle.Length is < 5 or > 200)
            return EnterpriseResult.Fail("Aksiyon başlığı 5-200 karakter arasında olmalı.");
        if (assignee.Length is 0 or > 100)
            return EnterpriseResult.Fail("Sorumlu kişi boş olamaz ve en fazla 100 karakter olabilir.");
        if (dueDate.Date < _clock.FactoryNow().Date)
            return EnterpriseResult.Fail("Termin tarihi geçmiş bir tarih olamaz.");
        if (estimatedCostTry is < 0m or > 10_000_000m)
            return EnterpriseResult.Fail("Tahmini maliyet 0 ile 10.000.000 TL arasında olmalı.");

        // Kod: AKS-101, AKS-102 ... (mevcut kayıtlarla aynı düzen)
        var maxId = await _db.ActionItems.MaxAsync(a => (int?)a.Id) ?? 0;

        var item = new ActionItemRecord
        {
            Code = $"AKS-{maxId + 101}",
            LineCode = line,
            ShiftCode = shift,
            RootCauseCategory = cause,
            Title = cleanTitle,
            AssigneeName = assignee,
            AssigneeRole = string.IsNullOrWhiteSpace(assigneeRole) ? "-" : assigneeRole.Trim(),
            DueDate = dueDate.Date,
            Status = StatusOpen,
            EstimatedCostTry = Math.Round(estimatedCostTry, 2),
            CreatedAt = _clock.UtcNowDateTime(),
            CreatedBy = actor.DisplayName
        };

        _db.ActionItems.Add(item);
        AddAudit(actor, "Aksiyon Oluşturuldu",
            $"{item.Code} ({line}, {cause}) - {cleanTitle} | Sorumlu: {assignee} | Termin: {item.DueDate:dd.MM.yyyy}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{item.Code} aksiyonu oluşturuldu ve {assignee} sorumlu olarak atandı.");
    }

    public async Task<EnterpriseResult> CloseActionAsync(int id, AuditActor actor)
    {
        var item = await _db.ActionItems.FindAsync(id);
        if (item is null)
            return EnterpriseResult.Fail($"#{id} numaralı aksiyon bulunamadı.");
        if (item.Status == StatusClosed)
            return EnterpriseResult.Fail($"{item.Code} zaten kapalı.");

        item.Status = StatusClosed;
        item.ClosedAt = _clock.UtcNowDateTime();
        item.ClosedBy = actor.DisplayName;

        var late = FactoryTime.ToLocal(item.ClosedAt.Value).Date > item.DueDate.Date ? " (termin sonrası kapatıldı)" : string.Empty;
        AddAudit(actor, "Aksiyon Kapatıldı", $"{item.Code} - {item.Title}{late}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{item.Code} aksiyonu kapatıldı.");
    }

    // ==================================================================================
    // Vardiya devir teslim
    // ==================================================================================

    public async Task<EnterpriseResult> CreateHandoverAsync(
        string? outgoingShiftCode, string? incomingShiftCode, string? lineCode,
        string? openIssuesSummary, string? stockAndSafetyNotes, AuditActor actor)
    {
        var outgoing = (outgoingShiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var incoming = (incomingShiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var line = (lineCode ?? string.Empty).Trim().ToUpperInvariant();
        var issues = (openIssuesSummary ?? string.Empty).Trim();
        var safety = (stockAndSafetyNotes ?? string.Empty).Trim();

        var knownLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        if (!knownLines.Contains(line))
            return EnterpriseResult.Fail(ProductionLineCatalog.InvalidLineMessage(line, knownLines));
        if (outgoing.Length is 0 or > 30 || incoming.Length is 0 or > 30)
            return EnterpriseResult.Fail("Devreden ve devralan vardiya kodları boş olamaz (en fazla 30 karakter).");
        if (outgoing == incoming)
            return EnterpriseResult.Fail("Devreden ve devralan vardiya aynı olamaz.");
        if (issues.Length == 0 || safety.Length == 0)
            return EnterpriseResult.Fail("Açık konular ve stok / İSG notları boş bırakılamaz.");
        if (issues.Length > 1000 || safety.Length > 1000)
            return EnterpriseResult.Fail("Notlar en fazla 1000 karakter olabilir.");

        var record = new ShiftHandoverRecord
        {
            OutgoingShiftCode = outgoing,
            IncomingShiftCode = incoming,
            LineCode = line,
            // Devreden kişi formdan yazılmaz, oturumdaki kullanıcıdır: başkası adına kayıt açılamaz.
            HandoverBy = actor.DisplayName,
            AcknowledgedBy = string.Empty,
            IsAcknowledged = false,
            OpenIssuesSummary = issues,
            StockAndSafetyNotes = safety,
            CreatedAt = _clock.UtcNowDateTime()
        };

        _db.ShiftHandovers.Add(record);
        AddAudit(actor, "Devir Teslim Açıldı", $"{line}: {outgoing} → {incoming}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{line} için {outgoing} → {incoming} devir teslim kaydı açıldı, devralan onayı bekleniyor.");
    }

    public async Task<EnterpriseResult> AcknowledgeHandoverAsync(int id, AuditActor actor)
    {
        var record = await _db.ShiftHandovers.FindAsync(id);
        if (record is null)
            return EnterpriseResult.Fail($"#{id} numaralı devir teslim kaydı bulunamadı.");
        if (record.IsAcknowledged)
            return EnterpriseResult.Fail("Bu devir teslim zaten onaylanmış.");

        // Dört göz ilkesi: devreden kişi kendi devrini onaylayamaz.
        if (string.Equals(record.HandoverBy, actor.DisplayName, StringComparison.OrdinalIgnoreCase))
            return EnterpriseResult.Fail("Devir teslimi açan kişi aynı kaydı onaylayamaz; devralan vardiyadan biri onaylamalı.");

        record.IsAcknowledged = true;
        record.AcknowledgedBy = actor.DisplayName;
        record.AcknowledgedAt = _clock.UtcNowDateTime();

        AddAudit(actor, "Devir Teslim Onaylandı",
            $"#{record.Id} {record.LineCode}: {record.OutgoingShiftCode} → {record.IncomingShiftCode} | Devreden: {record.HandoverBy}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"Devir teslim #{record.Id} onaylandı.");
    }

    // ==================================================================================
    // Eşikler ve birim maliyetler
    // ==================================================================================

    public async Task<EnterpriseResult> UpdateSettingsAsync(EnterpriseSettings s, AuditActor actor)
    {
        if (s.MinimumOeeTarget is < 0m or > 100m)
            return EnterpriseResult.Fail("Minimum OEE hedefi 0 ile 100 arasında olmalı.");
        if (s.MaxScrapThreshold is < 0 or > 100_000)
            return EnterpriseResult.Fail("Fire eşiği 0 ile 100.000 adet arasında olmalı.");
        if (s.MaxDowntimeThresholdMinutes is < 0 or > 1440)
            return EnterpriseResult.Fail("Duruş eşiği 0 ile 1440 dakika (24 saat) arasında olmalı.");
        if (s.HourlyDowntimeCostTry is < 0m or > 1_000_000m || s.UnitScrapCostTry is < 0m or > 1_000_000m)
            return EnterpriseResult.Fail("Birim maliyetler 0 ile 1.000.000 TL arasında olmalı.");

        var before = await LoadSettingsAsync();
        var rules = await _db.ThresholdRules.ToListAsync();

        // Her metrik ayrı satırda; birim maliyetler tüm satırlarda aynı tutulur.
        Upsert(rules, MetricMinOee, s.MinimumOeeTarget, s);
        Upsert(rules, MetricMaxScrap, s.MaxScrapThreshold, s);
        Upsert(rules, MetricMaxDowntime, s.MaxDowntimeThresholdMinutes, s);

        AddAudit(actor, "Eşik ve Maliyetler Güncellendi",
            $"OEE: %{before.MinimumOeeTarget} → %{s.MinimumOeeTarget} | Fire: {before.MaxScrapThreshold} → {s.MaxScrapThreshold} | " +
            $"Duruş: {before.MaxDowntimeThresholdMinutes} → {s.MaxDowntimeThresholdMinutes} dk | " +
            $"Saatlik duruş: {before.HourlyDowntimeCostTry} → {s.HourlyDowntimeCostTry} TL | Fire birim: {before.UnitScrapCostTry} → {s.UnitScrapCostTry} TL");

        await _db.SaveChangesAsync();
        return EnterpriseResult.Ok("Eşik değerleri ve birim maliyetler kaydedildi.");
    }

    private void Upsert(List<ThresholdRuleRecord> rules, string metric, decimal value, EnterpriseSettings s)
    {
        var rule = rules.FirstOrDefault(r => r.MetricName == metric);
        if (rule is null)
        {
            rule = new ThresholdRuleRecord { MetricName = metric, IsActive = true };
            _db.ThresholdRules.Add(rule);
        }

        rule.ThresholdValue = value;
        rule.HourlyDowntimeCostTry = s.HourlyDowntimeCostTry;
        rule.UnitScrapCostTry = s.UnitScrapCostTry;
        rule.UpdatedAt = _clock.UtcNowDateTime();
    }

    private async Task<EnterpriseSettings> LoadSettingsAsync()
    {
        var rules = await _db.ThresholdRules.AsNoTracking().Where(r => r.IsActive).ToListAsync();
        if (rules.Count == 0)
            return DefaultSettings;

        decimal Value(string metric, decimal fallback) =>
            rules.FirstOrDefault(r => r.MetricName == metric)?.ThresholdValue ?? fallback;

        var costSource = rules.First();
        return new EnterpriseSettings(
            Value(MetricMinOee, DefaultSettings.MinimumOeeTarget),
            (int)Value(MetricMaxScrap, DefaultSettings.MaxScrapThreshold),
            (int)Value(MetricMaxDowntime, DefaultSettings.MaxDowntimeThresholdMinutes),
            costSource.HourlyDowntimeCostTry,
            costSource.UnitScrapCostTry);
    }

    // ==================================================================================
    // Yedekleme ve rapor
    // ==================================================================================

    /// <summary>
    /// SQLite'ın "VACUUM INTO" komutuyla tutarlı bir anlık kopya alır. Veritabanı WAL modunda
    /// çalıştığı için son yazılan veriler .db-wal dosyasında durabilir; dosyayı File.Copy ile
    /// kopyalamak bu verileri kaçırırdı. VACUUM INTO ise WAL'daki veriler dahil tam kopya üretir.
    /// </summary>
    public async Task<EnterpriseResult> CreateDatabaseBackupAsync(AuditActor actor)
    {
        try
        {
            // Docker'da kalıcı bir volume'a yönlendirilebilir (Storage:BackupDirectory); varsayılan uygulama klasörü.
            var backupDir = _configuration["Storage:BackupDirectory"] is { Length: > 0 } configured
                ? configured
                : Path.Combine(_env.ContentRootPath, "Backups");
            Directory.CreateDirectory(backupDir);

            var fileName = $"FabrikaVerimlilik_{_clock.FactoryNow():yyyyMMdd_HHmmss}.db";
            var targetPath = Path.Combine(backupDir, fileName);

            // Dosya yolu SQL parametresi olarak gönderilir ({0} => @p0), metne gömülmez.
            await _db.Database.ExecuteSqlRawAsync("VACUUM INTO {0}", targetPath);

            var sizeKb = new FileInfo(targetPath).Length / 1024;
            AddAudit(actor, "Veritabanı Yedeği Alındı", $"{fileName} ({sizeKb} KB)");
            await _db.SaveChangesAsync();

            return EnterpriseResult.Ok($"Veritabanı yedeği alındı: Backups/{fileName} ({sizeKb} KB)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Veritabanı yedeği alınamadı.");
            return EnterpriseResult.Fail("Veritabanı yedeği alınamadı. Ayrıntılar uygulama loglarında.");
        }
    }

    public async Task<string> BuildExecutiveCsvAsync(AuditActor actor)
    {
        var vm = await BuildControlViewModelAsync(actor.DisplayName);
        var sb = new StringBuilder();

        sb.AppendLine($"Dönem;Son {vm.CostPeriodDays} gün ({vm.ClosedShiftCount} vardiya kapanışı)");
        sb.AppendLine($"Saatlik Duruş Maliyeti (TL);{vm.HourlyDowntimeCostTry.ToString("0.00", Tr)}");
        sb.AppendLine($"Fire Birim Maliyeti (TL);{vm.UnitScrapCostTry.ToString("0.00", Tr)}");
        sb.AppendLine();
        sb.AppendLine("Hat;Duruş (dk);Fire (adet);Duruş Kaybı (TL);Fire Kaybı (TL);Toplam Kayıp (TL)");

        foreach (var row in vm.LineCosts)
        {
            sb.AppendLine(string.Join(";",
                CsvText.Cell(row.LineCode),
                row.DowntimeMinutes,
                row.ScrapUnits,
                row.DowntimeCostTry.ToString("0.00", Tr),
                row.ScrapCostTry.ToString("0.00", Tr),
                row.TotalCostTry.ToString("0.00", Tr)));
        }

        sb.AppendLine($"TOPLAM;;;{vm.DowntimeLossTry.ToString("0.00", Tr)};{vm.ScrapLossTry.ToString("0.00", Tr)};{vm.TotalEstimatedLossTry.ToString("0.00", Tr)}");

        // Diğer rapor indirmeleri gibi maliyet raporu da denetim izine yazılır.
        _audit.Add(actor, "Raporlama", "Maliyet Raporu CSV İndirildi",
            $"Son {vm.CostPeriodDays} gün | {vm.LineCosts.Length} hat | Toplam kayıp: {vm.TotalEstimatedLossTry.ToString("0.00", Tr)} TL");
        await _db.SaveChangesAsync();
        return sb.ToString();
    }

    // ==================================================================================
    // Varsayılan veriler
    // ==================================================================================

    /// <summary>İlk kurulumda yazılacak eşik kuralları (DbInitializer kullanır).</summary>
    public static IEnumerable<ThresholdRuleRecord> DefaultThresholdRules()
    {
        var now = FactoryTime.UtcNow;
        ThresholdRuleRecord Rule(string metric, decimal value) => new()
        {
            MetricName = metric,
            ThresholdValue = value,
            HourlyDowntimeCostTry = DefaultSettings.HourlyDowntimeCostTry,
            UnitScrapCostTry = DefaultSettings.UnitScrapCostTry,
            IsActive = true,
            UpdatedAt = now
        };

        yield return Rule(MetricMinOee, DefaultSettings.MinimumOeeTarget);
        yield return Rule(MetricMaxScrap, DefaultSettings.MaxScrapThreshold);
        yield return Rule(MetricMaxDowntime, DefaultSettings.MaxDowntimeThresholdMinutes);
    }

    // ==================================================================================
    // Denetim izi
    // ==================================================================================

    private void AddAudit(AuditActor actor, string action, string detail) =>
        _audit.Add(actor, AuditModule, action, detail);
}
