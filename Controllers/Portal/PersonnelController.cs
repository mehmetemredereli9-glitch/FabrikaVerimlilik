using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Personel listesi ve operatör / mühendis ekipleri. Yalnızca Admin. İş mantığı PersonnelService'te.</summary>
[Route("Portal/[action]")]
public sealed class PersonnelController(PersonnelService personnel) : PortalControllerBase
{
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> Personnel(string? search, string? status, string? team, string? role,
        CancellationToken cancellationToken, int page = 1) =>
        View(await personnel.ListAsync(search, status, team, role, page, cancellationToken));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddPersonnel(string code, string fullName, string role, string teamName, string branch,
        CancellationToken cancellationToken)
    {
        Flash(await personnel.AddAsync(code, fullName, role, teamName, branch, AuditActor.From(User), cancellationToken));
        return RedirectToAction(nameof(Personnel));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    [BlockedInPublicDemo(DemoAccountCardsOnly = true)]
    public async Task<IActionResult> TogglePersonnel(int id, CancellationToken cancellationToken)
    {
        await personnel.ToggleAsync(id, AuditActor.From(User), cancellationToken);
        return RedirectToAction(nameof(Personnel));
    }

    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> Teams(string? search, string? line, CancellationToken cancellationToken) =>
        View(await personnel.TeamsAsync(search, line, cancellationToken));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AddTeam(string code, string name, string leader, string lineAssigned, int memberCount,
        CancellationToken cancellationToken)
    {
        await personnel.AddTeamAsync(code, name, leader, lineAssigned, memberCount, AuditActor.From(User), cancellationToken);
        return RedirectToAction(nameof(Teams));
    }
}
