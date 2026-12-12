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
/// Kurumsal Kontrol Merkezi: ekran modeli, maliyet analizi ve raporu, eşik ayarları. Aksiyonlar
/// <see cref="CorrectiveActionService"/>, devir teslim <see cref="ShiftHandoverService"/>, yedek
/// <see cref="DatabaseBackupService"/> içindedir. Her değişiklik denetim izine (AuditLogs) yazılır.
/// </summary>
public sealed class EnterpriseGovernanceService
{
    /// <summary>Maliyet analizi son kaç günün vardiya kapanışlarını kapsar.</summary>
    public const int CostPeriodDays = 30;

    public const string MetricMinOee = "MinOeePercent";
    private const string MetricMaxScrap = "MaxScrapUnits";
    private const string MetricMaxDowntime = "MaxDowntimeMinutes";
    internal const string AuditModule = "Kurumsal Kontrol Merkezi";

    private static readonly EnterpriseSettings DefaultSettings = new(82m, 10, 25, 4500m, 185m);
    private static readonly CultureInfo Tr = new("tr-TR");

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;

    public EnterpriseGovernanceService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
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
            .Where(a => a.Status != CorrectiveActionService.StatusClosed)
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
            CurrentActor = currentActor,
            ActiveLines = await ProductionLineCatalog.ActiveCodesAsync(_db)
        };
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
    // Rapor
    // ==================================================================================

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
