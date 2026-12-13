using System.ComponentModel.DataAnnotations;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>ERP'nin gönderdiği iş emri.</summary>
/// <param name="ProductCode">Ürün kodu (ör. PRD-A100).</param>
/// <param name="ProductName">Ürün adı.</param>
/// <param name="LineCode">Üretileceği hat (MES'te tanımlı ve aktif olmalı).</param>
/// <param name="Quantity">Üretilecek iyi adet (1 - 1.000.000).</param>
/// <param name="DueDate">Teslim günü (yyyy-MM-dd).</param>
/// <param name="Revision">ERP'deki sürüm numarası: her değişiklikte artırılır; eski sürüm yenisinin üzerine yazamaz.</param>
/// <param name="Cancelled">true: iş emri iptal (yalnızca üretim başlamadıysa).</param>
/// <param name="IdealCycleSeconds">Ürünün ideal çevrim süresi (saniye / adet). Boşsa hattın saatlik hedefi kullanılır.</param>
public sealed record WorkOrderApiRequest(
    [Required] string ProductCode,
    [Required] string ProductName,
    [Required] string LineCode,
    int Quantity,
    DateOnly? DueDate,
    int Revision,
    bool Cancelled = false,
    double? IdealCycleSeconds = null);

/// <summary>İş emri ve MES'teki ilerlemesi.</summary>
/// <param name="OrderNo">İş emri numarası.</param>
/// <param name="ProductCode">Ürün kodu.</param>
/// <param name="ProductName">Ürün adı.</param>
/// <param name="LineCode">Hat.</param>
/// <param name="Quantity">Hedef iyi adet.</param>
/// <param name="GoodQuantity">Kilitli vardiya kapanışlarından üretilen iyi adet.</param>
/// <param name="ScrapQuantity">Fire.</param>
/// <param name="Remaining">Kalan adet.</param>
/// <param name="Percent">Tamamlanma yüzdesi.</param>
/// <param name="Closures">Bu iş emrine sayılan vardiya kapanışı sayısı.</param>
/// <param name="DueDate">Teslim günü.</param>
/// <param name="Status">Serbest / Üretimde / Tamamlandı / İptal.</param>
/// <param name="Revision">Son alınan ERP sürümü.</param>
/// <param name="UpdatedAt">Son güncelleme (UTC).</param>
public sealed record WorkOrderDto(
    string OrderNo, string ProductCode, string ProductName, string LineCode, int Quantity, int GoodQuantity,
    int ScrapQuantity, int Remaining, double Percent, int Closures, DateOnly DueDate, string Status, int Revision,
    DateTime UpdatedAt)
{
    public static WorkOrderDto From(WorkOrderProgress p) => new(
        p.Order.OrderNo, p.Order.ProductCode, p.Order.ProductName, p.Order.LineCode, p.Order.Quantity, p.GoodQuantity,
        p.ScrapQuantity, p.Remaining, p.Percent, p.Closures, p.Order.DueDate, p.Status, p.Order.Revision, p.Order.UpdatedAt);
}

/// <summary>
/// ERP → MES: iş emirleri. Kimlik doğrulama kullanıcı oturumu değil, API anahtarıdır ("X-Api-Key" başlığı);
/// anahtar yalnızca bu uç noktaları açar. Yazma işlemi PUT'tur: aynı istek tekrar gönderilirse sonuç değişmez
/// (idempotent), bu yüzden ERP ağ hatasında güvenle tekrar deneyebilir.
/// </summary>
[ApiController]
[Route(ApiConventions.RoutePrefix + "/erp/work-orders")]
[Authorize(AuthenticationSchemes = ErpApiKeyAuthenticationHandler.SchemeName, Roles = ErpApiKeyAuthenticationHandler.Role)]
[EnableRateLimiting("erp")]
[Tags("ERP Entegrasyonu")]
public sealed class WorkOrdersApiController(WorkOrderService workOrders) : ControllerBase
{
    /// <summary>İş emrini oluşturur ya da günceller.</summary>
    /// <remarks>
    /// 201: yeni iş emri. 200: güncellendi ya da zaten güncel (aynı sürüm tekrar geldi).
    /// 409: daha yeni sürüm zaten alınmış, aynı sürüm farklı içerikle geldi ya da üretimi başlamış iş emri
    /// iptal edilmek / başka hatta taşınmak istendi. 400: doğrulama hatası.
    /// </remarks>
    [HttpPut("{orderNo}")]
    [Consumes("application/json")]
    [ProducesResponseType<WorkOrderDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<WorkOrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Upsert(string orderNo, [FromBody] WorkOrderApiRequest request, CancellationToken cancellationToken)
    {
        var result = await workOrders.UpsertFromErpAsync(orderNo,
            new WorkOrderUpsert(request.ProductCode, request.ProductName, request.LineCode, request.Quantity, request.DueDate,
                request.Revision, request.Cancelled, request.IdealCycleSeconds),
            cancellationToken);

        switch (result.Outcome)
        {
            case WorkOrderUpsertOutcome.Invalid:
                foreach (var (field, messages) in result.Errors!)
                    foreach (var message in messages)
                        ModelState.AddModelError(field, message);
                return ValidationProblem(ModelState);
            case WorkOrderUpsertOutcome.Stale:
                return Problem(title: "Daha yeni bir sürüm zaten alınmış", detail: result.Message, statusCode: StatusCodes.Status409Conflict);
            case WorkOrderUpsertOutcome.Conflict:
                return Problem(title: "İş emri bu hâliyle uygulanamaz", detail: result.Message, statusCode: StatusCodes.Status409Conflict);
        }

        var saved = await workOrders.FindAsync(orderNo, cancellationToken);
        var dto = WorkOrderDto.From(saved!);
        return result.Outcome == WorkOrderUpsertOutcome.Created
            ? CreatedAtAction(nameof(Get), new { orderNo = dto.OrderNo }, dto)
            : Ok(dto);
    }

    /// <summary>İş emrinin MES'teki ilerlemesi (ERP periyodik olarak sorgulayabilir).</summary>
    [HttpGet("{orderNo}")]
    [ProducesResponseType<WorkOrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WorkOrderDto>> Get(string orderNo, CancellationToken cancellationToken)
    {
        var progress = await workOrders.FindAsync(orderNo, cancellationToken);
        return progress is null ? NotFound() : WorkOrderDto.From(progress);
    }
}
