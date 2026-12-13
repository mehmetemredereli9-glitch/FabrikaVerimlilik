using FabrikaVerimlilik.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Arka planda makineleri okur (yalnızca Machines:Enabled=true iken çalışır):
///  • Her PollSeconds'ta hatların durumunu okur, durum değişikliklerini <see cref="MachineDowntimeRecorder"/>'a verir.
///  • Son durumu açık ekranlara SignalR ile gönderir (dashboard'daki makine kartı canlı akar).
///  • Bağlantı koparsa uygulama çalışmaya devam eder; üstel artan aralıklarla (en çok 30 sn) yeniden dener.
/// </summary>
public sealed class MachineMonitorService(
    IMachineConnector connector,
    IServiceScopeFactory scopes,
    MachineStateStore store,
    IHubContext<LiveHub> hub,
    TimeProvider clock,
    IOptions<MachineOptions> options,
    ILogger<MachineMonitorService> logger) : BackgroundService
{
    public const string ClientMethod = "machines";

    /// <summary>Art arda hatalarda bekleme: 2, 4, 8, 16, sonra 30 sn.</summary>
    public static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Clamp(failures, 1, 5)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var interval = TimeSpan.FromSeconds(Math.Clamp(settings.PollSeconds, 1, 60));
        var failures = 0;
        logger.LogInformation("Makine izleme başladı: {Endpoint} ({Lines})", settings.Endpoint, string.Join(", ", settings.EffectiveLines));

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = interval;
                try
                {
                    await PollOnceAsync(settings, stoppingToken);
                    if (failures > 0)
                        logger.LogInformation("Makine bağlantısı yeniden kuruldu: {Endpoint}", settings.Endpoint);
                    failures = 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures++;
                    store.MarkDisconnected(ex.Message);
                    if (failures == 1)
                        logger.LogWarning("Makinelere ulaşılamıyor ({Endpoint}): {Error}. Yeniden denenecek.", settings.Endpoint, ex.Message);
                    wait = Backoff(failures);
                    await BroadcastAsync(stoppingToken);
                }

                await Task.Delay(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // uygulama kapanıyor
        }
        finally
        {
            await connector.DisposeAsync();
        }
    }

    private async Task PollOnceAsync(MachineOptions settings, CancellationToken cancellationToken)
    {
        var snapshots = await connector.ReadAsync(settings.EffectiveLines, cancellationToken);
        store.MarkConnected(clock.UtcNowDateTime());

        await using (var scope = scopes.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<MachineDowntimeRecorder>().ApplyAsync(snapshots, cancellationToken);
        }

        await BroadcastAsync(cancellationToken);
    }

    /// <summary>Makine kartının canlı akışı: her okumada tüm hatların son durumu (küçük bir JSON).</summary>
    private async Task BroadcastAsync(CancellationToken cancellationToken)
    {
        try
        {
            var now = clock.UtcNowDateTime();
            await hub.Clients.All.SendAsync(ClientMethod, new
            {
                connected = store.Connected,
                lines = store.Lines.Select(l => new
                {
                    line = l.LineCode,
                    running = l.Running,
                    count = l.ProducedCount,
                    shiftCount = store.ShiftProduced(l.LineCode),
                    status = l.StatusText,
                    minutes = (int)Math.Max(0, (now - l.SinceUtc).TotalMinutes)
                })
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Makine durumu ekranlara gönderilemedi");
        }
    }
}
