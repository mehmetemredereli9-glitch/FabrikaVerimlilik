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
    string? Notes,
    DateOnly? ShiftDate = null,
    int? ShiftNo = null,
    int? Revision = null,
    int? BreakMinutes = null,          // boşsa vardiya takvimindeki mola
    int? PlannedStopMinutes = null);   // boşsa sabit planlı duruş + "Planlı" sınıfındaki duruş kayıtları

/// <summary>
/// Kapanış formuna önerilen kayıplar: aynı hat ve vardiya saatlerinde açılmış, henüz başka bir kapanışa
/// bağlanmamış duruş / fire kayıtlarının toplamı.
/// </summary>
public sealed record ShiftLossSuggestion(
    ShiftWindow Window,
    string LineCode,
    int DowntimeMinutes,
    int ScrapUnits,
    IReadOnlyList<OperationTaskRecord> Records,
    int PlannedStopMinutes = 0);

/// <summary>İşlem sonucu: ekranda yeşil ya da kırmızı mesaj olarak gösterilir.</summary>
/// <param name="Success">İşlem başarılı mı.</param>
/// <param name="Message">Kullanıcıya gösterilecek mesaj.</param>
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
///  • Planlanan üretim süresi = vardiya süresi (480 dk) − mola − planlı duruş (ShiftTimeOptions + "Planlı" kayıtlar).
///  • Planlanan adet (ideal hız) iş emrindeki ideal çevrim süresinden, o yoksa hattın saatlik hedefinden planlanan
///    üretim süresi için hesaplanır; formdaki değer yalnızca ikisi de tanımsızsa kullanılır.
///  • Vardiya, fabrika takvimindeki gün + vardiya numarasıyla seçilir (ShiftCalendar); kod bundan üretilir
///    (VRD-20261209-3). Henüz başlamamış bir vardiya kapatılamaz.
///  • Duruş ve fire formda girildiği gibi kaydedilir. Form, aynı hat + vardiya saatlerindeki bağsız duruş / fire
///    kayıtlarının toplamını ÖNERİR (SuggestAsync); kayıtlar kapanışa bağlanır ve bir kayıp iki vardiyada sayılamaz.
///    Mühendisin girdiği değer öneriden farklıysa fark denetim izine yazılır (ör. kayda girmemiş mikro duruşlar).
///  • Bir hattın bir vardiyası yalnızca BİR kez kapatılır. Kayıt kilitliyse reddedilir; kilidi
///    açılmışsa yeni kayıt açılmaz, mevcut kayıt güncellenip yeniden kilitlenir (revizyon) ve bağlar yenilenir.
/// </summary>
public sealed class ShiftClosureService
{
    public const int ShiftMinutes = ShiftCalendar.ShiftMinutes;

    private const string AuditModule = "Vardiya Kapanış";

    /// <summary>Okunan sürüm eskimiş: kayıt bu arada başka bir istekle değişti.</summary>
    public const string StaleMessage =
        "Bu kapanış siz düzenlerken başka biri tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.";

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;
    private readonly AppMetrics? _metrics;
    private readonly ShiftTimeOptions _shiftTime;

