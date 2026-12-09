using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// /health için makine bağlantısı: kapalıysa ya da bağlıysa "Healthy", açık ama bağlantı yoksa "Degraded".
/// Makineye ulaşılamaması uygulamayı durdurmaz (ekranlar ve elle kayıt çalışmaya devam eder), bu yüzden "Unhealthy" değil.
/// </summary>
public sealed class MachineHealthCheck(IOptions<MachineOptions> options, MachineStateStore store) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return Task.FromResult(HealthCheckResult.Healthy("Makine bağlantısı kapalı"));
        return Task.FromResult(store.Connected
            ? HealthCheckResult.Healthy("Makinelere bağlı")
            : HealthCheckResult.Degraded("Makinelere ulaşılamıyor"));
    }
}
