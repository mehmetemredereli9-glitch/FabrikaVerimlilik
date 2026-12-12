using System.Text.Json;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// Transactional outbox: vardiya kapanışı kaydedilirken ERP'ye gidecek üretim teyidini AYNI kayıt işlemine ekler.
///  • Kapanış kaydedilemezse (çakışma, doğrulama) mesaj da yazılmaz; kaydedildiyse mesaj kaybolamaz.
///  • Yeni kilitli kapanış → teyit (sıra 1). Kilidi açılıp revize edilen kapanış → düzeltme (sıra 2, 3...).
///    Kilit açmak tek başına mesaj üretmez: ERP'nin bildiği son değer, yeni değer kilitlenene kadar geçerlidir.
///  • Teyidi gönderilmiş kapanış silinirse → iptal mesajı.
/// Servis kodu bundan habersizdir: ekran, API ve toplu işlemler aynı kuralla kuyruğa yazar.
/// </summary>
public sealed class ErpOutboxInterceptor(IOptions<ErpOptions> options, TimeProvider clock) : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static bool Suppressed(DbContext context) => context is AppDbContext { SuppressIntegrationEvents: true };

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context && options.Value.Enabled && !Suppressed(context))
            Enqueue(context, aggregate => context.Set<ErpOutboxMessage>().Where(m => m.AggregateKey == aggregate).Max(m => (int?)m.Sequence) ?? 0);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && options.Value.Enabled && !Suppressed(context))
        {
            // Sıra numarası: bu kayda ait en büyük sıra + 1 (değişen kapanışlar için tek sorgu). Sayım değil en büyük
            // değer: eski mesajlar arşivlense de numara geri dönmez, Idempotency-Key tekrar kullanılmaz.
            // Aynı vardiya aynı anda iki kez kaydedilirse ikinci kayıt benzersiz anahtarda durur (ShiftClosureService).
            var aggregates = Changes(context).Select(c => AggregateKey(c.Entity)).Distinct().ToList();
            var counts = aggregates.Count == 0
                ? new Dictionary<string, int>()
                : await context.Set<ErpOutboxMessage>().AsNoTracking()
                    .Where(m => aggregates.Contains(m.AggregateKey))
                    .GroupBy(m => m.AggregateKey)
                    .Select(g => new { g.Key, Last = g.Max(m => m.Sequence) })
                    .ToDictionaryAsync(x => x.Key, x => x.Last, cancellationToken);
            Enqueue(context, aggregate => counts.GetValueOrDefault(aggregate));
        }
        return result;
    }

    public static string AggregateKey(ShiftClosureRecord closure) => $"{closure.LineCode}/{closure.ShiftCode}";

    private static List<EntityEntry<ShiftClosureRecord>> Changes(DbContext context) =>
        context.ChangeTracker.Entries<ShiftClosureRecord>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

    private void Enqueue(DbContext context, Func<string, int> lastSequence)
    {
        var now = clock.UtcNowDateTime();
        foreach (var entry in Changes(context))
        {
            var closure = entry.Entity;
            string? type = entry.State switch
            {
                EntityState.Added when closure.IsLocked => ErpMessageTypes.ProductionConfirmation,
                EntityState.Modified when closure.IsLocked && entry.Property(c => c.IsLocked).IsModified
                                          && !entry.Property(c => c.IsLocked).OriginalValue => ErpMessageTypes.ProductionConfirmation,
                EntityState.Deleted => ErpMessageTypes.ProductionConfirmationCancelled,
                _ => null
            };
            if (type is null)
                continue;

            var aggregate = AggregateKey(closure);
            var sequence = lastSequence(aggregate) + 1;
            if (type == ErpMessageTypes.ProductionConfirmationCancelled && sequence == 1)
                continue; // ERP bu kapanıştan hiç haberdar olmadı; geri alınacak bir şey yok

            var messageId = Guid.NewGuid();
            var payload = new ErpProductionConfirmation(
                messageId, type, sequence, IsCorrection: sequence > 1, OccurredAt: now, options.Value.PlantCode,
                closure.WorkOrderNo, closure.LineCode, closure.ShiftCode, closure.ShiftDate, closure.ShiftNo,
                GoodQuantity: Math.Max(0, closure.ProducedUnits - closure.ScrapUnits), ScrapQuantity: closure.ScrapUnits,
                PlannedQuantity: closure.PlannedUnits, closure.DowntimeMinutes, closure.OeeScore, ConfirmedBy: closure.ClosedBy);

            context.Add(new ErpOutboxMessage
            {
                MessageId = messageId,
                IdempotencyKey = $"{aggregate}:{sequence}",
                AggregateKey = aggregate,
                Sequence = sequence,
                Type = type,
                Payload = JsonSerializer.Serialize(payload, Json),
                Status = ErpOutboxStatus.Pending,
                CreatedAt = now,
                NextAttemptAt = now
            });
        }
    }
}
