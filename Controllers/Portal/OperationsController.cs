using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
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

    public IActionResult Tasks(string? search, string? status, string? line, DateOnly? from, DateOnly? to, int? shift, int page = 1)
    {
        var (items, pager) = _records.Query(new OperationRecordFilter(TaskOnly, search, null, line, status, from, to, shift)).ToPage(page);
        return View(ListModel(items, pager, search, status, line, category: null, from, to));
    }

    /// <summary>Tablet için operatör ekranı: büyük dokunma hedefleriyle duruş ve fire girişi.</summary>
    public async Task<IActionResult> Operator(string? line)
    {
        var lines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        var from = this.Clock().FactoryToday().AddDays(-1);
        var recent = _records.Query(new OperationRecordFilter(OperationRecordService.LossCategories, From: from)).Take(8).ToList();
        return View(new OperatorViewModel(lines.Order(StringComparer.Ordinal).ToList(), line ?? Request.Cookies[LineCookie.Name], recent));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddOperatorRecord(string category, string title, string lineCode, int impactMinutesOrQty)
    {
        var prefix = category == OperationRecordService.CategoryScrap ? "FIR" : "DUR";
        var code = $"{prefix}-T{this.Clock().FactoryNow():yyMMddHHmmss}{Random.Shared.Next(100):00}";
        var result = await _records.AddAsync(
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, string.Empty),
            OperationRecordService.LossCategories, AuditActor.From(User));
        Flash(result);
        if (result.Success) LineCookie.Remember(HttpContext, ProductionLineCatalog.Normalize(lineCode));
        return RedirectToAction(nameof(Operator), new { line = lineCode });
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

    public IActionResult DowntimeAnalysis(string? search, string? status, string? category, string? line, DateOnly? from, DateOnly? to, int? shift, int page = 1)
    {
        var query = _records.Query(new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to, shift));
        var (items, pager) = query.ToPage(page);
        return View(ListModel(items, pager, search, status, line, category, from, to));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDowntimeRecord(string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner,
        string? lossClass)
    {
        var result = await _records.AddAsync(
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner, LossClass: lossClass), OperationRecordService.LossCategories, AuditActor.From(User));
        return Done(result, nameof(DowntimeAnalysis));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditTask(int id, string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner, string status, string returnAction, string? lossClass)
    {
        var result = await _records.UpdateAsync(id,
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner, status, lossClass), AuditActor.From(User));
        Flash(result);
        return RedirectToPortalAction(returnAction);
    }

    [HttpGet]
    public async Task<IActionResult> ExportDowntimeCsv(string? search, string? category, string? line, string? status, DateOnly? from, DateOnly? to, int? shift)
    {
        var list = await _records.QueryAsync(new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to, shift));

        LogAudit("Raporlama", "Duruş & Fire CSV İndirildi",
            $"Kayıt sayısı: {list.Count}{(from is null && to is null ? string.Empty : $" | {from:dd.MM.yyyy} - {to:dd.MM.yyyy}")}{(shift is null ? string.Empty : $" | {shift}. vardiya")}");
        await _db.SaveChangesAsync();

        return File(CsvText.ToExcelBytes(OperationRecordService.ToCsv(list)), CsvText.ContentType, $"Durus_Fire_Analiz_{this.Clock().FactoryNow():yyyyMMdd_HHmm}.csv");
    }

    // ----------------------------------------------------------------------------------

    private OperationListViewModel ListModel(List<OperationTaskRecord> items, PageInfo pager,
        string? search, string? status, string? line, string? category, DateOnly? from = null, DateOnly? to = null) => new()
    {
        Items = items,
        Pager = pager,
        Search = search ?? string.Empty,
        Status = ListFilter.Selected(status),
        Line = ListFilter.Selected(line),
        Category = ListFilter.Selected(category),
        From = from?.ToString("yyyy-MM-dd") ?? string.Empty,
        To = to?.ToString("yyyy-MM-dd") ?? string.Empty,
        Lines = ActiveLineCodes(),
        Statuses = OperationRecordService.Statuses.ToList(),
        Categories = OperationRecordService.LossCategories.ToList()
    };

    private void Flash(OperationResult result) =>
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;

    private IActionResult Done(OperationResult result, string action)
    {
        Flash(result);
        return RedirectToAction(action);
    }
}
