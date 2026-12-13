using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// OEE hedefi ve renk bantları: tek yerde. Eskiden dashboard hedefi (eşik kuralı, %82), rapor (%85) ve kapanış
/// listesi (%80) farklı sınırlar kullanıyordu; aynı hat bir ekranda yeşil, diğerinde sarı görünüyordu.
/// Hedef, Kurumsal Kontrol Merkezi'ndeki "minimum OEE" eşik kuralından gelir.
/// </summary>
public static class OeeTarget
{
    public const double Default = 82.0;

    /// <summary>Hedefin altındaki bu kadar puanlık bant sarı, daha aşağısı kırmızı gösterilir.</summary>
    public const double WarningBand = 15.0;

    public static async Task<double> LoadAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        var rule = await db.ThresholdRules.AsNoTracking()
            .Where(r => r.MetricName == EnterpriseGovernanceService.MetricMinOee && r.IsActive)
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return rule is null ? Default : (double)rule.ThresholdValue;
    }

    public static string BadgeClass(double oee, double target) =>
        oee >= target ? "bg-success" : oee >= target - WarningBand ? "bg-warning text-dark" : "bg-danger";
}
