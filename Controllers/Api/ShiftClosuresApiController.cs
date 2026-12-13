using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>
/// Vardiya kapanışları. Kapanış, ekrandakiyle aynı ShiftClosureService'ten geçer: aynı doğrulama,
/// aynı kilit kuralları, aynı denetim izi. API ayrı bir "arka kapı" değildir.
/// </summary>
/// <remarks>
/// CSRF: API, oturum çerezini kullanır. Çerez SameSite=Strict olduğu için başka bir siteden gelen
/// isteğe eklenmez; ayrıca POST yalnızca application/json kabul eder (HTML formu JSON gönderemez).
/// </remarks>
[ApiController]
[Route(ApiConventions.RoutePrefix + "/shift-closures")]
[Authorize(Roles = AppRoles.AdminOrEngineer)]
[Tags("Vardiya Kapanışı")]
public sealed class ShiftClosuresApiController : ControllerBase
{
    private const int MaxPageSize = 200;

    private readonly AppDbContext _db;
    private readonly ShiftClosureService _closures;

    public ShiftClosuresApiController(AppDbContext db, ShiftClosureService closures)
    {
        _db = db;
        _closures = closures;
    }

    /// <summary>Kapanışlar, en yeniden eskiye. Sayfalıdır.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ShiftClosureDto>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<ShiftClosureDto>> List(DateOnly? from, DateOnly? to, string? line, int page = 1, int pageSize = 50)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var filter = ShiftReportFilter.Create(from, to, line, null, this.Clock().FactoryToday());

        // Gün aralığı vardiyanın üretim gününe göre (rapor ekranıyla aynı).
        var query = _db.ShiftClosures.AsNoTracking().Where(c => c.ShiftDate >= filter.From && c.ShiftDate <= filter.To);
        if (filter.LineCode is not null)
            query = query.Where(c => c.LineCode.ToUpper() == filter.LineCode);

        Response.Headers["X-Total-Count"] = (await query.CountAsync(HttpContext.RequestAborted)).ToString();

        var items = await query.OrderByDescending(c => c.ShiftDate).ThenByDescending(c => c.ClosedAt).ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(HttpContext.RequestAborted);
        return items.Select(ShiftClosureDto.From).ToList();
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType<ShiftClosureDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShiftClosureDto>> Get(int id)
    {
        var closure = await _db.ShiftClosures.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, HttpContext.RequestAborted);
        return closure is null ? NotFound() : ShiftClosureDto.From(closure);
    }

    /// <summary>Vardiyayı kapatır ve kilitler. Kilitli bir kapanış tekrar gönderilirse 409 döner.
    /// Kilidi açılmış kaydın revizyonunda okunan sürüm (revision) gönderilir; eksik ya da eskiyse 409.</summary>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType<ShiftClosureDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ShiftClosureDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close([FromBody] CloseShiftApiRequest request)
    {
        var result = await _closures.CloseShiftAsync(
            new CloseShiftRequest(request.ShiftCode, request.ShiftName, request.LineCode, request.PlannedUnits,
                request.ProducedUnits, request.ScrapUnits, request.DowntimeMinutes, request.Notes, request.ShiftDate, request.ShiftNo,
                BreakMinutes: request.BreakMinutes, PlannedStopMinutes: request.PlannedStopMinutes, Revision:
                request.Revision),
            AuditActor.From(User));

        if (!result.Success)
            return Problem(title: result.Message, statusCode: result.IsConflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest);

        var saved = await _db.ShiftClosures.AsNoTracking().FirstAsync(c => c.Id == result.ClosureId, HttpContext.RequestAborted);

        // Kilidi açılmış kaydın revizyonu yeni kaynak yaratmaz: 200 OK. Yeni kapanış: 201 Created.
        return result.IsRevision
            ? Ok(ShiftClosureDto.From(saved))
            : CreatedAtAction(nameof(Get), new { id = saved.Id }, ShiftClosureDto.From(saved));
    }
}
