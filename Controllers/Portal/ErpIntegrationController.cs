using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>ERP entegrasyonu ekranı: iş emirleri ve ilerlemeleri, ERP'ye giden mesaj kuyruğu, başarısız mesajı yeniden deneme.</summary>
[Route("Portal/[action]")]
public sealed class ErpIntegrationController(AppDbContext db, AuditTrail audit, ErpOverviewService overview, ErpOutboxProcessor outbox)
    : PortalControllerBase(db, audit)
{
    [HttpGet]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public async Task<IActionResult> Erp(string? status, CancellationToken cancellationToken)
    {
        return View(new ErpPageViewModel(await overview.BuildAsync(status, cancellationToken),
            string.IsNullOrWhiteSpace(status) ? "Tümü" : status.Trim()));
    }

    /// <summary>Başarısız mesajı yeniden kuyruğa alır (ERP tarafındaki sorun giderildikten sonra).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> RetryErpMessage(int id, CancellationToken cancellationToken)
    {
        var result = await outbox.RetryAsync(id, AuditActor.From(User), cancellationToken);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Erp));
    }

    /// <summary>Başarısız mesajdan gerekçeyle vazgeçer (yalnızca Admin): vardiyanın sonraki mesajları serbest kalır.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> DiscardErpMessage(int id, string? reason, CancellationToken cancellationToken)
    {
        var result = await outbox.DiscardAsync(id, reason, AuditActor.From(User), cancellationToken);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Erp));
    }
}
