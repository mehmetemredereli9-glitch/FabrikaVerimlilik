using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

public sealed record LineReliability(string LineCode, int Failures, long DowntimeMinutes, long PlannedMinutes)
{
    /// <summary>Ortalama arıza arası süre (dk) = (planlanan süre − duruş) / arıza sayısı. Hesaplanamıyorsa null.</summary>
    public double? Mtbf => Failures > 0 && PlannedMinutes > 0
        ? Math.Max(0, PlannedMinutes - DowntimeMinutes) / (double)Failures : null;

    /// <summary>Ortalama onarım süresi (dk) = duruş süresi / arıza sayısı.</summary>
    public double? Mttr => Failures > 0 ? DowntimeMinutes / (double)Failures : null;
}

public sealed record SpcPoint(string Label, double Value, bool OutOfControl);

public sealed record SpcChart(double Mean, double Ucl, double Lcl, IReadOnlyList<SpcPoint> Points)
{
    public int OutCount => Points.Count(p => p.OutOfControl);
}

public sealed record ScrapRow(string Key, long Produced, long Scrap)
{
    public double Rate => Produced > 0 ? Scrap * 100.0 / Produced : 0;
}

public sealed record AnalyticsReport(
    IReadOnlyList<LineReliability>? Reliability, // vardiya filtresi seçiliyken null: duruş kaydında vardiya yok
    SpcChart? Oee,
    SpcChart? ScrapRate,
    IReadOnlyList<ScrapRow> ScrapByLine,
    IReadOnlyList<ScrapRow> ScrapByProduct);

public static class Analytics
{
    /// <summary>
    /// Tekil değer (I) kontrol kartı. σ, ardışık farkların ortalamasından tahmin edilir (MR̄ / 1,128); tüm verinin
    /// standart sapması kullanılsaydı süreçteki sıçramalar limitleri genişletip kendilerini gizlerdi.
    /// Değerler yüzde olduğu için limitler 0-100 arasına kırpılır. İkiden az noktada kart yoktur.
    /// </summary>
    public static SpcChart? Spc(IReadOnlyList<(string Label, double Value)> series)
    {
        if (series.Count < 2)
            return null;

        var mean = series.Average(p => p.Value);
        var sigma = Enumerable.Range(1, series.Count - 1)
            .Average(i => Math.Abs(series[i].Value - series[i - 1].Value)) / 1.128;
        var ucl = Math.Min(100, mean + 3 * sigma);
        var lcl = Math.Max(0, mean - 3 * sigma);
        return new SpcChart(mean, ucl, lcl,
            series.Select(p => new SpcPoint(p.Label, p.Value, p.Value > ucl || p.Value < lcl)).ToList());
    }

    /// <summary>Her duruş kaydı bir arıza sayılır; planlanan süre = hattın kapanmış vardiya sayısı × vardiya süresi.</summary>
    public static List<LineReliability> Reliability(IEnumerable<ShiftClosureRecord> closures,
        IEnumerable<(string LineCode, int Minutes, bool Continued)> downtimes)
    {
        var planned = closures.GroupBy(c => ProductionLineCatalog.Normalize(c.LineCode))
            .ToDictionary(g => g.Key, g => (long)g.Count() * ShiftClosureService.ShiftMinutes);
        var failures = downtimes.GroupBy(d => ProductionLineCatalog.Normalize(d.LineCode))
            .ToDictionary(g => g.Key, g => (Count: g.Count(d => !d.Continued), Minutes: g.Sum(d => (long)Math.Max(0, d.Minutes))));

        return planned.Keys.Union(failures.Keys).Order(StringComparer.Ordinal)
            .Select(line => new LineReliability(line, failures.GetValueOrDefault(line).Count,
                failures.GetValueOrDefault(line).Minutes, planned.GetValueOrDefault(line)))
            .ToList();
    }

    public static List<ScrapRow> Scrap(IEnumerable<ShiftClosureRecord> closures, Func<ShiftClosureRecord, string> key) =>
        closures.GroupBy(key)
            .Select(g => new ScrapRow(g.Key, g.Sum(c => (long)c.ProducedUnits), g.Sum(c => (long)c.ScrapUnits)))
            .OrderByDescending(r => r.Scrap).ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();

    public static async Task<AnalyticsReport> BuildAsync(AppDbContext db, ShiftReport report)
    {
        var filter = report.Filter;
        var chronological = report.Closures.Reverse().ToList(); // rapor listesi en yeniden eskiye

        static string Label(ShiftClosureRecord c) => $"{c.ShiftDate:dd.MM} V{c.ShiftNo} {c.LineCode}";
        var oee = chronological.Select(c => (Label(c),
            ShiftClosureService.CalculateOee(c.DowntimeMinutes, c.PlannedUnits, c.ProducedUnits, c.ScrapUnits).Oee)).ToList();
        var scrapRate = chronological.Where(c => c.ProducedUnits > 0)
            .Select(c => (Label(c), Math.Round(c.ScrapUnits * 100.0 / c.ProducedUnits, 2))).ToList();

        // Ürün, vardiya kapanışına bağlı ERP iş emrinden gelir.
        var orders = chronological.Select(c => c.WorkOrderNo).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        var products = await db.WorkOrders.AsNoTracking().Where(w => orders.Contains(w.OrderNo))
            .ToDictionaryAsync(w => w.OrderNo, w => $"{w.ProductCode} {w.ProductName}");

        List<LineReliability>? reliability = null;
        if (filter.ShiftName is null)
        {
            var from = FactoryTime.DayStartUtc(filter.From);
            var to = FactoryTime.DayStartUtc(filter.To.AddDays(1));
            var downtimes = await db.OperationTaskRecords.AsNoTracking()
                .Where(t => t.CreatedAt >= from && t.CreatedAt < to && t.CategoryKey == "duruş")
                .Select(t => new { t.LineCode, t.ImpactMinutesOrQty, Continued = t.Title.EndsWith(MachineSignals.ContinuationSuffix) })
                .ToListAsync();
            reliability = Reliability(chronological, downtimes
                .Select(d => (d.LineCode, d.ImpactMinutesOrQty, d.Continued))
                .Where(d => filter.LineCode is null || ProductionLineCatalog.Normalize(d.LineCode) == filter.LineCode));
        }

        return new AnalyticsReport(
            reliability,
            Spc(oee),
            Spc(scrapRate),
            Scrap(chronological, c => ProductionLineCatalog.Normalize(c.LineCode)),
            Scrap(chronological, c => c.WorkOrderNo is { } no && products.TryGetValue(no, out var p) ? p : "İş emri yok"));
    }
}
