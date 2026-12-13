using System.Globalization;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Makineden gelen durum değişikliklerini duruş kaydına çevirir (iş kuralları burada, testli):
///  • Çalışan makine durursa: o hat için otomatik bir duruş kaydı açılır ("Kalıp sıkışması (makine)", 0 dk).
///  • Makine yeniden çalışırsa: açık kaydın süresi gerçek duruş süresiyle (dakika, yukarı yuvarlanır) yazılır
///    ve kayıt "Kapandı" olur (olay bitti; açık iş listesini makine olaylarıyla doldurmaz).
///  • Duruş vardiya sınırını aşarsa kayıt sınırda kapanır ve devam kaydı açılır: her vardiya kendi dakikasını alır.
///  • Aynı duruş için iki kayıt açılmaz; uygulama yeniden başlarsa yarım kalan kayıt bulunup tamamlanır.
///  • Kayıt kilitli bir vardiya kapanışına bağlandıysa süre değiştirilmez (kilit kuralı makine için de geçerli).
///  • Pasif ya da tanımsız hattın sinyali yok sayılır.
/// Kayıtlar "Makine (OPC-UA)" sorumlusuyla ve denetim izine yazılır; canlı ekran bildirimi kendiliğinden gider.
/// </summary>
public sealed class MachineDowntimeRecorder(AppDbContext db, AuditTrail audit, MachineStateStore store, TimeProvider clock,
    ILogger<MachineDowntimeRecorder> logger)
{
    public static readonly AuditActor Actor = new(MachineSignals.Owner, "Otomatik veri toplama");
    private const string AuditModule = "Duruş / Fire";

    /// <summary>Okunan durumları uygular; açılan / kapanan kayıt sayısını döndürür.</summary>
    public async Task<int> ApplyAsync(IReadOnlyList<MachineSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNowDateTime();
        var activeLines = await db.ProductionLines.AsNoTracking().Where(l => l.IsActive).Select(l => l.Code).ToListAsync(cancellationToken);
        var shiftStart = ShiftCalendar.Containing(now).StartUtc;
        var changes = 0;

        foreach (var snapshot in snapshots)
        {
            var previous = store.Update(snapshot, now);
            if (!activeLines.Contains(snapshot.LineCode, StringComparer.OrdinalIgnoreCase))
                continue;
            var newShift = previous is { Running: false } && previous.UpdatedAtUtc < shiftStart;
            if (previous is not null && previous.Running == snapshot.Running && !newShift)
                continue; // durum değişmedi, vardiya da aynı

            var open = await OpenRecordAsync(snapshot.LineCode, cancellationToken);

            // Duruş vardiya sınırlarını aştıysa (uzun kesinti dahil) her vardiyaya ayrı kayıt: hiçbiri vardiyasından uzun olmaz.
            var until = snapshot.Running ? store.Get(snapshot.LineCode)!.SinceUtc : now;
            while (open is not null && ShiftCalendar.Containing(open.OccurredAt).EndUtc is var boundary && boundary < until
                   && Close(open, boundary, now))
            {
                open = Open(snapshot, boundary, continuedReason: open.Title);
                changes++;
            }

            if (!snapshot.Running && open is null)
            {
                if (previous is { Running: false })
                    continue; // süren duruşun kaydı yok (ör. kayıt silindi): yeniden açılmaz
                Open(snapshot, store.Get(snapshot.LineCode)!.SinceUtc);
                changes++;
            }
            else if (snapshot.Running && open is not null && Close(open, store.Get(snapshot.LineCode)!.SinceUtc, now))
            {
                changes++;
            }
        }

        if (changes > 0)
            await db.SaveChangesAsync(cancellationToken);
        return changes;
    }

    /// <summary>Hattın süresi henüz yazılmamış (makine hâlâ duruşta) otomatik kaydı.</summary>
    private Task<OperationTaskRecord?> OpenRecordAsync(string line, CancellationToken cancellationToken) =>
        db.OperationTaskRecords
            .Where(r => r.LineCode == line && r.Owner == MachineSignals.Owner
                        && r.Category == OperationRecordService.CategoryDowntime && r.ImpactMinutesOrQty == 0
                        && r.ShiftClosureId == null) // kilitli kalmış eski kayıt sonraki duruşları yutmasın
            .OrderByDescending(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);

    // continuedReason: vardiya sınırında bölünen kaydın başlığı; devam kaydı aynı nedeni taşır.
    private OperationTaskRecord Open(MachineSnapshot snapshot, DateTime nowUtc, string? continuedReason = null)
    {
        var reason = MachineSignals.ReasonText(snapshot.StopReason);
        // Devam kaydı gün de taşır: aynı sınır saati her gün yinelenir.
        var baseCode = $"MKN-{snapshot.LineCode.Replace("-", string.Empty)}-{FactoryTime.ToFactoryLocal(nowUtc).ToString(continuedReason is null ? "yyMMddHHmmss" : "yyMMddHH", CultureInfo.InvariantCulture)}";
        var code = baseCode;
        for (var n = 2; db.OperationTaskRecords.Local.Any(r => r.Code == code) || db.OperationTaskRecords.Any(r => r.Code == code); n++)
            code = $"{baseCode}~{n}"; // aynı saniyede ikinci duruş
        var record = new OperationTaskRecord
        {
            Code = code,
            Category = OperationRecordService.CategoryDowntime,
            Title = continuedReason is null ? $"{reason} (makine)"
                : continuedReason.Replace(MachineSignals.ContinuationSuffix, string.Empty) + MachineSignals.ContinuationSuffix,
            LineCode = snapshot.LineCode,
            ImpactMinutesOrQty = 0,
            Owner = MachineSignals.Owner,
            Status = "Açık",
            CreatedAt = nowUtc,
            OccurredAt = nowUtc
        };
        db.OperationTaskRecords.Add(record);
        audit.Add(Actor, AuditModule, "Makine Duruşu Açıldı",
            $"{record.Code} ({record.LineCode}) | Neden: {reason} (kod {snapshot.StopReason}) | Sayaç: {snapshot.ProducedCount}");
        return record;
    }

    private bool Close(OperationTaskRecord record, DateTime endUtc, DateTime nowUtc)
    {
        if (record.ShiftClosureId is not null)
        {
            // Duruş sürerken vardiya kapatılıp kilitlendi: kilitli veri makine tarafından da değiştirilmez.
            logger.LogWarning("{Code} kilitli bir kapanışa bağlı; makine süresi yazılmadı", record.Code);
            return false;
        }

        // Başlangıçtan önceye düşen bitiş damgası tutarsızdır: sunucu zamanı kullanılır.
        var end = endUtc >= record.OccurredAt ? endUtc : nowUtc;
        var minutes = Math.Max(1, (int)Math.Ceiling((end - record.OccurredAt).TotalMinutes));
        record.ImpactMinutesOrQty = minutes;
        record.Status = "Kapandı";
        audit.Add(Actor, AuditModule, "Makine Duruşu Kapandı", $"{record.Code} ({record.LineCode}) | Süre: {minutes} dk");
        return true;
    }
}
