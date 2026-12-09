using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Vardiya sonu kapanış, OEE kilidi ve revizyon kontrolü. İş kuralları ShiftClosureService içinde.</summary>
[Route("Portal/[action]")]
public sealed class ShiftClosuresController : PortalControllerBase
{
    private readonly ShiftClosureService _shiftClosures;
    private readonly EnterpriseGovernanceService _enterprise;

    public ShiftClosuresController(AppDbContext db, AuditTrail audit, ShiftClosureService shiftClosures, EnterpriseGovernanceService enterprise)
        : base(db, audit)
    {
        _shiftClosures = shiftClosures;
        _enterprise = enterprise;
    }

    /// <summary>Liste sırası: vardiyanın günü ve gün içindeki sırası (gece, gündüz, akşam), en yeni üstte.</summary>
    private static List<ShiftClosureRecord> NewestShiftFirst(IEnumerable<ShiftClosureRecord> closures) =>
        closures.OrderByDescending(x => x.ShiftDate)
            .ThenByDescending(x => ShiftReportService.ShiftOrder(x.ShiftNo))
            .ThenByDescending(x => x.Id)
            .ToList();

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ShiftClosures(string? search, string? line, string? lockState)
    {
        var all = NewestShiftFirst(_db.ShiftClosures.ToList());
        var lines = ActiveLineCodes()
            .Concat(all.Select(x => x.LineCode)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<ShiftClosureRecord> query = all;
        query = query.Search(search, x => x.ShiftCode, x => x.ShiftName, x => x.ClosedBy, x => x.Notes);
        query = query.WhereEquals(line, x => x.LineCode);
        if (!string.IsNullOrWhiteSpace(lockState) && !IsAll(lockState))
        {
            var ls = Normalize(lockState);
            if (ls == "kilitli") query = query.Where(x => x.IsLocked);
            else if (ls == "açık" || ls == "acik") query = query.Where(x => !x.IsLocked);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Line = string.IsNullOrWhiteSpace(line) ? "T\u00fcm\u00fc" : line.Trim();
        ViewBag.LockState = string.IsNullOrWhiteSpace(lockState) ? "T\u00fcm\u00fc" : lockState.Trim();
        ViewBag.Lines = lines;
        ViewBag.DuplicateClosureCount = User.IsInRole(AppRoles.Admin)
            ? DatabaseMaintenance.CountDuplicateShiftClosures(_db)
            : 0;
        ViewBag.OeeTarget = await OeeTarget.LoadAsync(_db);

        // Her kapanışa bağlı duruş / fire kaydı sayısı (listede "3 kayıt" rozeti).
        ViewBag.LinkedCounts = await _db.OperationTaskRecords.AsNoTracking()
            .Where(r => r.ShiftClosureId != null)
            .GroupBy(r => r.ShiftClosureId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key!.Value, x => x.Count);

        // Form varsayılanı: bitmiş (ya da 1 saat içinde bitecek) en son vardiya ve o vardiyanın kayıt önerisi.
        var window = ShiftCalendar.ToClose(this.Clock().UtcNowDateTime());
        ViewBag.DefaultWindow = window;
        var firstLine = ActiveLineCodes().FirstOrDefault();
        ViewBag.DefaultSuggestion = firstLine is null ? null : await _shiftClosures.SuggestAsync(firstLine, window);
        return View(query.ToList());
    }

    /// <summary>
    /// Kapanış formunun önerisi (JSON): seçilen hat ve vardiyanın saatlerinde açılmış, henüz bir kapanışa bağlı olmayan
    /// duruş / fire kayıtları ve toplamları. Form bu değerlerle doldurulur; mühendis gerekirse değiştirir.
    /// </summary>
    [HttpGet]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ShiftClosureSuggestion(string? line, DateOnly? date, int? shift)
    {
        if (string.IsNullOrWhiteSpace(line) || date is null || shift is not { } no || !ShiftCalendar.IsValid(no))
            return BadRequest(new { error = "Hat, gün ve vardiya (1, 2 ya da 3) gereklidir." });

        var window = ShiftCalendar.Of(date.Value, no);
        var lineCode = ProductionLineCatalog.Normalize(line);
        var closedAs = await _db.ShiftClosures.AsNoTracking()
            .Where(c => c.LineCode == lineCode && (c.ShiftCode == window.Code || (c.ShiftDate == window.Date && c.ShiftNo == window.ShiftNo)))
            .Select(c => new { c.ShiftCode, c.IsLocked, c.Id })
            .FirstOrDefaultAsync();
        var s = await _shiftClosures.SuggestAsync(lineCode, window, closedAs?.Id);

        return Json(new
        {
            code = window.Code,
            name = window.Name,
            start = window.StartUtc.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm"),
            end = window.EndUtc.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm"),
            notStarted = window.StartUtc > this.Clock().UtcNowDateTime(),
            closedAs = closedAs?.ShiftCode,
            closedLocked = closedAs?.IsLocked ?? false,
            downtimeMinutes = s.DowntimeMinutes,
            scrapUnits = s.ScrapUnits,
            records = s.Records.Select(r => new
            {
                code = r.Code,
                category = r.Category,
                title = r.Title,
                impact = r.ImpactMinutesOrQty,
                time = r.CreatedAt.ToFactoryLocal().ToString("HH:mm")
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
    public async Task<IActionResult> CleanupDuplicateClosures()
    {
        var duplicateCount = DatabaseMaintenance.CountDuplicateShiftClosures(_db);
        if (duplicateCount == 0)
        {
            TempData["SuccessMessage"] = "Mükerrer vardiya kapanışı bulunmuyor.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        var actor = AuditActor.From(User);

        // Silmeden önce mutlaka yedek: yedek alınamazsa hiçbir şey silinmez.
        var backup = await _enterprise.CreateDatabaseBackupAsync(actor);
        if (!backup.Success)
        {
            TempData["ErrorMessage"] = "Yedek alınamadığı için temizlik yapılmadı. " + backup.Message;
            return RedirectToAction(nameof(ShiftClosures));
        }

        var removed = DatabaseMaintenance.RemoveDuplicateShiftClosures(_db);
        var indexCreated = DatabaseMaintenance.EnsureShiftClosureUniqueIndex(_db);

        LogAudit("Veri Bütünlüğü", "Mükerrer Vardiya Kapanışları Temizlendi",
            $"{removed} tekrar kayıt silindi (her hat + vardiya için en son kayıt bırakıldı). {backup.Message}");
        _db.SaveChanges();

        TempData["SuccessMessage"] = $"{removed} tekrar kayıt temizlendi. {backup.Message}" +
            (indexCreated ? " Aynı vardiya artık veritabanı seviyesinde de ikinci kez kaydedilemez." : string.Empty);
        return RedirectToAction(nameof(ShiftClosures));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseShift(string? shiftCode, string? shiftName, string? lineCode,
        int plannedUnits, int producedUnits, int scrapUnits, int downtimeMinutes, string? notes,
        DateOnly? shiftDate, int? shiftNo)
    {
        // İş kuralları ShiftClosureService'te; controller sadece formu servise iletip sonucu gösterir.
        var request = new CloseShiftRequest(shiftCode, shiftName, lineCode, plannedUnits, producedUnits, scrapUnits, downtimeMinutes, notes,
            shiftDate, shiftNo);
        var result = await _shiftClosures.CloseShiftAsync(request, AuditActor.From(User));

        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(ShiftClosures));
    }

    [Authorize(Roles = AppRoles.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleShiftLock(int id, string? reason)
    {
        var current = await _db.ShiftClosures.AsNoTracking().Where(x => x.Id == id).Select(x => (bool?)x.IsLocked).FirstOrDefaultAsync();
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
    public IActionResult BulkToggleShiftLock(string mode, string? line, string? lockState, int[]? selectedIds, string? reason)
    {
        var normalizedMode = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedMode is not ("lock" or "unlock" or "toggle"))
        {
            // Eskiden bilinmeyen her değer "kilit aç" sayılıyordu.
            TempData["ErrorMessage"] = "Geçersiz toplu işlem.";
            return RedirectToAction(nameof(ShiftClosures), new { line, lockState });
        }

        var query = _db.ShiftClosures.AsQueryable();
        var scope = "tüm kayıtlar";
        if (selectedIds is { Length: > 0 })
        {
            query = query.Where(x => selectedIds.Contains(x.Id));
            scope = $"{selectedIds.Length} seçili kayıt";
        }
        else if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = ProductionLineCatalog.Normalize(line);
            query = query.Where(x => x.LineCode == ln);
            scope = $"{ln} hattı";
        }

        var records = query.ToList();
        var targetLock = normalizedMode switch
        {
            "lock" => true,
            "unlock" => false,
            _ => !(records.Count > 0 && records.All(x => x.IsLocked)) // toggle: hepsi kilitliyse aç, değilse kilitle
        };

        // Toplu kilit açma da gerekçe ister: tek tek açmaktan daha az denetlenebilir olmamalı.
        if (!targetLock && ShiftClosureService.ValidateUnlockReason(reason) is { } reasonError)
        {
            TempData["ErrorMessage"] = reasonError;
            return RedirectToAction(nameof(ShiftClosures), new { line, lockState });
        }

        var changed = records.Where(r => r.IsLocked != targetLock).ToList();
        foreach (var rec in changed)
            rec.IsLocked = targetLock;

        if (changed.Count > 0)
        {
            var codes = string.Join(", ", changed.Take(20).Select(r => $"{r.ShiftCode} ({r.LineCode})"));
            LogAudit("Vardiya Kapanış", targetLock ? "Toplu Kilitleme" : "Toplu Kilit Açma",
                $"Kapsam: {scope} | {changed.Count} kayıt: {codes}{(changed.Count > 20 ? ", ..." : "")}" +
                (targetLock ? string.Empty : $" | Gerekçe: {reason!.Trim()}"));
            _db.SaveChanges();
        }

        TempData["SuccessMessage"] = targetLock
            ? $"{changed.Count} vardiya kapanış kaydı kilitlendi."
            : $"{changed.Count} vardiya kapanış kaydının kilidi açıldı (denetim kaydı işlendi).";

        return RedirectToAction(nameof(ShiftClosures), new { line, lockState });
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public IActionResult ExportShiftClosuresCsv(string? search, string? line, string? lockState)
    {
        var all = NewestShiftFirst(_db.ShiftClosures.ToList());
        IEnumerable<FabrikaVerimlilik.Models.Entities.ShiftClosureRecord> query = all;

        query = query.Search(search, x => x.ShiftCode, x => x.ShiftName, x => x.ClosedBy, x => x.Notes);
        query = query.WhereEquals(line, x => x.LineCode);
        if (!string.IsNullOrWhiteSpace(lockState) && !IsAll(lockState))
        {
            var ls = Normalize(lockState);
            if (ls == "kilitli") query = query.Where(x => x.IsLocked);
            else if (ls == "açık" || ls == "acik") query = query.Where(x => !x.IsLocked);
        }

        string Esc(string? s) => CsvText.Cell(s);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Vardiya_Kodu;Vardiya_Adi;Vardiya_Gunu;Hat;Kapanis_Zamani;Onaylayan;Hedef;Uretim;Fire;Durus_Dk;OEE_Yuzde;Kilit_Durumu;Not");
        foreach (var r in query)
        {
            var kilit = r.IsLocked ? "Kilitli" : "Acik";
            sb.AppendLine($"{Esc(r.ShiftCode)};{Esc(r.ShiftName)};{r.ShiftDate:yyyy-MM-dd};{Esc(r.LineCode)};{r.ClosedAt.ToFactoryLocal():yyyy-MM-dd HH:mm};{Esc(r.ClosedBy)};{r.PlannedUnits};{r.ProducedUnits};{r.ScrapUnits};{r.DowntimeMinutes};{r.OeeScore.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)};{kilit};{Esc(r.Notes)}");
        }

        var bytes = CsvText.ToExcelBytes(sb.ToString());
        LogAudit("Raporlama", "Vardiya Kapanış CSV İndirildi", $"Kayıt sayısı: {query.Count()}");
        _db.SaveChanges();
        return File(bytes, CsvText.ContentType, $"Vardiya_Kapanis_{this.Clock().FactoryNow():yyyyMMdd_HHmm}.csv");
    }
}
