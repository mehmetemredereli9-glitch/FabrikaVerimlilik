using System.Security.Claims;
using FabrikaVerimlilik.Services.Backup;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

public sealed record MonitoringSnapshot(ErpCounts? Erp, MachineConnection? Machines, BackupState? Backup, AlarmCounts? Alarms);
public sealed record ErpCounts(int Pending, int Failed, int Sent);
public sealed record MachineConnection(bool Connected, IReadOnlyList<string> Lines);
public sealed record BackupState(DateTime? LastUtc, bool? RestoreTestSucceeded);
public sealed record AlarmCounts(int Danger, int Warning);

/// <summary>
/// Anlık durum ölçerlerini 15 saniyede bir mevcut servislerden (ERP özeti, makine durumu, yedek özeti,
/// ana sayfa uyarıları) tazeler. Yalnızca izleme açıkken kaydedilir.
/// </summary>
public sealed class MonitoringCollector(IServiceScopeFactory scopes, IConfiguration configuration, AppMetrics metrics,
    MachineStateStore machines, IOptions<MachineOptions> machineOptions, IOptions<ErpOptions> erpOptions,
    ILogger<MonitoringCollector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            do
            {
                try
                {
                    await CollectAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "İzleme ölçümleri tazelenemedi; bir sonraki turda yeniden denenecek");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // uygulama kapanıyor
        }
    }

    public async Task CollectAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;

        // Veritabanı gerektirmeyenler önce yazılır: veritabanı düşse de makine ve yedek durumu güncel kalır.
        var machine = machineOptions.Value.Enabled
            ? new MachineConnection(machines.Connected, machineOptions.Value.EffectiveLines)
            : null;
        BackupState? backup = null;
        if (BackupOptions.AutomaticEnabled(configuration))
        {
            var overview = services.GetRequiredService<DatabaseBackupService>().GetOverview();
            backup = new BackupState(overview.LastBackupUtc, overview.Status.LastTest?.Success);
        }
        metrics.Snapshot = new MonitoringSnapshot(metrics.Snapshot?.Erp, machine, backup, metrics.Snapshot?.Alarms);

        ErpCounts? erp = null;
        if (erpOptions.Value.Enabled)
        {
            var overview = await services.GetRequiredService<ErpOverviewService>().BuildAsync(null, cancellationToken);
            erp = new ErpCounts(overview.Pending, overview.Failed, overview.SentLast24h);
        }

        var alerts = (await services.GetRequiredService<DashboardService>().BuildAsync(new ClaimsPrincipal(), null)).Alerts;
        metrics.Snapshot = new MonitoringSnapshot(erp, machine, backup,
            new AlarmCounts(alerts.Count(a => a.Severity == "danger"), alerts.Count(a => a.Severity == "warning")));
    }
}
