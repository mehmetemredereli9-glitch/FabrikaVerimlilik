using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Vardiya sonu kapanış, OEE kilidi ve revizyon kontrolü. İş kuralları ShiftClosureService içinde.</summary>
[Route("Portal/[action]")]
public sealed class ShiftClosuresController : PortalDbControllerBase
{
    private readonly ShiftClosureService _shiftClosures;
    private readonly DatabaseBackupService _backup;

    private readonly ShiftTimeOptions _shiftTime;

    public ShiftClosuresController(AppDbContext db, AuditTrail audit, ShiftClosureService shiftClosures, DatabaseBackupService backup,
        ShiftTimeOptions shiftTime)
        : base(db, audit)
    {
        _shiftTime = shiftTime;
        _shiftClosures = shiftClosures;
        _backup = backup;
    }

    /// <summary>
    /// Ekranın ve CSV'nin ortak sorgusu. Sıra: vardiyanın günü ve gün içindeki sırası (gece, gündüz, akşam),
    /// en yeni üstte. Sıra ifadesi ShiftReportService.ShiftOrder'ın SQL'e çevrilebilen hâlidir.
    /// </summary>
    private IQueryable<ShiftClosureRecord> FilteredClosures(string? search, string? line, string? lockState,
        DateOnly? from = null, DateOnly? to = null, int? shift = null)
    {
        var query = _db.ShiftClosures.AsNoTracking()
            .SearchByKey(search, x => x.SearchKey) // ShiftCode, ShiftName, ClosedBy, Notes
            .WhereKey(line, x => x.LineKey);
        if (!string.IsNullOrWhiteSpace(lockState) && !IsAll(lockState))
        {
            var ls = Normalize(lockState);
            if (ls == "kilitli") query = query.Where(x => x.IsLocked);
            else if (ls == "açık" || ls == "acik") query = query.Where(x => !x.IsLocked);
        }

        if (from is { } first) query = query.Where(x => x.ShiftDate >= first);
        if (to is { } last) query = query.Where(x => x.ShiftDate <= last);
        if (shift is { } no && ShiftCalendar.IsValid(no)) query = query.Where(x => x.ShiftNo == no);

        return query.OrderByDescending(x => x.ShiftDate)
            .ThenByDescending(x => x.ShiftNo == 3 ? 0 : x.ShiftNo == 1 ? 1 : x.ShiftNo == 2 ? 2 : -1)
            .ThenByDescending(x => x.Id);
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ShiftClosures(string? search, string? line, string? lockState,
        DateOnly? from, DateOnly? to, int? shift, CancellationToken cancellationToken, int page = 1)
    {
        var activeLines = await ProductionLineCatalog.ActiveCodesAsync(_db, cancellationToken);
        var lines = activeLines
            .Concat(await _db.ShiftClosures.Select(x => x.LineCode).Distinct().ToListAsync(cancellationToken)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();
        var (items, pager) = await FilteredClosures(search, line, lockState, from, to, shift).ToPageAsync(page, cancellationToken);

        var duplicateCount = User.IsInRole(AppRoles.Admin)
            ? await DatabaseMaintenance.CountDuplicateShiftClosuresAsync(_db, cancellationToken)
            : 0;
        var oeeTarget = await OeeTarget.LoadAsync(_db, HttpContext.RequestAborted);
        var ids = items.Select(x => x.Id).ToList();

        // Her kapanışa bağlı duruş / fire kaydı sayısı (listede "3 kayıt" rozeti).
        var linkedCounts = await _db.OperationTaskRecords.AsNoTracking()
            .Where(r => r.ShiftClosureId != null && ids.Contains(r.ShiftClosureId.Value))
            .GroupBy(r => r.ShiftClosureId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key!.Value, x => x.Count, cancellationToken);

        // Form varsayılanı: bitmiş (ya da 1 saat içinde bitecek) en son vardiya ve o vardiyanın kayıt önerisi.
        var window = ShiftCalendar.ToClose(this.Clock().UtcNowDateTime());
        var firstLine = activeLines.FirstOrDefault();
        return View(new ShiftClosuresViewModel
        {
            Items = items,
            Pager = pager,
            Search = search ?? string.Empty,
            Line = string.IsNullOrWhiteSpace(line) ? "Tümü" : line.Trim(),
            LockState = string.IsNullOrWhiteSpace(lockState) ? "Tümü" : lockState.Trim(),
            Lines = lines,
            ActiveLines = activeLines,
            DuplicateClosureCount = duplicateCount,
            OeeTarget = oeeTarget,
            LinkedCounts = linkedCounts,
            DefaultWindow = window,
            DefaultSuggestion = firstLine is null ? null : await _shiftClosures.SuggestAsync(firstLine, window)
        });
    }

    /// <summary>
    /// Kapanış formunun önerisi (JSON): seçilen hat ve vardiyanın saatlerinde açılmış, henüz bir kapanışa bağlı olmayan
    /// duruş / fire kayıtları ve toplamları. Form bu değerlerle doldurulur; mühendis gerekirse değiştirir.
    /// </summary>
    [HttpGet]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ShiftClosureSuggestion(string? line, DateOnly? date, int? shift, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(line) || date is null || shift is not { } no || !ShiftCalendar.IsValid(no))
            return BadRequest(new { error = "Hat, gün ve vardiya (1, 2 ya da 3) gereklidir." });

        var window = ShiftCalendar.Of(date.Value, no);
        var lineCode = ProductionLineCatalog.Normalize(line);
        var closedAs = await _db.ShiftClosures.AsNoTracking()
            .Where(c => c.LineCode == lineCode && (c.ShiftCode == window.Code || (c.ShiftDate == window.Date && c.ShiftNo == window.ShiftNo)))
            .Select(c => new { c.ShiftCode, c.IsLocked, c.Id, c.Revision })
            .FirstOrDefaultAsync(cancellationToken);
        var s = await _shiftClosures.SuggestAsync(lineCode, window, closedAs?.Id);
        // Yeni kapanış hattın sıradaki açık iş emrine sayılır (ERP); formda bilgi olarak gösterilir.
        var workOrder = closedAs is null ? await WorkOrderService.ActiveForLineAsync(_db, lineCode) : null;

        return Json(new
        {
            code = window.Code,
            name = window.Name,
            start = window.StartUtc.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm"),
            end = window.EndUtc.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm"),
            notStarted = window.StartUtc > this.Clock().UtcNowDateTime(),
            closedAs = closedAs?.ShiftCode,
            closedLocked = closedAs?.IsLocked ?? false,
            revision = closedAs?.Revision,
            downtimeMinutes = s.DowntimeMinutes,
            breakMinutes = _shiftTime.BreakMinutes,
            plannedStopMinutes = _shiftTime.PlannedStopMinutes + s.PlannedStopMinutes,
            scrapUnits = s.ScrapUnits,
            workOrder = workOrder is null ? null : new
            {
                no = workOrder.Order.OrderNo,
                product = $"{workOrder.Order.ProductCode} {workOrder.Order.ProductName}".Trim(),
                quantity = workOrder.Order.Quantity,
                good = workOrder.GoodQuantity,
                remaining = workOrder.Remaining,
                due = workOrder.Order.DueDate.ToString("dd.MM.yyyy")
            },
            records = s.Records.Select(r => new
            {
                code = r.Code,
                category = r.Category,
                title = r.Title,
                impact = r.ImpactMinutesOrQty,
                time = r.OccurredAt.ToFactoryLocal().ToString("HH:mm")
            })
        });
    }

    /// <summary>
    /// Eski sürümde oluşan mükerrer kapanışları temizler: önce veritabanı yedeği alınır,
    /// her hat + vardiya için en son kayıt bırakılır, ardından benzersiz index oluşturulur.
    /// </summary>
    [Authorize(Roles = AppRoles.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> CleanupDuplicateClosures(CancellationToken cancellationToken)
    {
        var duplicateCount = await DatabaseMaintenance.CountDuplicateShiftClosuresAsync(_db, cancellationToken);
        if (duplicateCount == 0)
        {
            TempData["SuccessMessage"] = "Mükerrer vardiya kapanışı bulunmuyor.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        var actor = AuditActor.From(User);

        // Silmeden önce mutlaka yedek: yedek alınamazsa hiçbir şey silinmez.
        var backup = await _backup.CreateDatabaseBackupAsync(actor);
        if (!backup.Success)
        {
            TempData["ErrorMessage"] = "Yedek alınamadığı için temizlik yapılmadı. " + backup.Message;
            return RedirectToAction(nameof(ShiftClosures));
        }

        var removed = await DatabaseMaintenance.RemoveDuplicateShiftClosuresAsync(_db, cancellationToken);
        var indexCreated = await DatabaseMaintenance.EnsureShiftClosureUniqueIndexAsync(_db, cancellationToken);

        LogAudit("Veri Bütünlüğü", "Mükerrer Vardiya Kapanışları Temizlendi",
            $"{removed} tekrar kayıt silindi (her hat + vardiya için en son kayıt bırakıldı). {backup.Message}");
        await _db.SaveChangesAsync(cancellationToken);

        TempData["SuccessMessage"] = $"{removed} tekrar kayıt temizlendi. {backup.Message}" +
            (indexCreated ? " Aynı vardiya artık veritabanı seviyesinde de ikinci kez kaydedilemez." : string.Empty);
        return RedirectToAction(nameof(ShiftClosures));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseShift(string? shiftCode, string? shiftName, string? lineCode,
        int plannedUnits, int producedUnits, int scrapUnits, int downtimeMinutes, string? notes,
        DateOnly? shiftDate, int? shiftNo, int? revision, int? breakMinutes, int? plannedStopMinutes)
    {
        // İş kuralları ShiftClosureService'te; controller sadece formu servise iletip sonucu gösterir.
        var request = new CloseShiftRequest(shiftCode, shiftName, lineCode, plannedUnits, producedUnits, scrapUnits, downtimeMinutes, notes,
            shiftDate, shiftNo, revision, breakMinutes, plannedStopMinutes);
        var result = await _shiftClosures.CloseShiftAsync(request, AuditActor.From(User));

        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(ShiftClosures));
    }

    [Authorize(Roles = AppRoles.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleShiftLock(int id, string? reason, CancellationToken cancellationToken)
    {
        var current = await _db.ShiftClosures.AsNoTracking().Where(x => x.Id == id).Select(x => (bool?)x.IsLocked).FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            TempData["ErrorMessage"] = $"#{id} numaralı vardiya kapanış kaydı bulunamadı.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        // Kilit açma gerekçe ister (ShiftClosureService.SetLockAsync); kilitleme istemez.
        var result = await _shiftClosures.SetLockAsync(id, !current.Value, reason, AuditActor.From(User));
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(ShiftClosures));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    [BlockedInPublicDemo]
    public async Task<IActionResult> BulkToggleShiftLock(string mode, string? line, string? lockState, int[]? selectedIds, string? reason)
    {
        // Kapsam, kilit yönü, gerekçe ve denetim kaydı ShiftClosureService.SetLocksAsync'te (testli).
        var result = await _shiftClosures.SetLocksAsync(mode, selectedIds, line, reason, AuditActor.From(User));
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(ShiftClosures), new { line, lockState });
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ExportShiftClosuresCsv(string? search, string? line, string? lockState, DateOnly? from, DateOnly? to, int? shift,
        CancellationToken cancellationToken)
    {
        var query = await FilteredClosures(search, line, lockState, from, to, shift).ToListAsync(cancellationToken);

        string Esc(string? s) => CsvText.Cell(s);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Vardiya_Kodu;Vardiya_Adi;Vardiya_Gunu;Hat;Kapanis_Zamani;Onaylayan;Hedef;Uretim;Fire;Durus_Dk;OEE_Yuzde;Kilit_Durumu;Not");
        foreach (var r in query)
        {
            var kilit = r.IsLocked ? "Kilitli" : "Acik";
            sb.AppendLine($"{Esc(r.ShiftCode)};{Esc(r.ShiftName)};{r.ShiftDate:yyyy-MM-dd};{Esc(r.LineCode)};{r.ClosedAt.ToFactoryLocal():yyyy-MM-dd HH:mm};{Esc(r.ClosedBy)};{r.PlannedUnits};{r.ProducedUnits};{r.ScrapUnits};{r.DowntimeMinutes};{r.OeeScore.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)};{kilit};{Esc(r.Notes)}");
        }

        var bytes = CsvText.ToExcelBytes(sb.ToString());
        LogAudit("Raporlama", "Vardiya Kapanış CSV İndirildi", $"Kayıt sayısı: {query.Count}");
        await _db.SaveChangesAsync(cancellationToken);
        return File(bytes, CsvText.ContentType, $"Vardiya_Kapanis_{this.Clock().FactoryNow():yyyyMMdd_HHmm}.csv");
    }
}
