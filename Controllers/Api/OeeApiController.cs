using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>OEE özeti: rapor ekranıyla aynı servis ve aynı formül.</summary>
[ApiController]
[Route(ApiConventions.RoutePrefix + "/oee")]
[Authorize(Roles = AppRoles.AdminOrEngineer)]
[Tags("OEE")]
public sealed class OeeApiController : ControllerBase
{
    private readonly ShiftReportService _reports;

    public OeeApiController(ShiftReportService reports) => _reports = reports;

    /// <summary>Tarih aralığındaki vardiya kapanışlarının toplam, hat ve vardiya bazında OEE'si.</summary>
    /// <param name="from">Başlangıç günü (yyyy-MM-dd). Boşsa bitişten 29 gün önce.</param>
    /// <param name="to">Bitiş günü, dahil (yyyy-MM-dd). Boşsa bugün.</param>
    /// <param name="line">Hat kodu, örn. HAT-01. Boşsa tüm hatlar.</param>
    /// <param name="shift">Vardiya adı. Boşsa tüm vardiyalar.</param>
    [HttpGet("summary")]
    [ProducesResponseType<OeeSummaryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<OeeSummaryDto> Summary(DateOnly? from, DateOnly? to, string? line, string? shift)
    {
        var filter = ShiftReportFilter.Create(from, to, line, shift, DateOnly.FromDateTime(DateTime.Now));
        var report = await _reports.BuildAsync(filter);

        return new OeeSummaryDto(
            filter.From, filter.To, filter.LineCode, filter.ShiftName,
            OeeTotalsDto.From(report.Overall),
            report.ByLine.Select(r => new OeeGroupDto(r.Key, OeeTotalsDto.From(r.Totals))).ToList(),
            report.ByShift.Select(r => new OeeGroupDto(r.Key, OeeTotalsDto.From(r.Totals))).ToList());
    }
}