    public ShiftClosureService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null, AppMetrics? metrics = null,
        ShiftTimeOptions? shiftTime = null)
    {
        _shiftTime = shiftTime ?? new ShiftTimeOptions();
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
        _metrics = metrics;
    }

    public async Task<ShiftClosureResult> CloseShiftAsync(CloseShiftRequest request, AuditActor actor)
    {
        var result = await CloseShiftCoreAsync(request, actor);
        _metrics?.ShiftClosure(ProductionLineCatalog.Normalize(request.LineCode),
            result.Success ? (result.IsRevision ? "revised" : "closed") : result.IsConflict ? "conflict" : "rejected");
        return result;
    }

    private async Task<ShiftClosureResult> CloseShiftCoreAsync(CloseShiftRequest request, AuditActor actor)
    {
        var validLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        var line = string.IsNullOrWhiteSpace(request.LineCode)
            ? validLines.FirstOrDefault() ?? ProductionLineCatalog.FallbackLineCode
            : ProductionLineCatalog.Normalize(request.LineCode);

        // Vardiyadan bağımsız kontroller önce; planlanan adet ve süre aşağıda hesaplanıp yeniden doğrulanır.
        if (Validate(request with { PlannedUnits = 1 }, line, validLines) is { } inputError)
            return ShiftClosureResult.Fail(inputError);

        // --- Hangi vardiya? ---
        ShiftWindow window;
        bool explicitWindow;
        string code;
        if (request.ShiftDate is not null || request.ShiftNo is not null)
        {
            if (request.ShiftDate is not { } date || request.ShiftNo is not { } no || !ShiftCalendar.IsValid(no))
                return ShiftClosureResult.Fail("Vardiya günü ve vardiya (1, 2 ya da 3) birlikte seçilmelidir.");
            window = ShiftCalendar.Of(date, no);
            explicitWindow = true;
            code = window.Code; // kod her zaman gün + vardiyadan üretilir; aynı vardiya iki farklı kodla kapatılamaz
        }
        else if (ShiftCalendar.TryParseCode(request.ShiftCode, out var parsed))
        {
            window = parsed;
            explicitWindow = true;
            code = window.Code;
        }
        else
        {
            // Serbest kodlu eski API çağrıları: en son biten (ya da 1 saat içinde bitecek) vardiyaya yazılır.
            window = ShiftCalendar.ToClose(_clock.UtcNowDateTime());
            explicitWindow = false;
            code = string.IsNullOrWhiteSpace(request.ShiftCode) ? window.Code : request.ShiftCode.Trim().ToUpperInvariant();
        }

        if (code.Length is < 3 or > 30)
            return ShiftClosureResult.Fail("Vardiya kodu 3 ile 30 karakter arasında olmalıdır.");
        if (window.StartUtc > _clock.UtcNowDateTime())
            return ShiftClosureResult.Fail($"{window.Date:dd.MM.yyyy} {window.Name} henüz başlamadı; başlamamış vardiya kapatılamaz.");

        // Bir hattın bir vardiyası yalnızca bir kez kapatılır.
        var existing = await _db.ShiftClosures.FirstOrDefaultAsync(c => c.ShiftCode == code && c.LineCode == line);
        if (existing is { IsLocked: true })
            return ShiftClosureResult.Conflict($"{code} ({line}) vardiyası zaten kapatılmış ve kilitli. Düzeltme gerekiyorsa önce kaydın kilidini açın.");

        // Revizyon, okunan sürümü taşımak zorunda: eksik ya da eski sürümle başkasının düzeltmesi ezilmez.
        if (existing is not null && request.Revision != existing.Revision)
            return ShiftClosureResult.Conflict(StaleMessage);

        // Aynı vardiya eski bir sürümde başka bir kodla kapatılmış olabilir.
        if (existing is null && explicitWindow)
        {
            var sameShift = await _db.ShiftClosures.AsNoTracking()
                .Where(c => c.LineCode == line && c.ShiftDate == window.Date && c.ShiftNo == window.ShiftNo)
                .Select(c => c.ShiftCode).FirstOrDefaultAsync();
            if (sameShift is not null)
                return ShiftClosureResult.Conflict($"{window.Date:dd.MM.yyyy} {window.Name} ({line}) zaten {sameShift} koduyla kapatılmış.");
        }

        var isRevision = existing is not null;
        // Vardiyanın duruş / fire kayıtları (revizyonda kendi bağlı kayıtları dahil).
        var suggestion = await SuggestAsync(line,
            existing is { ShiftNo: not 0 } ? ShiftCalendar.Of(existing.ShiftDate, existing.ShiftNo) : window, existing?.Id);

        // ERP: vardiyada hattın sıradaki açık iş emri üretilmiştir; revizyonda bağ korunur.
        var order = existing is null
            ? (await WorkOrderService.ActiveForLineAsync(_db, line))?.Order
            : await _db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.OrderNo == existing.WorkOrderNo);

        var breakMinutes = request.BreakMinutes ?? existing?.BreakMinutes ?? _shiftTime.BreakMinutes;
        var plannedStop = request.PlannedStopMinutes ?? _shiftTime.PlannedStopMinutes + suggestion.PlannedStopMinutes;
        if (breakMinutes is < 0 or > ShiftMinutes || plannedStop is < 0 or > ShiftMinutes || breakMinutes + plannedStop >= ShiftMinutes)
            return ShiftClosureResult.Fail($"Mola ({breakMinutes} dk) ve planlı duruş ({plannedStop} dk) negatif olamaz ve toplamı {ShiftMinutes} dakikadan az olmalıdır.");
        var plannedMinutes = ShiftMinutes - breakMinutes - plannedStop;

        // İdeal hız formdan değil ana veriden gelir: plan adedini düşük girip OEE'yi şişirmek mümkün olmasın.
        var target = await _db.ProductionLines.AsNoTracking()
            .Where(l => l.Code == line).Select(l => l.TargetUnitsPerHour).FirstOrDefaultAsync();
        if (order?.IdealCycleSeconds is > 0 and var cycle)
            request = request with { PlannedUnits = (int)Math.Min(int.MaxValue, plannedMinutes * 60 / cycle) };
        else if (target > 0)
            request = request with { PlannedUnits = target * plannedMinutes / 60 };

        var validationError = Validate(request, line, validLines, plannedMinutes);
        if (validationError is not null)
            return ShiftClosureResult.Fail(validationError);

        var downtime = request.DowntimeMinutes;
        var scrap = request.ScrapUnits;
        var planned = request.PlannedUnits;
        var produced = request.ProducedUnits;
        var breakdown = OeeCalculator.Calculate(plannedMinutes, downtime, planned, produced, scrap);
        var oee = breakdown.Oee;
        var record = existing ?? new ShiftClosureRecord { ShiftCode = code, LineCode = line };
        var before = isRevision
            ? $" | Önceki: OEE %{record.OeeScore}, Üretim {record.ProducedUnits}, Duruş {record.DowntimeMinutes}dk, Fire {record.ScrapUnits}"
            : string.Empty;

        // Revizyonda vardiyanın günü ve kapanış anı korunur: düzeltilen vardiya raporlarda kendi gününde kalır.
        // Revizyonun zamanı ve yapanı denetim izinde.
        if (!isRevision)
        {
            record.ShiftDate = window.Date;
            record.ShiftNo = window.ShiftNo;
            record.ClosedAt = _clock.UtcNowDateTime();

            record.WorkOrderNo = order?.OrderNo; // iyi adet bu iş emrine sayılır
        }
        else if (record.ShiftNo == 0)
        {
            record.ShiftDate = window.Date; // eski sürümden kalan, vardiyası bilinmeyen kayıt
            record.ShiftNo = window.ShiftNo;
        }
        var recordWindow = ShiftCalendar.Of(record.ShiftDate, record.ShiftNo);

        record.ShiftName = explicitWindow || string.IsNullOrWhiteSpace(request.ShiftName)
            ? recordWindow.Name
            : request.ShiftName.Trim();
        record.ClosedBy = actor.DisplayName;
        record.PlannedUnits = planned;
        record.ProducedUnits = produced;
        record.ScrapUnits = scrap;
        record.DowntimeMinutes = downtime;
        record.BreakMinutes = breakMinutes;
        record.PlannedStopMinutes = plannedStop;
        record.OeeScore = oee;
        record.IsLocked = true;
        record.Notes = string.IsNullOrWhiteSpace(request.Notes) ? "Vardiya kapanışı onaylandı ve kilitlendi." : request.Notes.Trim();

        if (!isRevision)
            _db.ShiftClosures.Add(record);

        // Vardiyanın bağsız duruş / fire kayıtları bu kapanışa bağlanır (revizyonda bağlar yeniden kurulur).
        var suggestedIds = suggestion.Records.Select(r => r.Id).ToList();
        if (existing is not null)
        {
            var stale = await _db.OperationTaskRecords.Where(r => r.ShiftClosureId == existing.Id).ToListAsync();
            foreach (var r in stale.Where(r => !suggestedIds.Contains(r.Id)))
                r.ShiftClosureId = null;
        }
        var linked = new List<string>();
        foreach (var r in await _db.OperationTaskRecords.Where(r => suggestedIds.Contains(r.Id)).OrderBy(r => r.Id).ToListAsync())
        {
            r.ShiftClosure = record;
            linked.Add(r.Code);
        }

        var differs = downtime != suggestion.DowntimeMinutes || scrap != suggestion.ScrapUnits ||
                      plannedStop != _shiftTime.PlannedStopMinutes + suggestion.PlannedStopMinutes;
        var sourceNote = linked.Count == 0
            ? " | Vardiyada duruş / fire kaydı yok"
            : $" | Kayıtlardan: Duruş {suggestion.DowntimeMinutes}dk, Fire {suggestion.ScrapUnits} ({string.Join(", ", linked)})" +
              (differs ? " | GİRİLEN DEĞER KAYITLARDAN FARKLI" : string.Empty);

        _audit.Add(actor, AuditModule,
            isRevision ? "Vardiya Revize Edilip Yeniden Kilitlendi" : "Vardiya Kilitlendi",
            $"{code} - {line} | OEE: %{oee} | Üretim: {produced} | Duruş: {downtime}dk | Fire: {scrap}" +
            $" | Mola: {breakMinutes}dk | Planlı duruş: {plannedStop}dk" +
            (breakdown.Suspect ? $" | VERİ ŞÜPHELİ: performans %{breakdown.Performance}" : string.Empty) +
            (record.WorkOrderNo is null ? string.Empty : $" | İş emri: {record.WorkOrderNo}") + $"{before}{sourceNote}");

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return ShiftClosureResult.Conflict(StaleMessage);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            _db.ChangeTracker.Clear(); // başarısız kaydın izi bu context'te kalmasın
            // ERP teyit kuyruğu: aynı vardiya aynı anda iki kez revize edildi, iki teyit aynı sıra numarasını aldı.
            if (DbErrors.IsUniqueViolationOn(ex, "ErpOutbox"))
                return ShiftClosureResult.Conflict(
                    $"{code} ({line}) vardiyası aynı anda başka bir işlemle de güncellendi; ERP teyidinin sırası korunsun diye kaydedilmedi. Sayfayı yenileyip tekrar deneyin.");
            // Veritabanındaki benzersiz index: iki kişi aynı anda aynı vardiyayı kapatmaya çalışırsa.
            return ShiftClosureResult.Conflict($"{code} ({line}) vardiyası az önce başka bir kullanıcı tarafından kapatıldı.");
        }

        _metrics?.ClosureOee(line, oee);
        var linkNote = linked.Count > 0 ? $" {linked.Count} duruş / fire kaydı bu kapanışa bağlandı." : string.Empty;
        return ShiftClosureResult.Ok((isRevision
            ? $"{code} ({line}) vardiyası revize edildi (OEE %{oee}) ve yeniden kilitlendi."
            : $"{code} ({line}) vardiyası OEE %{oee} ile kapatıldı ve kilitlendi.") + linkNote +
            (breakdown.Suspect ? $" UYARI: performans %{breakdown.Performance}; ideal hız ya da üretim adedi hatalı olabilir." : string.Empty),
            record.Id, isRevision);
    }

    private async Task<bool> TrySaveAsync()
    {
        try
        {
            await _db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Kilit açma gerekçesinin en kısa uzunluğu: "düzeltme" gibi tek kelimelik gerekçeler kabul edilmez.</summary>
    public const int MinUnlockReasonLength = 10;

    /// <summary>Kilit açma gerekçesi geçerliyse null, değilse kullanıcıya gösterilecek mesaj.</summary>
    public static string? ValidateUnlockReason(string? reason) =>
        (reason?.Trim().Length ?? 0) < MinUnlockReasonLength
            ? $"Kilidi açmak için en az {MinUnlockReasonLength} karakterlik bir gerekçe yazın (ör. \"Fire adedi yanlış girilmiş, kalite raporu ile düzeltilecek\")."
            : null;

    /// <summary>
    /// Tek bir kapanışı kilitler ya da kilidini açar. Kilit açmak gerekçe ister: kim, ne zaman, neden açtı denetim
    /// izinde kalır. Kilit açılınca kapanış raporlardan düşer; aynı vardiya yeniden kapatılınca revizyon olarak
    /// kilitlenir ve önceki / yeni değerler denetim izine yazılır.
    /// </summary>
    public async Task<ShiftClosureResult> SetLockAsync(int id, bool locked, string? reason, AuditActor actor)
    {
        var item = await _db.ShiftClosures.FirstOrDefaultAsync(c => c.Id == id);
        if (item is null)
            return ShiftClosureResult.Fail($"#{id} numaralı vardiya kapanış kaydı bulunamadı.");
        if (item.IsLocked == locked)
            return ShiftClosureResult.Fail($"{item.ShiftCode} ({item.LineCode}) zaten {(locked ? "kilitli" : "açık")}.");

        if (!locked && ValidateUnlockReason(reason) is { } error)
            return ShiftClosureResult.Fail(error);

        item.IsLocked = locked;
        _audit.Add(actor, AuditModule, locked ? "Vardiya Kilitlendi" : "Vardiya Kilidi Açıldı",
            locked
                ? $"{item.ShiftCode} ({item.LineCode})"
                : $"{item.ShiftCode} ({item.LineCode}) | Gerekçe: {reason!.Trim()} | Kayıtlı değerler: OEE %{item.OeeScore} | Duruş: {item.DowntimeMinutes}dk | Fire: {item.ScrapUnits}");
        if (!await TrySaveAsync())
            return ShiftClosureResult.Conflict(StaleMessage);

        return ShiftClosureResult.Ok(locked
            ? $"{item.ShiftCode} ({item.LineCode}) vardiyası yeniden kilitlendi."
            : $"{item.ShiftCode} ({item.LineCode}) vardiya kilidi açıldı; gerekçe denetim izine yazıldı. Düzeltmeden sonra vardiyayı yeniden kapatın.", item.Id);
    }

    /// <summary>
    /// Toplu kilitleme / kilit açma. Kapsam: seçili kayıtlar, yoksa bir hat, yoksa tümü. <paramref name="mode"/>:
    /// "lock", "unlock" ya da "toggle" (hepsi kilitliyse aç, değilse kilitle). Kilit açma, tek kayıttaki gibi gerekçe
    /// ister; toplu işlem tek tek açmaktan daha az denetlenebilir olmamalı.
    /// </summary>
    public async Task<ShiftClosureResult> SetLocksAsync(string? mode, IReadOnlyCollection<int>? selectedIds, string? line,
        string? reason, AuditActor actor)
    {
        var normalizedMode = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedMode is not ("lock" or "unlock" or "toggle"))
            return ShiftClosureResult.Fail("Geçersiz toplu işlem."); // eskiden bilinmeyen her değer "kilit aç" sayılıyordu

        var query = _db.ShiftClosures.AsQueryable();
        var scope = "tüm kayıtlar";
        if (selectedIds is { Count: > 0 })
        {
            var ids = selectedIds.ToList();
            query = query.Where(x => ids.Contains(x.Id));
            scope = $"{ids.Count} seçili kayıt";
        }
        else if (!ListFilter.IsAll(line))
        {
            var lineCode = ProductionLineCatalog.Normalize(line);
            query = query.Where(x => x.LineCode == lineCode);
            scope = $"{lineCode} hattı";
        }

        var records = await query.ToListAsync();
        var targetLock = normalizedMode switch
        {
            "lock" => true,
            "unlock" => false,
            _ => !(records.Count > 0 && records.All(x => x.IsLocked))
        };

        if (!targetLock && ValidateUnlockReason(reason) is { } reasonError)
            return ShiftClosureResult.Fail(reasonError);

        var changed = records.Where(r => r.IsLocked != targetLock).ToList();
        foreach (var record in changed)
            record.IsLocked = targetLock;

        if (changed.Count > 0)
        {
            var codes = string.Join(", ", changed.Take(20).Select(r => $"{r.ShiftCode} ({r.LineCode})"));
            _audit.Add(actor, AuditModule, targetLock ? "Toplu Kilitleme" : "Toplu Kilit Açma",
                $"Kapsam: {scope} | {changed.Count} kayıt: {codes}{(changed.Count > 20 ? ", ..." : "")}" +
                (targetLock ? string.Empty : $" | Gerekçe: {reason!.Trim()}"));
            if (!await TrySaveAsync())
                return ShiftClosureResult.Conflict(StaleMessage);
        }

        return ShiftClosureResult.Ok(targetLock
            ? $"{changed.Count} vardiya kapanış kaydı kilitlendi."
            : $"{changed.Count} vardiya kapanış kaydının kilidi açıldı; gerekçe denetim izine yazıldı.", 0);
    }

    /// <summary>
    /// Kapanış formunun önerisi: hattın bu vardiya saatlerinde açılmış, başka bir kapanışa bağlı olmayan duruş ve
    /// fire kayıtları. <paramref name="ownClosureId"/> revizyonda kapanışın kendi bağlı kayıtlarını da dahil eder.
    /// </summary>
    public async Task<ShiftLossSuggestion> SuggestAsync(string lineCode, ShiftWindow window, int? ownClosureId = null)
    {
        var line = ProductionLineCatalog.Normalize(lineCode);
        var candidates = await _db.OperationTaskRecords.AsNoTracking()
            .Where(r => r.LineCode == line && r.OccurredAt >= window.StartUtc && r.OccurredAt < window.EndUtc)
            .Where(r => r.ShiftClosureId == null || r.ShiftClosureId == ownClosureId)
            // Süren makine duruşu (süresi henüz yok) kapanışa bağlanmaz: kilitlenirse süresi hiç yazılamaz.
            .Where(r => r.Owner != MachineSignals.Owner || r.ImpactMinutesOrQty != 0)
            .OrderBy(r => r.OccurredAt).ThenBy(r => r.Id)
            .ToListAsync();

        var stops = candidates.Where(r => IsCategory(r, OperationRecordService.CategoryDowntime)).ToList();
        var downtime = stops.Where(r => r.LossClass != LossClasses.Planned).ToList();
        var scrap = candidates.Where(r => IsCategory(r, OperationRecordService.CategoryScrap)).ToList();
        return new ShiftLossSuggestion(window, line,
            downtime.Sum(r => Math.Max(0, r.ImpactMinutesOrQty)),
            scrap.Sum(r => Math.Max(0, r.ImpactMinutesOrQty)),
            stops.Concat(scrap).OrderBy(r => r.OccurredAt).ThenBy(r => r.Id).ToList(),
            stops.Where(r => r.LossClass == LossClasses.Planned).Sum(r => Math.Max(0, r.ImpactMinutesOrQty)));
    }

    private static bool IsCategory(OperationTaskRecord r, string category) =>
        ListFilter.Normalize(r.Category) == ListFilter.Normalize(category);

    /// <summary>Kayıtlı bir kapanışın OEE'si (formül OeeCalculator'da).</summary>
    public static OeeBreakdown CalculateOee(ShiftClosureRecord c) =>
        OeeCalculator.Calculate(c.PlannedMinutes, c.DowntimeMinutes, c.PlannedUnits, c.ProducedUnits, c.ScrapUnits);

    /// <summary>Molasız, planlı duruşsuz 480 dakikalık vardiyanın OEE'si.</summary>
    public static OeeBreakdown CalculateOee(int downtimeMinutes, int plannedUnits, int producedUnits, int scrapUnits) =>
        OeeCalculator.Calculate(ShiftMinutes, downtimeMinutes, plannedUnits, producedUnits, scrapUnits);

    /// <summary>Form değerlerinin kontrolü. Geçerliyse null, değilse kullanıcıya gösterilecek mesaj.</summary>
    public static string? Validate(CloseShiftRequest r, string normalizedLine, IReadOnlyCollection<string> validLines,
        int plannedMinutes = ShiftMinutes)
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
        if (r.DowntimeMinutes < 0 || r.DowntimeMinutes > plannedMinutes)
            return $"Duruş süresi planlanan üretim süresine uygun olarak 0 ile {plannedMinutes} dakika arasında olmalıdır.";
        return null;
    }
}
