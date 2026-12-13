using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>İzin talepleri, onay akışı ve izin bakiyeleri.</summary>
[Route("Portal/[action]")]
public sealed class LeaveController(LeaveService leaves) : PortalControllerBase
{
    public async Task<IActionResult> LeaveRequests(string? search, string? status, string? leaveType,
        CancellationToken cancellationToken, int page = 1) =>
        View(await leaves.ListAsync(search, status, leaveType, page, IsWorker, CurrentEmployeeCode(), cancellationToken));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddLeaveRequest(string? code, string? employeeName, string? leaveType, string? startDate,
        string? endDate, string? reason, CancellationToken cancellationToken)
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

        Flash(await leaves.CreateAsync(code, employeeName, leaveType, startDate, endDate, reason, AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(LeaveRequests));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> SetLeaveStatus(int id, string? status, CancellationToken cancellationToken)
    {
        Flash(await leaves.SetStatusAsync(id, status, CurrentEmployeeCode(), AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(LeaveRequests));
    }
}
