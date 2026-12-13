using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.ViewComponents;

/// <summary>Operatörün kendi hattı: büyük durum, vardiya üretim/hedef ilerlemesi ve dokunmatik düğmeler.</summary>
public sealed class LineStatusViewComponent(AppDbContext db, MachineStateStore machines, IOptions<MachineOptions> options, TimeProvider clock) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string? line, int? days, string controller, string action, bool showActions)
    {
        var lines = await db.ProductionLines.AsNoTracking().Where(l => l.IsActive).OrderBy(l => l.Code).ToListAsync();
        var mine = lines.FirstOrDefault(l => string.Equals(l.Code, line, StringComparison.OrdinalIgnoreCase));
        var state = mine is null || !options.Value.Enabled ? null : machines.Get(mine.Code);

        return View(new LineStatusModel(
            lines.Select(l => l.Code).ToList(),
            mine?.Code,
            state,
            state is null ? 0 : machines.ShiftProduced(state.LineCode),
            (mine?.TargetUnitsPerHour ?? 0) * ShiftCalendar.ShiftHours,
            ShiftCalendar.Containing(clock.UtcNowDateTime()).Name,
            days, controller, action, showActions));
    }
}

public sealed record LineStatusModel(
    IReadOnlyList<string> Lines, string? Line, MachineLineState? State, long Produced, long Target,
    string ShiftName, int? Days, string Controller, string Action, bool ShowActions);
