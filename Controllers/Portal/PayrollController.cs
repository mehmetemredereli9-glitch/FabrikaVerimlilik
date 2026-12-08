using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Vardiya puantaj cetveli ve mesai / prim / maaş özeti. Yalnızca Admin.</summary>
[Route("Portal/[action]")]
public sealed class PayrollController : PortalControllerBase
{
    public PayrollController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    /// <summary>Puantaj cetveli ve maaş özeti aynı veriyi farklı sütunlarla gösterir; listeleme tek yerde.</summary>
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Timesheet(string? search, string? status, string? team) => PayrollList(search, status, team);

    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Payroll(string? search, string? status, string? team) => PayrollList(search, status, team);

    private IActionResult PayrollList(string? search, string? status, string? team)
    {
        var all = _db.PayrollSummaries.ToList();
        var teams = all.Select(x => x.TeamName).Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        var list = all.AsEnumerable()
            .Search(search, x => x.Code, x => x.EmployeeName, x => x.TeamName)
            .WhereEquals(team, x => x.TeamName)
            .WhereEquals(status, x => x.Status);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = ListFilter.Selected(status);
        ViewBag.Team = ListFilter.Selected(team);
        ViewBag.Teams = teams;
        return View(list.OrderBy(x => x.Id).ToList()); // görünüm adı çağıran action'dan gelir
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult ApprovePayroll(int id)
    {
        var item = _db.PayrollSummaries.FirstOrDefault(x => x.Id == id);
        if (item == null)
        {
            TempData["ErrorMessage"] = "Bordro kayd\u0131 bulunamad\u0131.";
            return RedirectToAction(nameof(Payroll));
        }

        // Dört göz ilkesi: kimse kendi bordrosunu onaylayamaz / geri alamaz.
        var myCode = CurrentEmployeeCode();
        if (myCode is null)
        {
            TempData["ErrorMessage"] = "Onay için hesabınızın bir personel kartına bağlı olması gerekir (dört göz ilkesi kimin onayladığını bilmelidir).";
            return RedirectToAction(nameof(Payroll));
        }
        if (string.Equals(item.Code, myCode, StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Kendi bordronuzu onaylayamazs\u0131n\u0131z; ba\u015fka bir y\u00f6netici onaylamal\u0131d\u0131r.";
            return RedirectToAction(nameof(Payroll));
        }

        var oldStatus = item.Status;
        item.Status = item.Status == "Onayland\u0131" ? "Bekliyor" : "Onayland\u0131";
        LogAudit("Bordro", item.Status == "Onayland\u0131" ? "Bordro Onayland\u0131" : "Bordro Onay\u0131 Geri Al\u0131nd\u0131",
            $"{item.Code} - {item.EmployeeName} | {oldStatus} \u2192 {item.Status} | Tutar: {item.TotalPay:N2}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{item.EmployeeName} bordrosu: {item.Status}.";
        return RedirectToAction(nameof(Payroll));
    }
}
