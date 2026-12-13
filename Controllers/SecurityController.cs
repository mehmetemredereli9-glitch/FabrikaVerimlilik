using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Güvenlik olayları (denetim izinden süzülmüş tek liste).</summary>
[Authorize(Roles = AppRoles.Admin)]
public class SecurityController : Controller
{
    private const int PageSize = 50;
    private readonly AppDbContext _db;

    public SecurityController(AppDbContext db) => _db = db;

    public async Task<IActionResult> Index(string? type, string? actor, DateOnly? from, DateOnly? to, int page = 1)
    {
        var actions = type is not null && SecurityEvents.Types.TryGetValue(type, out var selected)
            ? selected
            : SecurityEvents.Types.Values.SelectMany(a => a).ToArray();

        var query = _db.AuditLogs.AsNoTracking().Where(x => actions.Contains(x.Action));
        if (!string.IsNullOrWhiteSpace(actor))
        {
            var name = ListFilter.Normalize(actor.Trim());
            query = query.Where(x => x.UserKey.Contains(name));
        }
        if (from is { } f)
        {
            var start = FactoryTime.DayStartUtc(f);
            query = query.Where(x => x.CreatedAt >= start);
        }
        if (to is { } t)
        {
            var end = FactoryTime.DayStartUtc(t.AddDays(1));
            query = query.Where(x => x.CreatedAt < end);
        }

        var total = await query.CountAsync(HttpContext.RequestAborted);
        page = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var rows = await query.OrderByDescending(x => x.Id).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(HttpContext.RequestAborted);

        return View(new SecurityEventsViewModel(rows, type, actor, from, to, new PageInfo(page, Math.Max(1, (total + PageSize - 1) / PageSize), total)));
    }
}
