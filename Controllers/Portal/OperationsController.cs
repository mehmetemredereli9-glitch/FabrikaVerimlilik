using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Vardiya görevleri, duruş ve fire kayıtları. İş kuralları <see cref="OperationRecordService"/>'te;
/// controller yalnızca form ↔ servis ↔ ekran köprüsüdür.
/// </summary>
[Route("Portal/[action]")]
public sealed class OperationsController : PortalControllerBase
{
    private static readonly string[] TaskOnly = { OperationRecordService.CategoryTask };

    private readonly OperationRecordService _records;

    public OperationsController(AppDbContext db, AuditTrail audit, OperationRecordService records)
        : base(db, audit)
    {
        _records = records;
    }

    public IActionResult Tasks(string? search, string? status, string? line, int page = 1)
    {
        (var list, ViewBag.Pager) = _records.Query(new OperationRecordFilter(TaskOnly, search, null, line, status)).ToPage(page);
        SetFilterBag(search, status, line, category: null);
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddTask(string code, string title, string lineCode, int impactMinutesOrQty, string owner)
    {
        var result = await _records.AddAsync(
            new OperationRecordInput(code, OperationRecordService.CategoryTask, title, lineCode, impactMinutesOrQty, owner), TaskOnly, AuditActor.From(User));
        return Done(result, nameof(Tasks));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ToggleTask(int id) =>
        Done(await _records.ToggleStatusAsync(id, AuditActor.From(User)), nameof(Tasks));

    public IActionResult DowntimeAnalysis(string? search, string? status, string? category, string? line, DateOnly? from, DateOnly? to, int page = 1)
    {
        var query = _records.Query(new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to));
        (var list, ViewBag.Pager) = query.ToPage(page);
        SetFilterBag(search, status, line, category);
        ViewBag.From = from?.ToString("yyyy-MM-dd") ?? string.Empty;
        ViewBag.To = to?.ToString("yyyy-MM-dd") ?? string.Empty;
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDowntimeRecord(string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner)
    {
        var result = await _records.AddAsync(
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner), OperationRecordService.LossCategories, AuditActor.From(User));
        return Done(result, nameof(DowntimeAnalysis));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditTask(int id, string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner, string status, string returnAction)
    {
        var result = await _records.UpdateAsync(id,
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner, status), AuditActor.From(User));
        Flash(result);
        return RedirectToPortalAction(returnAction);
    }

    [HttpGet]
    public async Task<IActionResult> ExportDowntimeCsv(string? search, string? category, string? line, string? status, DateOnly? from, DateOnly? to)
    {
        var list = await _records.QueryAsync(new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to));

        LogAudit("Raporlama", "Duruş & Fire CSV İndirildi",
            $"Kayıt sayısı: {list.Count}{(from is null && to is null ? string.Empty : $" | {from:dd.MM.yyyy} - {to:dd.MM.yyyy}")}");
        await _db.SaveChangesAsync();

        return File(CsvText.ToExcelBytes(OperationRecordService.ToCsv(list)), CsvText.ContentType, $"Durus_Fire_Analiz_{this.Clock().FactoryNow():yyyyMMdd_HHmm}.csv");
    }

    // ----------------------------------------------------------------------------------

    private void SetFilterBag(string? search, string? status, string? line, string? category)
    {
        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = ListFilter.Selected(status);
        ViewBag.Line = ListFilter.Selected(line);
        ViewBag.Category = ListFilter.Selected(category);
        ViewBag.Lines = ActiveLineCodes();
        ViewBag.Statuses = OperationRecordService.Statuses.ToList();
        ViewBag.Categories = OperationRecordService.LossCategories.ToList();
    }

    private void Flash(OperationResult result) =>
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;

    private IActionResult Done(OperationResult result, string action)
    {
        Flash(result);
        return RedirectToAction(action);
    }
}
