using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Şube / fabrika tesisleri, bölümler ve hat istasyonları. Yalnızca Admin. İş mantığı FacilityService'te.</summary>
[Route("Portal/[action]")]
public sealed class FacilitiesController(FacilityService facilities) : PortalControllerBase
{
    [Authorize(Roles = AppRoles.Admin)]
    public Task<IActionResult> Locations(string? search, string? status, string? city, CancellationToken cancellationToken) =>
        Branches(search, status, city, cancellationToken);

    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> Branches(string? search, string? status, string? city, CancellationToken cancellationToken) =>
        View(await facilities.BranchesAsync(search, status, city, cancellationToken));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddBranch(string code, string name, string city, string manager, int lineCount,
        CancellationToken cancellationToken)
    {
        Flash(await facilities.AddBranchAsync(code, name, city, manager, lineCount, AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(Branches));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> ToggleBranch(int id, CancellationToken cancellationToken)
    {
        await facilities.ToggleBranchAsync(id, AuditActor.From(User), cancellationToken);
        return RedirectToAction(nameof(Branches));
    }

    /// <summary>Üretim hatları (tek kaynak). Vardiya kapanışı, duruş/fire ve görevler buradaki aktif hatları kullanır.</summary>
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> Stations(string? search, string? status, CancellationToken cancellationToken) =>
        View(await facilities.StationsAsync(search, status, cancellationToken));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddStation(string? code, string? name, int capacityPerHour, CancellationToken cancellationToken)
    {
        Flash(await facilities.AddStationAsync(code, name, capacityPerHour, AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(Stations));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> ToggleStation(int id, CancellationToken cancellationToken)
    {
        Flash(await facilities.ToggleStationAsync(id, AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(Stations));
    }
}
