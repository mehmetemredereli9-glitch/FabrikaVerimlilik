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
public sealed class OperationsController(OperationRecordService records) : PortalControllerBase
{
    private static readonly string[] TaskOnly = { OperationRecordService.CategoryTask };

    public async Task<IActionResult> Tasks(string? search, string? status, string? line, DateOnly? from, DateOnly? to, int? shift,
        CancellationToken cancellationToken, int page = 1)
    {
        var (items, pager) = await records.PageAsync(new OperationRecordFilter(TaskOnly, search, null, line, status, from, to, shift), page, cancellationToken);
        return View(await ListModelAsync(items, pager, search, status, line, category: null, cancellationToken, from, to));
    }

    /// <summary>Tablet için operatör ekranı: büyük dokunma hedefleriyle duruş ve fire girişi.</summary>
    public async Task<IActionResult> Operator(string? line, CancellationToken cancellationToken)
    {
        var lines = await records.ActiveLineCodesAsync(cancellationToken);
        var from = this.Clock().FactoryToday().AddDays(-1);
        var recent = await records.RecentAsync(new OperationRecordFilter(OperationRecordService.LossCategories, From: from), 8, cancellationToken);
        return View(new OperatorViewModel(lines.Order(StringComparer.Ordinal).ToList(), line ?? Request.Cookies[LineCookie.Name], recent));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddOperatorRecord(string category, string? title, string lineCode, int impactMinutesOrQty,
        string? reasonCode, CancellationToken cancellationToken)
    {
        var prefix = category == OperationRecordService.CategoryScrap ? "FIR" : "DUR";
        var code = $"{prefix}-T{this.Clock().FactoryNow():yyMMddHHmmss}{Random.Shared.Next(100):00}";
        var result = await records.AddAsync(
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, string.Empty, ReasonCode: reasonCode),
            OperationRecordService.LossCategories, AuditActor.From(User), cancellationToken);
        Flash(result);
        if (result.Success) LineCookie.Remember(HttpContext, ProductionLineCatalog.Normalize(lineCode));
        return RedirectToAction(nameof(Operator), new { line = lineCode });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddTask(string code, string title, string lineCode, int impactMinutesOrQty, string owner,
        CancellationToken cancellationToken)
    {
        var result = await records.AddAsync(
            new OperationRecordInput(code, OperationRecordService.CategoryTask, title, lineCode, impactMinutesOrQty, owner), TaskOnly, AuditActor.From(User), cancellationToken);
        return Done(result, nameof(Tasks));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> ToggleTask(int id, CancellationToken cancellationToken) =>
        Done(await records.ToggleStatusAsync(id, AuditActor.From(User), cancellationToken), nameof(Tasks));

    public async Task<IActionResult> DowntimeAnalysis(string? search, string? status, string? category, string? line, DateOnly? from, DateOnly? to,
        int? shift, CancellationToken cancellationToken, int page = 1)
    {
        var (items, pager) = await records.PageAsync(
            new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to, shift), page, cancellationToken);
        return View(await ListModelAsync(items, pager, search, status, line, category, cancellationToken, from, to));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDowntimeRecord(string code, string category, string? title, string lineCode, int impactMinutesOrQty, string owner,
        string? lossClass, string? reasonCode, CancellationToken cancellationToken)
    {
        var result = await records.AddAsync(
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner, LossClass: lossClass, ReasonCode: reasonCode), OperationRecordService.LossCategories, AuditActor.From(User), cancellationToken);
        return Done(result, nameof(DowntimeAnalysis));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditTask(int id, string code, string category, string? title, string lineCode, int impactMinutesOrQty, string owner, string status, string returnAction, string? lossClass, string? reasonCode,
        CancellationToken cancellationToken)
    {
        var result = await records.UpdateAsync(id,
            new OperationRecordInput(code, category, title, lineCode, impactMinutesOrQty, owner, status, lossClass, reasonCode), AuditActor.From(User), cancellationToken);
        Flash(result);
        return RedirectToPortalAction(returnAction);
    }

    [HttpGet]
    public async Task<IActionResult> ExportDowntimeCsv(string? search, string? category, string? line, string? status, DateOnly? from, DateOnly? to, int? shift, CancellationToken cancellationToken)
    {
        var csv = await records.ExportCsvAsync(
            new OperationRecordFilter(OperationRecordService.LossCategories, search, category, line, status, from, to, shift),
            AuditActor.From(User), cancellationToken);

        return File(CsvText.ToExcelBytes(csv), CsvText.ContentType, $"Durus_Fire_Analiz_{this.Clock().FactoryNow():yyyyMMdd_HHmm}.csv");
    }

    // ----------------------------------------------------------------------------------

    private async Task<OperationListViewModel> ListModelAsync(List<OperationTaskRecord> items, PageInfo pager,
        string? search, string? status, string? line, string? category, CancellationToken cancellationToken,
        DateOnly? from = null, DateOnly? to = null) => new()
    {
        Items = items,
        Pager = pager,
        Search = search ?? string.Empty,
        Status = ListFilter.Selected(status),
        Line = ListFilter.Selected(line),
        Category = ListFilter.Selected(category),
        From = from?.ToString("yyyy-MM-dd") ?? string.Empty,
        To = to?.ToString("yyyy-MM-dd") ?? string.Empty,
        Lines = await records.ActiveLineCodesAsync(cancellationToken),
        Statuses = OperationRecordService.Statuses.ToList(),
        Categories = OperationRecordService.LossCategories.ToList()
    };

    private IActionResult Done(OperationResult result, string action)
    {
        Flash(result);
        return RedirectToAction(action);
    }
}
