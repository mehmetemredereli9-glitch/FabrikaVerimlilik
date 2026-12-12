using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>İzin talepleri, onay akışı ve izin bakiyeleri.</summary>
[Route("Portal/[action]")]
public sealed class LeaveController : PortalControllerBase
{
    private readonly LeaveService _leaves;

    public LeaveController(AppDbContext db, AuditTrail audit, LeaveService leaves)
        : base(db, audit)
    {
        _leaves = leaves;
    }

    public IActionResult LeaveRequests(string? search, string? status, string? leaveType, int page = 1)
    {
        var all = _db.LeaveRequestRecords.AsNoTracking();
        var defaultTypes = new[] { "Y\u0131ll\u0131k \u0130zin", "Mazeret \u0130zni", "Rapor / Sa\u011fl\u0131k", "\u00dccretsiz \u0130zin" };
        var types = defaultTypes
            .Concat(all.Select(x => x.LeaveType).Distinct().ToList())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        var query = all;
        string? ownCode = null;

        // Operatör yalnızca KENDİ taleplerini görür: izin nedenleri ("Doktor raporu" gibi) sağlık
        // bilgisi içerebilir ve KVKK kapsamında başka çalışanlarla paylaşılmamalıdır.
        if (IsWorker)
        {
            var own = CurrentEmployeeCode();
            var ownNorm = Normalize(own);
            query = query.Where(x => own != null && ListFilter.Normalize(x.Code) == ownNorm);
            ownCode = own;
        }

        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.LeaveType, x => x.Reason);
        query = query.WhereEquals(leaveType, x => x.LeaveType);
        query = query.WhereEquals(status, x => x.Status);

        var (items, pager) = query.OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id).ToPage(page);
        return View(new LeaveRequestsViewModel(items, pager, search ?? string.Empty,
            string.IsNullOrWhiteSpace(status) ? "Tümü" : status.Trim(),
            string.IsNullOrWhiteSpace(leaveType) ? "Tümü" : leaveType.Trim(),
            types, ownCode));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddLeaveRequest(string? code, string? employeeName, string? leaveType, string? startDate, string? endDate, string? reason)
    {
        // Operatör yalnızca KENDİ adına talep açabilir: sicil ve ad formdan değil, oturumdaki
        // kullanıcının bağlı personel kartından alınır. (Eskiden başkası adına talep açılabiliyordu.)
        if (IsWorker)
        {
            code = CurrentEmployeeCode();
            employeeName = User.Identity?.Name;
            if (code is null)
            {
                TempData["ErrorMessage"] = "Hesabınız bir personel kartına bağlı değil. İzin talebi için yöneticinizle görüşün.";
                return RedirectToAction(nameof(LeaveRequests));
            }
        }

        Flash(_leaves.Create(code, employeeName, leaveType, startDate, endDate, reason, AuditActor.From(User)));
        return RedirectToAction(nameof(LeaveRequests));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public IActionResult SetLeaveStatus(int id, string? status)
    {
        Flash(_leaves.SetStatus(id, status, CurrentEmployeeCode(), AuditActor.From(User)));
        return RedirectToAction(nameof(LeaveRequests));
    }

    private void Flash(OperationResult result) =>
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
}
