using FabrikaVerimlilik.Models;
using FabrikaVerimlilik.Models.Entities;

namespace FabrikaVerimlilik.Services;

public class OeeCalculationService
{
    public OeeSummary Calculate(
        int plannedMinutes,
        IEnumerable<DowntimeLog> downtimeLogs,
        int targetQuantity,
        int producedQuantity,
        int scrapQuantity,
        double? idealRatePerMinute = null)
    {
        var safePlanned = Math.Max(0, plannedMinutes);
        var totalDowntime = Math.Max(0, downtimeLogs.Sum(d => Math.Max(0, d.DurationMinutes)));
        var runMinutes = Math.Max(0, safePlanned - totalDowntime);

        var safeProduced = Math.Max(0, producedQuantity);
        var safeScrap = Math.Min(safeProduced, Math.Max(0, scrapQuantity));
        var goodQty = Math.Max(0, safeProduced - safeScrap);

        double availability = safePlanned > 0
            ? Math.Clamp((double)runMinutes / safePlanned * 100.0, 0, 100)
            : 0;

        double performance;
        if (idealRatePerMinute.HasValue && idealRatePerMinute.Value > 0 && runMinutes > 0)
        {
            var idealOutput = idealRatePerMinute.Value * runMinutes;
            performance = Math.Clamp(safeProduced / idealOutput * 100.0, 0, 100);
        }
        else if (targetQuantity > 0)
        {
            performance = Math.Clamp((double)safeProduced / targetQuantity * 100.0, 0, 100);
        }
        else
        {
            performance = 0;
        }

        double quality = safeProduced > 0
            ? Math.Clamp((double)goodQty / safeProduced * 100.0, 0, 100)
            : 0;

        double oee = Math.Round((availability / 100.0) * (performance / 100.0) * (quality / 100.0) * 100.0, 2);

        return new OeeSummary
        {
            PlannedMinutes = safePlanned,
            DowntimeMinutes = totalDowntime,
            RunMinutes = runMinutes,
            TargetQuantity = Math.Max(0, targetQuantity),
            ProducedQuantity = safeProduced,
            ScrapQuantity = safeScrap,
            GoodQuantity = goodQty,
            Availability = Math.Round(availability, 2),
            Performance = Math.Round(performance, 2),
            Quality = Math.Round(quality, 2),
            Oee = oee
        };
    }
}