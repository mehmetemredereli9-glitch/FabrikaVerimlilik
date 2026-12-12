using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>Bir gönderim turunun özeti (log ve testler için).</summary>
public sealed record ErpDispatchSummary(int Sent, int Retrying, int Failed, int Blocked)
{
    public int Total => Sent + Retrying + Failed + Blocked;
}

/// <summary>
/// Kuyruktaki ERP mesajlarını gönderir (kurallar burada, testli; zamanlama <see cref="ErpOutboxDispatcher"/>'da):
///  • Sırası gelmiş "Bekliyor" mesajlar en eskiden başlayarak gönderilir.
///  • Aynı kayda ait mesajlar SIRAYLA gider: önceki gönderilmeden (ya da yönetici vazgeçmeden) sonraki gönderilmez;
///    düzeltme teyidi asıl teyidi geçemez. Bekleyen mesajlar sorguda elenir: sırası gelmeyenler kuyruğu tıkamaz.
///  • Başarı (2xx) ya da "bu anahtarı zaten aldım" (409 + aynı Idempotency-Key) → Gönderildi.
///  • Geçici hata → yeniden deneme takvimine göre tekrar (bkz. <see cref="ErpRetryPolicy"/>); sınır dolarsa Başarısız.
///  • ERP içeriği reddederse (400/404/422) → hemen Başarısız: tekrar denemek düzeltmez, yönetici bakar.
/// Her mesajın sonucu ayrı kaydedilir; bir mesajın hatası diğerlerini durdurmaz.
/// </summary>
public sealed class ErpOutboxProcessor(AppDbContext db, IErpClient client, AuditTrail audit, TimeProvider clock,
    IOptions<ErpOptions> options, ILogger<ErpOutboxProcessor> logger, AppMetrics? metrics = null)
{
    private const string AuditModule = "ERP Entegrasyonu";

    public async Task<ErpDispatchSummary> ProcessDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNowDateTime();
        var batch = Math.Clamp(options.Value.BatchSize, 1, 500);
        // Sırası gelmiş ve kendi vardiyasında önünde açık (gönderilmemiş / başarısız) mesaj olmayanlar.
        // Sırası gelmeyenler SQL'de elenir: kaç tane olursa olsun diğer vardiyaların teyitlerini bekletmez.
        var ready = db.ErpOutbox.Where(m => m.Status == ErpOutboxStatus.Pending && m.NextAttemptAt <= now);
        var due = await ready
            .Where(m => !db.ErpOutbox.Any(e => e.AggregateKey == m.AggregateKey && e.Id < m.Id
                                               && (e.Status == ErpOutboxStatus.Pending || e.Status == ErpOutboxStatus.Failed)))
            .OrderBy(m => m.Id)
            .Take(batch)
            .ToListAsync(cancellationToken);
        var blocked = await ready
            .CountAsync(m => db.ErpOutbox.Any(e => e.AggregateKey == m.AggregateKey && e.Id < m.Id
                                                   && (e.Status == ErpOutboxStatus.Pending || e.Status == ErpOutboxStatus.Failed)),
                cancellationToken);
        if (due.Count == 0)
            return new ErpDispatchSummary(0, 0, 0, blocked);

        int sent = 0, retrying = 0, failed = 0;
        foreach (var message in due)
        {

            var result = await client.SendAsync(
                new ErpOutgoingMessage(message.MessageId, message.IdempotencyKey, message.Type, message.Payload), cancellationToken);
            var attemptAt = clock.UtcNowDateTime();
            message.Attempts++;
            message.LastAttemptAt = attemptAt;

            switch (result.Outcome)
            {
                case ErpSendOutcome.Delivered:
                case ErpSendOutcome.Duplicate:
                    message.Status = ErpOutboxStatus.Sent;
                    message.SentAt = attemptAt;
                    message.LastError = result.Outcome == ErpSendOutcome.Duplicate ? result.Detail : null;
                    sent++;
                    metrics?.ErpMessage("sent");
                    break;

                case ErpSendOutcome.Rejected:
                    Fail(message, result.Detail ?? "ERP mesajı reddetti", "ERP Bildirimi Reddedildi");
                    failed++;
                    metrics?.ErpMessage("rejected");
                    break;

                default:
                    message.LastError = result.Detail ?? "ERP'ye ulaşılamadı";
                    if (message.Attempts >= ErpRetryPolicy.MaxAttempts)
                    {
                        Fail(message, message.LastError, "ERP Bildirimi Gönderilemedi");
                        failed++;
                        metrics?.ErpMessage("dead_letter");
                    }
                    else
                    {
                        message.NextAttemptAt = attemptAt + ErpRetryPolicy.DelayAfter(message.Attempts);
                        retrying++;
                        metrics?.ErpMessage("retry");
                    }
                    break;
            }

            // Her mesajın sonucu hemen kalıcı: uygulama tur ortasında kapanırsa gönderilen tekrar gönderilmez
            // (gönderilse bile Idempotency-Key ERP'de ikinci kez işlenmesini engeller).
            await db.SaveChangesAsync(cancellationToken);
        }

        if (sent + failed + retrying > 0)
            logger.LogInformation("ERP gönderimi: {Sent} gönderildi, {Retrying} yeniden denenecek, {Failed} başarısız, {Blocked} sırada",
                sent, retrying, failed, blocked);
        return new ErpDispatchSummary(sent, retrying, failed, blocked);
    }

    private void Fail(ErpOutboxMessage message, string error, string action)
    {
        message.Status = ErpOutboxStatus.Failed;
        message.LastError = error;
        audit.Add(WorkOrderService.ErpActor, AuditModule, action,
            $"{message.IdempotencyKey} ({message.Type}) | Deneme: {message.Attempts} | {error}");
        logger.LogWarning("ERP mesajı başarısız: {Key} - {Error}", message.IdempotencyKey, error);
    }

    /// <summary>
    /// Başarısız mesajdan gerekçeyle vazgeçer (yönetici): ör. teyit ERP'ye elle girildi ya da sonraki düzeltme
    /// mesajı yerini tutuyor. Mesaj gönderilmez, silinmez (iz kalır) ve aynı vardiyanın sonraki mesajları serbest kalır.
    /// </summary>
    public async Task<OperationResult> DiscardAsync(int id, string? reason, AuditActor actor, CancellationToken cancellationToken = default)
    {
        var why = InputRules.Text(reason);
        if (why.Length < 10)
            return new OperationResult(false, "Vazgeçme gerekçesi en az 10 karakter olmalıdır (denetim izine yazılır).");
        var message = await db.ErpOutbox.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (message is null)
            return new OperationResult(false, "Mesaj bulunamadı.");
        if (message.Status != ErpOutboxStatus.Failed)
            return new OperationResult(false, $"Yalnızca başarısız mesajdan vazgeçilebilir ({message.IdempotencyKey}: {message.Status}).");

        message.Status = ErpOutboxStatus.Discarded;
        audit.Add(actor, AuditModule, "ERP Bildiriminden Vazgeçildi",
            $"{message.IdempotencyKey} ({message.Type}) | Gerekçe: {why} | Son hata: {message.LastError}");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{message.IdempotencyKey} gönderilmeyecek; vardiyanın sonraki mesajları sıraya girdi.", id);
    }

    /// <summary>Başarısız mesajı yeniden kuyruğa alır (yönetici; ERP tarafı düzeltildikten sonra).</summary>
    public async Task<OperationResult> RetryAsync(int id, AuditActor actor, CancellationToken cancellationToken = default)
    {
        var message = await db.ErpOutbox.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (message is null)
            return new OperationResult(false, "Mesaj bulunamadı.");
        if (message.Status != ErpOutboxStatus.Failed)
            return new OperationResult(false, $"{message.IdempotencyKey} başarısız durumda değil ({message.Status}).");

        var previousError = message.LastError;
        var previousAttempts = message.Attempts;
        message.Status = ErpOutboxStatus.Pending;
        message.Attempts = 0; // yeni deneme hakkı; önceki deneme sayısı denetim izinde
        message.NextAttemptAt = clock.UtcNowDateTime();
        audit.Add(actor, AuditModule, "ERP Bildirimi Yeniden Kuyruğa Alındı",
            $"{message.IdempotencyKey} | Önceki deneme: {previousAttempts} | Önceki hata: {previousError}");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{message.IdempotencyKey} yeniden gönderilecek.", id);
    }
}

/// <summary>
/// Arka planda ERP kuyruğunu boşaltır (Erp:Enabled=true iken). Hata uygulamayı durdurmaz; bir sonraki turda devam eder.
/// </summary>
public sealed class ErpOutboxDispatcher(IServiceScopeFactory scopes, IOptions<ErpOptions> options, ILogger<ErpOutboxDispatcher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.PollSeconds, 1, 300));
        logger.LogInformation("ERP gönderici başladı: {BaseUrl} (her {Seconds} sn)", options.Value.BaseUrl, interval.TotalSeconds);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ErpOutboxProcessor>().ProcessDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "ERP gönderim turu başarısız; bir sonraki turda yeniden denenecek");
                }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // uygulama kapanıyor
        }
    }
}
