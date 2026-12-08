using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Vardiya kapanış formundan gelen değerler.</summary>
public sealed record CloseShiftRequest(
    string? ShiftCode,
    string? ShiftName,
    string? LineCode,
    int PlannedUnits,
    int ProducedUnits,
    int ScrapUnits,
    int DowntimeMinutes,
    string? Notes);

/// <summary>İşlem sonucu: ekranda yeşil ya da kırmızı mesaj olarak gösterilir.</summary>
/// <param name="IsConflict">Kayıt zaten kilitli ya da eşzamanlı kapatıldı (API'de 409 Conflict).</param>
/// <param name="ClosureId">Başarılı işlemde kaydedilen kapanışın Id'si.</param>
/// <param name="IsRevision">Kilidi açılmış mevcut kayıt güncellendi (yeni kayıt değil; API'de 200 OK).</param>
public sealed record ShiftClosureResult(bool Success, string Message, bool IsConflict = false, int? ClosureId = null, bool IsRevision = false)
{
    public static ShiftClosureResult Ok(string message, int closureId, bool isRevision = false) =>
        new(true, message, ClosureId: closureId, IsRevision: isRevision);
    public static ShiftClosureResult Fail(string message) => new(false, message);
    public static ShiftClosureResult Conflict(string message) => new(false, message, IsConflict: true);
}

/// <summary>
/// Vardiya kapanışının iş kuralları. Controller'dan ayrıldı; böylece HTTP'den bağımsız olarak
/// birim testleriyle doğrulanabilir.
///
/// Kurallar:
///  • Hat, ProductionLines tablosunda aktif olmalı; adetler ve duruş süresi makul aralıkta olmalı; fire üretimi aşamaz.
///  • Planlanan adet (ideal hız) hattın tanımlı saatlik hedefinden hesaplanır; formdaki değer yalnızca hedefi
///    tanımlı olmayan eski hatlar için kullanılır.
///  • Duruş, fire ve üretim formda girildiği gibi kaydedilir; 0 gerçekten 0 demektir (görev listesinden
///    tahmin ya da tamamlama YAPILMAZ: görev kayıtlarının vardiya / tarih bağı yoktur).
///  • Bir hattın bir vardiyası yalnızca BİR kez kapatılır. Kayıt kilitliyse reddedilir; kilidi
///    açılmışsa yeni kayıt açılmaz, mevcut kayıt güncellenip yeniden kilitlenir (revizyon).
/// </summary>
public sealed class ShiftClosureService
{
    public const int ShiftMinutes = 480;

    private const string AuditModule = "Vardiya Kapanış";

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;

