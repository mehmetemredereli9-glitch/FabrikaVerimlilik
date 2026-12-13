using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.ViewComponents;

/// <summary>Dashboard'un dört büyük KPI kartı: değer, hedefe göre durum ve düne göre fark.</summary>
public sealed class KpiCardsViewComponent(AppDbContext db, TimeProvider clock) : ViewComponent
{
    // Bileşen hedefleri (dünya klasmanı). OEE hedefi ise yöneticinin kural ayarından gelir.
    public const double AvailabilityTarget = 90, PerformanceTarget = 95, QualityTarget = 99;

    public async Task<IViewComponentResult> InvokeAsync(DashboardViewModel model)
    {
        // Düne göre fark. Bugün henüz kapanış yoksa kapanışı olan son iki gün karşılaştırılır (ve etiket bunu söyler).
        var today = clock.FactoryToday();
        var from = today.AddDays(-14);
        var closures = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.IsLocked && c.ShiftDate >= from && c.ShiftDate <= today)
            .ToListAsync();
        var days = closures.GroupBy(c => c.ShiftDate).OrderByDescending(g => g.Key).Take(2).ToList();
        var now = days.Count == 2 ? OeeTotals.From(days[0].ToList()).Oee : null;
        var before = days.Count == 2 ? OeeTotals.From(days[1].ToList()).Oee : null;
        var since = days.Count == 2 && days[0].Key == today && days[1].Key == today.AddDays(-1) ? "düne göre" : "önceki güne göre";

        var has = model.Overall.ClosedShifts > 0;
        var o = model.Overall.Oee;

        KpiCard Card(string key, string label, Func<OeeBreakdown, double> pick, double target) => new(
            key, label, has ? pick(o) : null, target,
            now is not null && before is not null ? pick(now) - pick(before) : null, since);

        return View(new List<KpiCard>
        {
            Card("oee", "Net OEE", x => x.Oee, model.OeeTarget),
            Card("availability", "Kullanılabilirlik", x => x.Availability, AvailabilityTarget),
            Card("performance", "Performans", x => x.Performance, PerformanceTarget),
            Card("quality", "Kalite", x => x.Quality, QualityTarget)
        });
    }
}

/// <remarks>Delta: son gün − önceki gün (puan); karşılaştıracak iki gün yoksa null.</remarks>
public sealed record KpiCard(string Key, string Label, double? Value, double Target, double? Delta, string Since);
