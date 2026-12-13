using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Vardiya kapanışlarından üretim / OEE raporu ve Excel (CSV) dışa aktarma. Operatörler göremez.</summary>
[Authorize(Roles = AppRoles.AdminOrEngineer)]
public class ReportsController : Controller
{
    private readonly ShiftReportService _reports;
    private readonly AuditTrail _audit;
    private readonly AppDbContext _db;

    public ReportsController(ShiftReportService reports, AuditTrail audit, AppDbContext db)
    {
        _reports = reports;
        _audit = audit;
        _db = db;
    }

    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, string? line, string? shift)
    {
        var filter = ShiftReportFilter.Create(from, to, line, shift, this.Clock().FactoryToday());
        var oeeTarget = await OeeTarget.LoadAsync(_db, HttpContext.RequestAborted);
        var report = await _reports.BuildAsync(filter);
        return View(new ReportsViewModel(report, oeeTarget, await Analytics.BuildAsync(_db, report, HttpContext.RequestAborted)));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FreezeSpcLimits(string line, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var result = await Analytics.FreezeSpcLimitsAsync(_db, _audit, line, from, to, AuditActor.From(User),
            this.Clock().UtcNowDateTime(), cancellationToken);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Index), new { from = from.ToString("yyyy-MM-dd"), line });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearSpcLimits(string line, CancellationToken cancellationToken)
    {
        var result = await Analytics.ClearSpcLimitsAsync(_db, _audit, line, AuditActor.From(User), cancellationToken);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Index), new { line });
    }

    public async Task<IActionResult> ExportCsv(DateOnly? from, DateOnly? to, string? line, string? shift)
    {
        var filter = ShiftReportFilter.Create(from, to, line, shift, this.Clock().FactoryToday());
        var report = await _reports.BuildAsync(filter);

        // Üretim verisinin dışarı alınması denetim izine yazılır.
        _audit.Add(AuditActor.From(User), "Raporlama", "OEE Raporu CSV İndirildi",
            $"{filter.From:dd.MM.yyyy} - {filter.To:dd.MM.yyyy} | Hat: {filter.LineCode ?? "Tümü"} | Vardiya: {filter.ShiftName ?? "Tümü"} | {report.Closures.Count} kayıt");
        await _db.SaveChangesAsync(HttpContext.RequestAborted);

        var fileName = $"OEE_Raporu_{filter.From:yyyyMMdd}-{filter.To:yyyyMMdd}.csv";
        return File(CsvText.ToExcelBytes(ShiftReportService.ToCsv(report)), CsvText.ContentType, fileName);
    }
}
