using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

public sealed record LineReliability(string LineCode, int Failures, long DowntimeMinutes, long PlannedMinutes, long WaitingMinutes = 0)
{
    /// <summary>Ortalama arıza arası süre (dk) = (planlanan süre − bekleme − arıza duruşu) / arıza sayısı; bekleme = malzeme / organizasyon
    /// duruşu (makine çalışmıyor, arıza da yapamaz). Planlı duruş planlanan süreden zaten düşülmüştür. Hesaplanamıyorsa null.</summary>
    public double? Mtbf => Failures > 0 && PlannedMinutes > 0
        ? Math.Max(0, PlannedMinutes - WaitingMinutes - DowntimeMinutes) / (double)Failures : null;

    /// <summary>Ortalama onarım süresi (dk) = arıza duruşu / arıza sayısı.</summary>
    public double? Mttr => Failures > 0 ? DowntimeMinutes / (double)Failures : null;
}

/// <summary>Kayıp dağılımı: bir hattın bir sınıftaki duruş kaydı sayısı ve süresi.</summary>
public sealed record LossRow(string LineCode, string LossClass, int Count, long Minutes);

/// <summary>Bir hattın kontrol kartları ve (varsa) sabitlenmiş aşama I limitleri.</summary>
public sealed record LineSpc(string LineCode, SpcChart? Oee, SpcChart? ScrapRate, SpcLimit? Limit);

public sealed record ScrapRow(string Key, long Produced, long Scrap)
{
    public double Rate => Produced > 0 ? Scrap * 100.0 / Produced : 0;
}

public sealed record AnalyticsReport(
    IReadOnlyList<LineReliability>? Reliability, // vardiya filtresi seçiliyken null: duruş kaydında vardiya yok
    IReadOnlyList<LossRow>? Losses,
    IReadOnlyList<LineSpc> Spc,
    IReadOnlyList<ScrapRow> ScrapByLine,
    IReadOnlyList<ScrapRow> ScrapByProduct);

public static class Analytics
{
    /// <summary>
    /// <paramref name="failures"/> yalnızca arıza sınıfındaki duruşlardır. Planlanan süre = hattın kapanmış
    /// vardiyalarının planlanan üretim süreleri toplamı.
    /// </summary>
    public static List<LineReliability> Reliability(IEnumerable<ShiftClosureRecord> closures,
        IEnumerable<(string LineCode, int Minutes, bool Continued)> failures,
        IEnumerable<(string LineCode, int Minutes)>? waiting = null)
    {
        var idle = (waiting ?? []).GroupBy(d => ProductionLineCatalog.Normalize(d.LineCode))
            .ToDictionary(g => g.Key, g => g.Sum(d => (long)Math.Max(0, d.Minutes)));
        var planned = closures.GroupBy(c => ProductionLineCatalog.Normalize(c.LineCode))
            .ToDictionary(g => g.Key, g => g.Sum(c => (long)c.PlannedMinutes));
        var byLine = failures.GroupBy(d => ProductionLineCatalog.Normalize(d.LineCode))
            .ToDictionary(g => g.Key, g => (Count: g.Count(d => !d.Continued), Minutes: g.Sum(d => (long)Math.Max(0, d.Minutes))));

        return planned.Keys.Union(byLine.Keys).Order(StringComparer.Ordinal)
            .Select(line => new LineReliability(line, byLine.GetValueOrDefault(line).Count,
                byLine.GetValueOrDefault(line).Minutes, planned.GetValueOrDefault(line), idle.GetValueOrDefault(line)))
            .ToList();
    }

    public static List<LossRow> Losses(IEnumerable<(string LineCode, string LossClass, int Minutes, bool Continued)> stops) =>
        stops.GroupBy(s => (Line: ProductionLineCatalog.Normalize(s.LineCode), s.LossClass))
            .Select(g => new LossRow(g.Key.Line, g.Key.LossClass, g.Count(s => !s.Continued), g.Sum(s => (long)Math.Max(0, s.Minutes))))
            .OrderBy(r => r.LineCode, StringComparer.Ordinal).ThenByDescending(r => r.Minutes)
            .ToList();

