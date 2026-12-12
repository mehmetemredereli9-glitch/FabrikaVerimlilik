using System.Globalization;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// Veritabanına başarıyla yazılan vardiya kapanışı ve duruş / fire / görev değişikliklerini açık ekranlara
/// canlı olay olarak bildirir. Tek bir yerde durduğu için ekran, REST API ve toplu işlemler aynı şekilde
/// bildirim üretir; servislerin kodu bundan haberdar değildir.
///  • Olaylar kayıttan ÖNCE toplanır, kayıt BAŞARILI olunca gönderilir; kayıt başarısızsa (ör. iki mühendis
///    aynı vardiyayı aynı anda kapattı) hiçbir şey gönderilmez.
///  • Çok sayıda aynı tür değişiklik (toplu kilitleme) tek bir özet bildirime indirilir.
///  • Bildirim gitmezse işlem bozulmaz (yalnızca loglanır).
/// </summary>
public sealed class LiveUpdateInterceptor(ILiveUpdatePublisher publisher, ILogger<LiveUpdateInterceptor> logger) : SaveChangesInterceptor
{
    /// <summary>Bu sayıdan fazla aynı tür olay tek özet bildirime indirilir.</summary>
    public const int SummaryThreshold = 3;

    private static readonly CultureInfo Tr = new("tr-TR");
    private List<LiveUpdate> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        var updates = Take();
        if (updates.Count > 0)
            _ = PublishSafelyAsync(updates);
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        var updates = Take();
        if (updates.Count > 0)
            await PublishSafelyAsync(updates);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => _pending.Clear();

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _pending.Clear();
        return Task.CompletedTask;
    }

    private List<LiveUpdate> Take()
    {
        var updates = _pending;
        _pending = new List<LiveUpdate>();
        return updates;
    }

    private async Task PublishSafelyAsync(IReadOnlyList<LiveUpdate> updates)
    {
        try
        {
            await publisher.PublishAsync(Summarize(updates));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Canlı bildirimler gönderilemedi");
        }
    }

    private void Collect(DbContext? context)
    {
        _pending = new List<LiveUpdate>();
        if (context is null or AppDbContext { SuppressIntegrationEvents: true })
            return;

        foreach (var entry in context.ChangeTracker.Entries<ShiftClosureRecord>())
        {
            if (Describe(entry) is { } update)
                _pending.Add(update);
        }

        foreach (var entry in context.ChangeTracker.Entries<OperationTaskRecord>())
        {
            if (Describe(entry) is { } update)
                _pending.Add(update);
        }

        foreach (var entry in context.ChangeTracker.Entries<WorkOrder>())
        {
            if (Describe(entry) is { } update)
                _pending.Add(update);
        }

        foreach (var entry in context.ChangeTracker.Entries<ErpOutboxMessage>())
        {
            if (Describe(entry) is { } update)
                _pending.Add(update);
        }
    }

    public static LiveUpdate? Describe(EntityEntry<WorkOrder> entry)
    {
        var w = entry.Entity;
        return entry.State switch
        {
            EntityState.Added => new LiveUpdate("erp", $"Yeni iş emri: {w.OrderNo}",
                $"{w.ProductCode} {w.ProductName} · {w.LineCode} · {w.Quantity:N0} adet · teslim {w.DueDate:dd.MM.yyyy}",
                w.LineCode, LiveAudience.Everyone, "info"),
            EntityState.Modified when w.Status == WorkOrderStatus.Cancelled && entry.Property(x => x.Status).IsModified =>
                new LiveUpdate("erp", $"İş emri iptal edildi: {w.OrderNo}", $"{w.ProductCode} · {w.LineCode}",
                    w.LineCode, LiveAudience.Managers, "warning"),
            EntityState.Modified => new LiveUpdate("erp", $"İş emri güncellendi: {w.OrderNo}",
                $"{w.Quantity:N0} adet · teslim {w.DueDate:dd.MM.yyyy} · sürüm {w.Revision}", w.LineCode, LiveAudience.Managers, "info"),
            _ => null
        };
    }

    public static LiveUpdate? Describe(EntityEntry<ErpOutboxMessage> entry)
    {
        var m = entry.Entity;
        return entry.State == EntityState.Modified && m.Status == ErpOutboxStatus.Failed && entry.Property(x => x.Status).IsModified
            ? new LiveUpdate("erp", "ERP bildirimi başarısız", $"{m.IdempotencyKey} · {m.LastError}", null, LiveAudience.Managers, "danger")
            : null;
    }

    public static LiveUpdate? Describe(EntityEntry<ShiftClosureRecord> entry)
    {
        var c = entry.Entity;
        var oee = c.OeeScore.ToString("0.0", Tr);
        switch (entry.State)
        {
            case EntityState.Added:
                return new LiveUpdate("closure", $"{c.LineCode} vardiyası kapatıldı",
                    $"{c.ShiftCode} · OEE %{oee} · {c.DowntimeMinutes} dk duruş · {c.ScrapUnits} fire · kilitlendi",
                    c.LineCode, LiveAudience.Everyone, "success");

            case EntityState.Modified when entry.Property(x => x.IsLocked).IsModified:
                var wasLocked = entry.Property(x => x.IsLocked).OriginalValue;
                if (wasLocked == c.IsLocked)
                    return null;
                return c.IsLocked
                    ? new LiveUpdate("closure", $"{c.LineCode} kapanışı revize edildi",
                        $"{c.ShiftCode} · yeni OEE %{oee} · yeniden kilitlendi", c.LineCode, LiveAudience.Everyone, "success")
                    : new LiveUpdate("closure-lock", $"{c.LineCode} kapanışının kilidi açıldı",
                        $"{c.ShiftCode} · revizyon bekliyor", c.LineCode, LiveAudience.Managers, "warning");

            case EntityState.Deleted:
                return new LiveUpdate("closure-lock", $"{c.LineCode} kapanışı silindi", c.ShiftCode,
                    c.LineCode, LiveAudience.Managers, "secondary");

            default:
                return null;
        }
    }

    public static LiveUpdate? Describe(EntityEntry<OperationTaskRecord> entry)
    {
        var r = entry.Entity;
        var isLoss = r.Category is OperationRecordService.CategoryDowntime or OperationRecordService.CategoryScrap;
        var kind = isLoss ? "loss" : "task";
        var fromMachine = r.Owner == MachineSignals.Owner;
        switch (entry.State)
        {
            case EntityState.Added when fromMachine:
                return new LiveUpdate("machine", $"{r.LineCode} makinesi durdu", $"{r.Code} · {r.Title}",
                    r.LineCode, LiveAudience.Everyone, "danger");

            case EntityState.Modified when fromMachine && entry.Property(x => x.ImpactMinutesOrQty).IsModified:
                return new LiveUpdate("machine", $"{r.LineCode} makinesi yeniden çalışıyor", $"{r.Code} · {r.ImpactMinutesOrQty} dk duruş kaydedildi",
                    r.LineCode, LiveAudience.Everyone, "success");

            case EntityState.Added when r.Category == OperationRecordService.CategoryDowntime:
                return new LiveUpdate(kind, $"{r.LineCode} hattında duruş", $"{r.Code} · {r.Title} · {r.ImpactMinutesOrQty} dk",
                    r.LineCode, LiveAudience.Everyone, "danger");

            case EntityState.Added when r.Category == OperationRecordService.CategoryScrap:
                return new LiveUpdate(kind, $"{r.LineCode} hattında fire", $"{r.Code} · {r.Title} · {r.ImpactMinutesOrQty} adet",
                    r.LineCode, LiveAudience.Everyone, "warning");

            case EntityState.Added:
                return new LiveUpdate(kind, "Yeni saha görevi", $"{r.Code} · {r.Title} · {r.LineCode}",
                    r.LineCode, LiveAudience.Everyone, "info");

            case EntityState.Modified:
                // Kayıt yalnızca bir kapanışa bağlandıysa ayrıca bildirilmez: kapanış bildirimi bunu zaten anlatır.
                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToList();
                if (changed.All(n => n == nameof(OperationTaskRecord.ShiftClosureId)))
                    return null;
                return new LiveUpdate(kind, $"{r.Code} güncellendi", $"{r.Title} · {r.LineCode} · {r.Status}",
                    r.LineCode, LiveAudience.Everyone, "info");

            case EntityState.Deleted:
                return new LiveUpdate(kind, $"{r.Code} silindi", $"{r.Title} · {r.LineCode}",
                    r.LineCode, LiveAudience.Managers, "secondary");

            default:
                return null;
        }
    }

    /// <summary>Aynı türden çok sayıda olay (ör. toplu kilit açma) tek bir özet bildirime indirilir.</summary>
    public static IReadOnlyList<LiveUpdate> Summarize(IReadOnlyList<LiveUpdate> updates)
    {
        var result = new List<LiveUpdate>();
        foreach (var group in updates.GroupBy(u => (u.Kind, u.Audience)))
        {
            var items = group.ToList();
            if (items.Count <= SummaryThreshold)
            {
                result.AddRange(items);
                continue;
            }

            var lines = string.Join(", ", items.Select(i => i.LineCode).Where(l => !string.IsNullOrEmpty(l)).Distinct().OrderBy(l => l));
            var title = group.Key.Kind switch
            {
                "closure" => $"{items.Count} vardiya kapanışı kaydedildi",
                "closure-lock" => $"{items.Count} kapanışın kilidi değişti",
                "loss" => $"{items.Count} duruş / fire kaydı değişti",
                "machine" => $"{items.Count} makine durumu değişti",
                "erp" => $"{items.Count} ERP olayı",
                _ => $"{items.Count} görev değişti"
            };
            result.Add(new LiveUpdate(group.Key.Kind, title, lines.Length > 0 ? $"Hatlar: {lines}" : "Toplu işlem",
                null, group.Key.Audience, items[0].Severity));
        }
        return result;
    }
}
