using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Kullanıcı yönetimi: yalnızca Admin. İş kuralları UserManagementService içinde.</summary>
[Authorize(Roles = AppRoles.Admin)]
public sealed class UsersController : Controller
{
    private readonly UserManagementService _users;

    public UsersController(UserManagementService users)
    {
        _users = users;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var employees = await _users.AvailableEmployeesAsync();
        return View(new UsersViewModel(await _users.ListAsync(), employees));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> Create(string? userName, string? fullName, string? role, string? roleLabel, int? employeeId)
    {
        return Show(await _users.CreateAsync(userName, fullName, role, roleLabel, employeeId, AuditActor.From(User)), userName);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var user = await _users.FindAsync(id);
        if (user is null)
            return NotFound();

        return View(new UserEditViewModel(user, await _users.AvailableEmployeesAsync(user.EmployeeId)));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> Edit(int id, string? fullName, string? role, string? roleLabel, int? employeeId)
    {
        var result = await _users.UpdateAsync(id, fullName, role, roleLabel, employeeId, AuditActor.From(User), CurrentUserName());
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Edit), new { id });
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> SetActive(int id, bool isActive) =>
        Show(await _users.SetActiveAsync(id, isActive, AuditActor.From(User), CurrentUserName()));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> Unlock(int id) =>
        Show(await _users.UnlockAsync(id, AuditActor.From(User)));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> ResetMfa(int id) =>
        Show(await _users.ResetMfaAsync(id, AuditActor.From(User)));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> ResetPassword(int id)
    {
        var target = await _users.FindAsync(id);
        return Show(await _users.ResetPasswordAsync(id, AuditActor.From(User)), target?.UserName);
    }

    // ----------------------------------------------------------------------------------

    private string CurrentUserName() =>
        User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? string.Empty;

    private IActionResult Show(UserCommandResult result, string? forUser = null)
    {
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;

        // Geçici şifre bir sonraki sayfada YALNIZCA BİR KEZ gösterilir (TempData okununca silinir).
        if (result.TemporaryPassword is not null)
        {
            TempData["TemporaryPassword"] = result.TemporaryPassword;
            TempData["TemporaryPasswordUser"] = forUser?.Trim().ToLowerInvariant();
        }

        return RedirectToAction(nameof(Index));
    }
}