    public static List<ScrapRow> Scrap(IEnumerable<ShiftClosureRecord> closures, Func<ShiftClosureRecord, string> key) =>
        closures.GroupBy(key)
            .Select(g => new ScrapRow(g.Key, g.Sum(c => (long)c.ProducedUnits), g.Sum(c => (long)c.ScrapUnits)))
            .OrderByDescending(r => r.Scrap).ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();

    private static string Label(ShiftClosureRecord c) => $"{c.ShiftDate:dd.MM} V{c.ShiftNo}";

    private static double OeeOf(ShiftClosureRecord c) => ShiftClosureService.CalculateOee(c).Oee;

    public static async Task<AnalyticsReport> BuildAsync(AppDbContext db, ShiftReport report, CancellationToken cancellationToken = default)
    {
        var filter = report.Filter;
        var chronological = report.Closures.Reverse().ToList(); // rapor listesi en yeniden eskiye

        var limits = await db.SpcLimits.AsNoTracking().ToDictionaryAsync(l => l.LineCode, cancellationToken);
        var spc = chronological.GroupBy(c => ProductionLineCatalog.Normalize(c.LineCode))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var limit = limits.GetValueOrDefault(g.Key);
                return new LineSpc(g.Key,
                    Services.Spc.Individuals(g.Select(c => (Label(c), OeeOf(c))).ToList(),
                        limit is null ? null : (limit.OeeMean, limit.OeeSigma)),
                    Services.Spc.PChart(g.Select(c => (Label(c), c.ScrapUnits, c.ProducedUnits)).ToList(), limit?.ScrapRate),
                    limit);
            })
            .ToList();

        // Ürün, vardiya kapanışına bağlı ERP iş emrinden gelir.
        var orders = chronological.Select(c => c.WorkOrderNo).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        var products = await db.WorkOrders.AsNoTracking().Where(w => orders.Contains(w.OrderNo))
            .ToDictionaryAsync(w => w.OrderNo, w => $"{w.ProductCode} {w.ProductName}", cancellationToken);

        List<LineReliability>? reliability = null;
        List<LossRow>? losses = null;
        if (filter.ShiftName is null)
        {
            var from = FactoryTime.DayStartUtc(filter.From);
            var to = FactoryTime.DayStartUtc(filter.To.AddDays(1));
            var stops = (await db.OperationTaskRecords.AsNoTracking()
                    .Where(t => t.OccurredAt >= from && t.OccurredAt < to && t.CategoryKey == "duruş")
                    .Select(t => new { t.LineCode, t.LossClass, t.OccurredAt, t.ShiftClosureId, t.ImpactMinutesOrQty, Continued = t.Title.EndsWith(MachineSignals.ContinuationSuffix) })
                    .ToListAsync(cancellationToken))
                .Where(d => filter.LineCode is null || ProductionLineCatalog.Normalize(d.LineCode) == filter.LineCode)
                .ToList();
            // MTBF'nin payı ve paydası aynı kapanmış vardiyalardan: açık vardiyanın duruşu sayılmaz.
            var closedIds = chronological.Select(c => (int?)c.Id).ToHashSet();
            var closedShifts = chronological.Select(c => (ProductionLineCatalog.Normalize(c.LineCode), c.ShiftDate, c.ShiftNo)).ToHashSet();
            var closed = stops.Where(d =>
            {
                if (d.ShiftClosureId is not null)
                    return closedIds.Contains(d.ShiftClosureId);
                var shift = ShiftCalendar.Containing(d.OccurredAt); // kapanıştan sonra girilen / süresi yazılan kayıt
                return closedShifts.Contains((ProductionLineCatalog.Normalize(d.LineCode), shift.Date, shift.ShiftNo));
            }).ToList();
            reliability = Reliability(chronological,
                closed.Where(d => d.LossClass == LossClasses.Failure).Select(d => (d.LineCode, d.ImpactMinutesOrQty, d.Continued)),
                closed.Where(d => d.LossClass == LossClasses.Organizational).Select(d => (d.LineCode, d.ImpactMinutesOrQty)));
            losses = Losses(stops.Select(d => (d.LineCode, d.LossClass, d.ImpactMinutesOrQty, d.Continued)));
        }

        return new AnalyticsReport(
            reliability,
            losses,
            spc,
            Scrap(chronological, c => ProductionLineCatalog.Normalize(c.LineCode)),
            Scrap(chronological, c => c.WorkOrderNo is { } no && products.TryGetValue(no, out var p) ? p : "İş emri yok"));
    }

    /// <summary>
    /// Aşama I: hattın verilen dönemdeki kilitli kapanışlarından merkez ve sigmayı hesaplayıp sabitler.
    /// Yeterli veri yoksa (en az iki vardiya ve üretim) hiçbir şey kaydetmez.
    /// </summary>
    public static async Task<OperationResult> FreezeSpcLimitsAsync(AppDbContext db, AuditTrail audit, string? lineCode,
        DateOnly from, DateOnly to, AuditActor actor, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var line = ProductionLineCatalog.Normalize(lineCode);
        var closures = (await db.ShiftClosures.AsNoTracking()
                .Where(c => c.IsLocked && c.ShiftDate >= from && c.ShiftDate <= to)
                .ToListAsync(cancellationToken))
            .Where(c => ProductionLineCatalog.Normalize(c.LineCode) == line)
            .OrderBy(c => c.ShiftDate).ThenBy(c => c.ShiftNo == 3 ? 0 : c.ShiftNo)
            .ToList();
        var units = closures.Sum(c => (long)c.ProducedUnits);
        if (Services.Spc.Estimate(closures.Select(OeeOf).ToList()) is not var (mean, sigma) || units == 0)
            return new OperationResult(false, $"{line}: {from:dd.MM.yyyy} - {to:dd.MM.yyyy} döneminde limit hesaplamak için en az iki kilitli, üretimli vardiya gerekir.");

        var limit = await db.SpcLimits.FirstOrDefaultAsync(l => l.LineCode == line, cancellationToken);
        if (limit is null)
            db.SpcLimits.Add(limit = new SpcLimit { LineCode = line });
        limit.FromDate = from;
        limit.ToDate = to;
        limit.Samples = closures.Count;
        limit.OeeMean = mean;
        limit.OeeSigma = sigma;
        limit.ScrapRate = closures.Sum(c => (long)c.ScrapUnits) / (double)units;
        limit.SetBy = actor.DisplayName;
        limit.SetAt = utcNow;
        audit.Add(actor, "Raporlama", "SPC Limitleri Sabitlendi",
            $"{line} | {from:dd.MM.yyyy} - {to:dd.MM.yyyy} | {closures.Count} vardiya | OEE ort. %{mean:0.0}, σ {sigma:0.00} | fire %{limit.ScrapRate * 100:0.00}");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{line} kontrol limitleri {closures.Count} vardiyadan sabitlendi.");
    }

    public static async Task<OperationResult> ClearSpcLimitsAsync(AppDbContext db, AuditTrail audit, string? lineCode,
        AuditActor actor, CancellationToken cancellationToken = default)
    {
        var line = ProductionLineCatalog.Normalize(lineCode);
        var limit = await db.SpcLimits.FirstOrDefaultAsync(l => l.LineCode == line, cancellationToken);
        if (limit is null)
            return new OperationResult(false, $"{line} için sabitlenmiş limit yok.");
        db.SpcLimits.Remove(limit);
        audit.Add(actor, "Raporlama", "SPC Limit Sabitlemesi Kaldırıldı", line);
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{line} kontrol limitleri yeniden görüntülenen veriden hesaplanacak.");
    }
}
