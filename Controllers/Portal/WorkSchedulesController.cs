using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Standart çalışma planları, fazla mesai kuralları ve haftalık vardiya çizelgesi.</summary>
[Route("Portal/[action]")]
public sealed class WorkSchedulesController : PortalDbControllerBase
{
    private readonly EnterpriseWeeklyScheduleService _weeklySchedule;

    public WorkSchedulesController(AppDbContext db, AuditTrail audit, EnterpriseWeeklyScheduleService weeklySchedule)
        : base(db, audit)
    {
        _weeklySchedule = weeklySchedule;
    }

    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> WorkSchedules(CancellationToken cancellationToken)
    {
        // Haftalık çizelge verisi burada hazırlanır. Eskiden view'ın içinde servis "new" ile
        // yaratılıp veritabanı okunuyordu; MVC'de view yalnızca kendisine verilen veriyi gösterir.
        var tr = new System.Globalization.CultureInfo("tr-TR");
        var weekRaw = Request.Query["weekStart"].ToString();
        DateTime? weekInput = null;
        if (DateTime.TryParse(weekRaw, tr, System.Globalization.DateTimeStyles.None, out var d1)) weekInput = d1;
        else if (DateTime.TryParse(weekRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d2)) weekInput = d2;

        var team = Request.Query["team"].ToString();
        var line = Request.Query["line"].ToString();
        var shift = Request.Query["shiftCode"].ToString();
        var boardStatus = Request.Query["status"].ToString();

        var board = await _weeklySchedule.BuildBoardAsync(weekInput, team, line, shift, boardStatus, cancellationToken);
        var previous = await _weeklySchedule.BuildBoardAsync(board.WeekStartMonday.AddDays(-7), team, line, shift, boardStatus, cancellationToken);

        return View(new WorkSchedulesViewModel(board, previous, await ProductionLineCatalog.ActiveCodesAsync(_db, cancellationToken)));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddSchedule(string code, string name, string startTime, string endTime, int breakMinutes, decimal overtimeMultiplier,
        CancellationToken cancellationToken)
    {
        var cleanCode = InputRules.Code(code);
        var cleanName = InputRules.Text(name);

        if (InputRules.First(InputRules.CodeRule(cleanCode, "Plan kodu"), InputRules.NameRule(cleanName, "Plan adı")) is { } error)
        {
            TempData["ErrorMessage"] = error;
            return RedirectToAction(nameof(WorkSchedules));
        }

        if (breakMinutes < 0 || breakMinutes > 120)
        {
            TempData["ErrorMessage"] = "Mola süresi 0 ile 120 dakika arasında olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        if (overtimeMultiplier < 1.0m || overtimeMultiplier > 3.0m)
        {
            TempData["ErrorMessage"] = "Mesai çarpanı 1.0 ile 3.0 arasında olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        // Gece vardiyasında bitiş başlangıçtan küçük olabilir (16:00-00:00); yalnızca eşitlik geçersiz.
        var timeFormats = new[] { "HH:mm", "H:mm" };
        if (!TimeOnly.TryParseExact(string.IsNullOrWhiteSpace(startTime) ? "08:00" : startTime.Trim(), timeFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var start)
            || !TimeOnly.TryParseExact(string.IsNullOrWhiteSpace(endTime) ? "16:00" : endTime.Trim(), timeFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var end)
            || start == end)
        {
            TempData["ErrorMessage"] = "Başlangıç ve bitiş saati SS:dd biçiminde ve birbirinden farklı olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        _db.WorkSchedulePlans.Add(new WorkSchedulePlan
        {
            Code = cleanCode,
            Name = cleanName,
            StartTime = start,
            EndTime = end,
            BreakMinutes = breakMinutes,
            OvertimeMultiplier = overtimeMultiplier,
            IsActive = true
        });
        LogAudit("Çalışma Planları", "Yeni Çalışma Planı", $"{cleanCode} - {cleanName} (Mola: {breakMinutes}dk, Çarpan: {overtimeMultiplier})");
        await _db.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = $"{cleanCode} çalışma planı eklendi.";
        return RedirectToAction(nameof(WorkSchedules));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> ToggleSchedule(int id, CancellationToken cancellationToken)
    {
        var item = await _db.WorkSchedulePlans.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item != null)
        {
            item.IsActive = !item.IsActive;
            LogAudit("Çalışma Planları", item.IsActive ? "Plan Aktifleştirildi" : "Plan Pasife Alındı", $"{item.Code} - {item.Name}");
            await _db.SaveChangesAsync(cancellationToken);
        }
        return RedirectToAction(nameof(WorkSchedules));
    }

    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> OvertimeRules(string? search, CancellationToken cancellationToken)
    {
        // Çarpan "1,50" biçiminde de aranabiliyor; bu biçimleme SQL'e çevrilemez. Tablo birkaç kuraldan ibaret.
        IEnumerable<OvertimePolicy> query = await _db.OvertimePolicies.ToListAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Title).Contains(q) || Normalize(x.Multiplier.ToString("0.00", TrCulture)).Contains(q) || Normalize(x.BreakPolicy).Contains(q));
        }
        return View(new OvertimeRulesViewModel(query.OrderBy(x => x.Id).ToList(), search ?? string.Empty));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddOvertimeRule(string code, string title, string multiplier, int maxDailyHours, string breakPolicy,
        CancellationToken cancellationToken)
    {
        var cleanCode = InputRules.Code(code);
        var cleanTitle = InputRules.Text(title);

        if (InputRules.First(InputRules.CodeRule(cleanCode, "Kural kodu"), InputRules.NameRule(cleanTitle, "Kural başlığı")) is { } error)
        {
            TempData["ErrorMessage"] = error;
            return RedirectToAction(nameof(OvertimeRules));
        }

        if (maxDailyHours <= 0 || maxDailyHours > 12)
        {
            TempData["ErrorMessage"] = "Günlük azami mesai saati 1 ile 12 saat arasında olmalıdır.";
            return RedirectToAction(nameof(OvertimeRules));
        }

        // "1,5", "1.5" ve eski "1.50x" yazımı kabul edilir; değer sayı olarak saklanır.
        var rawRate = (multiplier ?? "1.5").Trim().TrimEnd('x', 'X').Replace(',', '.');
        if (!decimal.TryParse(rawRate, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var rate)
            || rate < 1.0m || rate > 3.0m)
        {
            TempData["ErrorMessage"] = "Mesai çarpanı 1,00 ile 3,00 arasında bir sayı olmalıdır (örn. 1,50).";
            return RedirectToAction(nameof(OvertimeRules));
        }

        _db.OvertimePolicies.Add(new OvertimePolicy
        {
            Code = cleanCode,
            Title = cleanTitle,
            Multiplier = rate,
            MaxDailyHours = maxDailyHours,
            BreakPolicy = string.IsNullOrWhiteSpace(breakPolicy) ? "Her 2 saatte 15 dk mola" : breakPolicy.Trim()
        });
        LogAudit("Mesai Kuralları", "Yeni Mesai Kuralı", $"{cleanCode} - {cleanTitle} (Çarpan: {rate:0.00}, Max: {maxDailyHours}s)");
        await _db.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = $"{cleanCode} mesai kuralı eklendi.";
        return RedirectToAction(nameof(OvertimeRules));
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> DownloadWeeklyScheduleCsv(DateTime? weekStart, string? team, string? line, string? shiftCode, string? status,
        CancellationToken cancellationToken)
    {
        var csv = await _weeklySchedule.BuildCleanEnterpriseCsvAsync(weekStart, team, line, shiftCode, status, AuditActor.From(User), cancellationToken);
        var monday = EnterpriseWeeklyScheduleService.GetMonday(weekStart);
        return File(CsvText.ToExcelBytes(csv), CsvText.ContentType, $"Haftalik_Vardiya_Cizelgesi_{monday:yyyyMMdd}.csv");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> SaveShiftAssignment(DateOnly workDate, string? employeeCode, string? shiftCode, double overtimeHours, string? note, DateTime? weekStart, string? team, string? line, string? status,
        CancellationToken cancellationToken)
    {
        var result = await _weeklySchedule.SaveOverrideAsync(workDate, employeeCode, shiftCode, overtimeHours, note, AuditActor.From(User), cancellationToken);
        TempData[result.Success ? "ScheduleToast" : "ErrorMessage"] = result.Message;

        var w = (weekStart ?? EnterpriseWeeklyScheduleService.GetMonday(workDate.ToDateTime(TimeOnly.MinValue))).ToString("yyyy-MM-dd");
        return Redirect($"/Portal/WorkSchedules?weekStart={w}&team={Uri.EscapeDataString(team ?? EnterpriseWeeklyScheduleService.All)}&line={Uri.EscapeDataString(line ?? EnterpriseWeeklyScheduleService.All)}&status={Uri.EscapeDataString(status ?? "Onaylı")}");
    }
}