    public ShiftClosureService(AppDbContext db, AuditTrail audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<ShiftClosureResult> CloseShiftAsync(CloseShiftRequest request, AuditActor actor)
    {
        var validLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        var line = string.IsNullOrWhiteSpace(request.LineCode)
            ? validLines.FirstOrDefault() ?? ProductionLineCatalog.FallbackLineCode
            : ProductionLineCatalog.Normalize(request.LineCode);

        // İdeal hız formdan değil hattın ana verisinden gelir: plan adedini düşük girip OEE'yi şişirmek mümkün olmasın.
        var target = await _db.ProductionLines.AsNoTracking()
            .Where(l => l.Code == line).Select(l => l.TargetUnitsPerHour).FirstOrDefaultAsync();
        if (target > 0)
            request = request with { PlannedUnits = target * ShiftMinutes / 60 };

        var validationError = Validate(request, line, validLines);
        if (validationError is not null)
            return ShiftClosureResult.Fail(validationError);

        var code = string.IsNullOrWhiteSpace(request.ShiftCode)
            ? $"VRD-{DateTime.Now:yyyyMMdd-HHmm}"
            : request.ShiftCode.Trim().ToUpperInvariant();

        if (code.Length is < 3 or > 30)
            return ShiftClosureResult.Fail("Vardiya kodu 3 ile 30 karakter arasında olmalıdır.");

        var downtime = request.DowntimeMinutes;
        var scrap = request.ScrapUnits;
        var planned = request.PlannedUnits;
        var produced = request.ProducedUnits;
        var oee = CalculateOee(downtime, planned, produced, scrap).Oee;

        // Bir hattın bir vardiyası yalnızca bir kez kapatılır.
        var existing = await _db.ShiftClosures.FirstOrDefaultAsync(c => c.ShiftCode == code && c.LineCode == line);
        if (existing is { IsLocked: true })
            return ShiftClosureResult.Conflict($"{code} ({line}) vardiyası zaten kapatılmış ve kilitli. Düzeltme gerekiyorsa önce kaydın kilidini açın.");

        var isRevision = existing is not null;
        var record = existing ?? new ShiftClosureRecord { ShiftCode = code, LineCode = line };

        record.ShiftName = string.IsNullOrWhiteSpace(request.ShiftName) ? "Vardiya Kapanış Özeti" : request.ShiftName.Trim();
        // Revizyonda kapanış tarihi korunur: düzeltilen vardiya raporlarda kendi gününde kalır
        // (bugüne taşınmaz). Revizyonun zamanı ve yapanı denetim izinde.
        if (!isRevision)
            record.ClosedAt = DateTime.Now;
        record.ClosedBy = actor.DisplayName;
        record.PlannedUnits = planned;
        record.ProducedUnits = produced;
        record.ScrapUnits = scrap;
        record.DowntimeMinutes = downtime;
        record.OeeScore = oee;
        record.IsLocked = true;
        record.Notes = string.IsNullOrWhiteSpace(request.Notes) ? "Vardiya kapanışı onaylandı ve kilitlendi." : request.Notes.Trim();

        if (!isRevision)
            _db.ShiftClosures.Add(record);

        _audit.Add(actor, AuditModule,
            isRevision ? "Vardiya Revize Edilip Yeniden Kilitlendi" : "Vardiya Kilitlendi",
            $"{code} - {line} | OEE: %{oee} | Duruş: {downtime}dk | Fire: {scrap}");

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Veritabanındaki benzersiz index: iki kişi aynı anda aynı vardiyayı kapatmaya çalışırsa.
            return ShiftClosureResult.Conflict($"{code} ({line}) vardiyası az önce başka bir kullanıcı tarafından kapatıldı.");
        }

        return ShiftClosureResult.Ok(isRevision
            ? $"{code} ({line}) vardiyası revize edildi (OEE %{oee}) ve yeniden kilitlendi."
            : $"{code} ({line}) vardiyası OEE %{oee} ile kapatıldı ve kilitlendi.", record.Id, isRevision);
    }

    /// <summary>Tek bir 480 dakikalık vardiyanın OEE'si (formül OeeCalculator'da).</summary>
    public static OeeBreakdown CalculateOee(int downtimeMinutes, int plannedUnits, int producedUnits, int scrapUnits) =>
        OeeCalculator.Calculate(ShiftMinutes, downtimeMinutes, plannedUnits, producedUnits, scrapUnits);

    /// <summary>Form değerlerinin kontrolü. Geçerliyse null, değilse kullanıcıya gösterilecek mesaj.</summary>
    public static string? Validate(CloseShiftRequest r, string normalizedLine, IReadOnlyCollection<string> validLines)
    {
        if (!validLines.Contains(normalizedLine))
            return ProductionLineCatalog.InvalidLineMessage(normalizedLine, validLines);
        if (r.PlannedUnits is <= 0 or > 1_000_000)
            return "Planlanan üretim adedi 1 ile 1.000.000 arasında olmalıdır.";
        if (r.ProducedUnits is < 0 or > 1_000_000)
            return "Üretilen adet negatif veya 1.000.000 üzerinde olamaz.";
        if (r.ScrapUnits is < 0 or > 500_000)
            return "Fire adedi negatif veya 500.000 üzerinde olamaz.";
        if (r.ScrapUnits > r.ProducedUnits)
            return $"Fire adedi ({r.ScrapUnits}) üretilen adetten ({r.ProducedUnits}) büyük olamaz.";
        if (r.DowntimeMinutes is < 0 or > ShiftMinutes)
            return $"Duruş süresi tek vardiya sınırına uygun olarak 0 ile {ShiftMinutes} dakika arasında olmalıdır.";
        return null;
    }
}
