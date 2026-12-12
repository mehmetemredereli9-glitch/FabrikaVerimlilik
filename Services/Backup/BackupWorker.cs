using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FabrikaVerimlilik.Services.Backup;

/// <summary>
/// Otomatik yedek ve günlük geri yükleme testi. Yarım dakikada bir bakar; en yeni yedek "aralık - 1 dakika"
/// yaşına gelince yenisini alır (yaş RPO sınırını geçmesin ve yeniden başlatma fazladan yedek üretmesin).
/// Her yedek tam yedektir; günlük saklananlar tutma politikasıyla ayrılır.
/// </summary>
public sealed class BackupWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    ILogger<BackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using (var scope = scopes.CreateScope())
        {
            if (!scope.ServiceProvider.GetRequiredService<DatabaseBackupService>().CanBackup)
            {
                logger.LogError("{Message}", PostgresTools.Missing);
                return;
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Otomatik yedekleme başarısız; yeniden denenecek.");
            }
            await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var backup = scope.ServiceProvider.GetRequiredService<DatabaseBackupService>();
        var interval = Math.Max(1, BackupOptions.From(configuration).IntervalMinutes);
        var overview = backup.GetOverview();
        var now = clock.UtcNowDateTime();

        if (overview.LastAutomaticUtc is not { } last || now - last >= TimeSpan.FromSeconds(interval * 60 - 45))
            await backup.CreateAutomaticBackupAsync(ct);

        // Fabrika gününde bir kez.
        if (overview.Status.LastTest is not { } test || test.RunUtc.ToFactoryLocal().Date < now.ToFactoryLocal().Date)
            await backup.RunRestoreTestAsync(ct);
    }
}

/// <summary>/health: otomatik yedek açıkken RPO aşıldıysa ya da son geri yükleme testi başarısızsa "Degraded".</summary>
public sealed class BackupHealthCheck(DatabaseBackupService backup, IConfiguration configuration) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!BackupOptions.AutomaticEnabled(configuration))
            return Task.FromResult(HealthCheckResult.Healthy());

        var overview = backup.GetOverview();
        return Task.FromResult(overview.RpoBreached || overview.Status.LastTest is { Success: false }
            ? HealthCheckResult.Degraded()
            : HealthCheckResult.Healthy());
    }
}
