using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>ERP entegrasyonu ekranının verisi.</summary>
public sealed record ErpOverview(
    bool OutboundEnabled,
    bool InboundEnabled,
    string BaseUrl,
    int Pending,
    int Failed,
    int SentLast24h,
    DateTime? LastSentAt,
    DateTime? OldestPendingAt,
    IReadOnlyList<WorkOrderProgress> Orders,
    IReadOnlyList<ErpOutboxMessage> Messages);

/// <summary>Entegrasyon ekranı için özet: iş emirleri ve ilerlemeleri, kuyruk durumu, son mesajlar.</summary>
public sealed class ErpOverviewService(AppDbContext db, WorkOrderService workOrders, IOptions<ErpOptions> options, TimeProvider clock)
{
    public async Task<ErpOverview> BuildAsync(string? statusFilter, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNowDateTime();
        var orders = await db.WorkOrders.AsNoTracking()
            .OrderBy(w => w.Status == WorkOrderStatus.Cancelled).ThenBy(w => w.DueDate).ThenBy(w => w.OrderNo)
            .Take(200)
            .ToListAsync(cancellationToken);
        var progress = await workOrders.ProgressAsync(orders, cancellationToken);

        var messages = db.ErpOutbox.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusFilter) && !ListFilter.IsAll(statusFilter))
            messages = messages.Where(m => m.Status == statusFilter);

        var since = now.AddHours(-24);
        return new ErpOverview(
            options.Value.Enabled,
            !string.IsNullOrWhiteSpace(options.Value.InboundApiKey),
            options.Value.BaseUrl,
            await db.ErpOutbox.CountAsync(m => m.Status == ErpOutboxStatus.Pending, cancellationToken),
            await db.ErpOutbox.CountAsync(m => m.Status == ErpOutboxStatus.Failed, cancellationToken),
            await db.ErpOutbox.CountAsync(m => m.Status == ErpOutboxStatus.Sent && m.SentAt >= since, cancellationToken),
            await db.ErpOutbox.Where(m => m.SentAt != null).MaxAsync(m => m.SentAt, cancellationToken),
            await db.ErpOutbox.Where(m => m.Status == ErpOutboxStatus.Pending).MinAsync(m => (DateTime?)m.CreatedAt, cancellationToken),
            // Sırası: önce sorunlu (başarısız), sonra bekleyen, sonra en yeni gönderilenler.
            progress
                .OrderBy(p => p.Status == WorkOrderStatus.Completed || p.Status == WorkOrderStatus.Cancelled)
                .ThenBy(p => p.Order.DueDate)
                .ToList(),
            await messages
                .OrderBy(m => m.Status == ErpOutboxStatus.Failed ? 0 : m.Status == ErpOutboxStatus.Pending ? 1 : 2)
                .ThenByDescending(m => m.Id)
                .Take(50)
                .ToListAsync(cancellationToken));
    }
}
