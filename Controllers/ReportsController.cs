using FabrikaVerimlilik.Models.Entities;
using System.Text;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

public class ReportsController : Controller
{
    private readonly AppDbContext _context;

    public ReportsController(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IActionResult> Index(DateTime? startDate, DateTime? endDate, int? productionLineId, int? shiftId)
    {
        var query = _context.ShiftRuns
            .Include(r => r.Shift)
            .Include(r => r.ProductionLine)
            .Include(r => r.Product)
            .Include(r => r.DowntimeLogs)
            .Include(r => r.ScrapLogs)
            .AsQueryable();

        if (startDate.HasValue)
        {
            var startOnly = DateOnly.FromDateTime(startDate.Value);
            query = query.Where(r => r.RunDate >= startOnly);
        }
        if (endDate.HasValue)
        {
            var endOnly = DateOnly.FromDateTime(endDate.Value);
            query = query.Where(r => r.RunDate <= endOnly);
        }
        if (productionLineId.HasValue && productionLineId.Value > 0)
            query = query.Where(r => r.ProductionLineId == productionLineId.Value);
        if (shiftId.HasValue && shiftId.Value > 0)
            query = query.Where(r => r.ShiftId == shiftId.Value);

        var runs = await query
            .OrderByDescending(r => r.RunDate)
            .ThenByDescending(r => r.Id)
            .ToListAsync();

        ViewBag.ProductionLines = await _context.ProductionLines.OrderBy(p => p.Code).ToListAsync();
        ViewBag.Shifts = await _context.Shifts.OrderBy(s => s.Id).ToListAsync();
        ViewBag.StartDate = startDate?.ToString("yyyy-MM-dd");
        ViewBag.EndDate = endDate?.ToString("yyyy-MM-dd");
        ViewBag.SelectedLineId = productionLineId;
        ViewBag.SelectedShiftId = shiftId;

        return View(runs);
    }

    public async Task<IActionResult> ExportCsv(DateTime? startDate, DateTime? endDate, int? productionLineId, int? shiftId)
    {
        var query = _context.ShiftRuns
            .Include(r => r.Shift)
            .Include(r => r.ProductionLine)
            .Include(r => r.Product)
            .Include(r => r.DowntimeLogs)
            .Include(r => r.ScrapLogs)
            .AsQueryable();

        if (startDate.HasValue)
        {
            var startOnly = DateOnly.FromDateTime(startDate.Value);
            query = query.Where(r => r.RunDate >= startOnly);
        }
        if (endDate.HasValue)
        {
            var endOnly = DateOnly.FromDateTime(endDate.Value);
            query = query.Where(r => r.RunDate <= endOnly);
        }
        if (productionLineId.HasValue && productionLineId.Value > 0)
            query = query.Where(r => r.ProductionLineId == productionLineId.Value);
        if (shiftId.HasValue && shiftId.Value > 0)
            query = query.Where(r => r.ShiftId == shiftId.Value);

        var runs = await query
            .OrderByDescending(r => r.RunDate)
            .ThenByDescending(r => r.Id)
            .ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("KayitNo;Tarih;Vardiya;Hat;Urun;Hedef;Uretilen;Fire;Saglam;DurusDk;Durum");

        foreach (var r in runs)
        {
            var totalScrap = r.ScrapLogs.Any() ? r.ScrapLogs.Sum(s => s.Quantity) : r.ScrapQuantity;
            var goodQty = Math.Max(0, r.ProducedQuantity - totalScrap);
            var totalDowntime = r.DowntimeLogs.Sum(d => d.DurationMinutes);
            var status = r.IsClosed ? "Kapali" : "Aktif";

            sb.AppendLine($"{r.Id};{r.RunDate:dd.MM.yyyy};{r.Shift?.Name};{r.ProductionLine?.Code};{r.Product?.Code};{r.TargetQuantity};{r.ProducedQuantity};{totalScrap};{goodQty};{totalDowntime};{status}");
        }

        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = bom.Concat(body).ToArray();

        return File(bytes, "text/csv; charset=utf-8", $"Fabrika_OEE_Rapor_{DateTime.Now:yyyyMMdd_HHmm}.csv");
    }
}