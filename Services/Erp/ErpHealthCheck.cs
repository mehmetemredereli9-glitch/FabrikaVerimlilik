using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// /health için ERP kuyruğu: başarısız mesaj varsa ya da en eski bekleyen mesaj 15 dakikadan eskiyse "Degraded".
/// ERP'ye ulaşılamaması üretimi durdurmaz (mesajlar kuyrukta güvende), bu yüzden "Unhealthy" değil.
/// </summary>
public sealed class ErpHealthCheck(AppDbContext db, IOptions<ErpOptions> options, TimeProvider clock) : IHealthCheck
{
    public static readonly TimeSpan MaxPendingAge = TimeSpan.FromMinutes(15);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return HealthCheckResult.Healthy("ERP bildirimi kapalı");

        var failed = await db.ErpOutbox.CountAsync(m => m.Status == ErpOutboxStatus.Failed, cancellationToken);
        if (failed > 0)
            return HealthCheckResult.Degraded($"{failed} ERP mesajı başarısız");

        var threshold = clock.UtcNowDateTime() - MaxPendingAge;
        var stale = await db.ErpOutbox.AnyAsync(m => m.Status == ErpOutboxStatus.Pending && m.CreatedAt < threshold, cancellationToken);
        return stale
            ? HealthCheckResult.Degraded("ERP kuyruğu gecikiyor")
            : HealthCheckResult.Healthy("ERP kuyruğu güncel");
    }
}
