using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>Üretim hatları (tek kaynak). Tüm roller okuyabilir; ekleme/pasife alma ekrandan yapılır.</summary>
[ApiController]
[Route(ApiConventions.RoutePrefix + "/lines")]
[Tags("Üretim Hatları")]
public sealed class LinesApiController : ControllerBase
{
    private readonly AppDbContext _db;

    public LinesApiController(AppDbContext db) => _db = db;

    /// <param name="includeInactive">true: pasif hatlar da listelenir.</param>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ProductionLineDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IReadOnlyList<ProductionLineDto>> List(bool includeInactive = false) =>
        await _db.ProductionLines.AsNoTracking()
            .Where(l => includeInactive || l.IsActive)
            .OrderBy(l => l.Code)
            .Select(l => new ProductionLineDto(l.Code, l.Name, l.TargetUnitsPerHour, l.IsActive))
            .ToListAsync(HttpContext.RequestAborted);
}
