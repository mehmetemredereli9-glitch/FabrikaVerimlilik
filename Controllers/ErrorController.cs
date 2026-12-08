using System.Diagnostics;
using FabrikaVerimlilik.Controllers.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Hata sayfaları. Giriş yapmamış kullanıcı da görebilmeli (AllowAnonymous) ve kendi
/// layout'unu kullanır: hata ana layout'un içinde oluşmuş olabilir.
/// </summary>
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public class ErrorController : Controller
{
    /// <summary>Yakalanmamış istisna (yalnızca Production'da; Development'ta ayrıntılı hata sayfası çıkar).</summary>
    [Route("Error")]
    public IActionResult Error() => Page(500);

    /// <summary>404, 403 vb. gövdesiz durum kodları buraya yeniden yönlendirilir (UseStatusCodePagesWithReExecute).</summary>
    [Route("Error/{code:int}")]
    public IActionResult Status(int code) => Page(code);

    private IActionResult Page(int code)
    {
        var (title, message) = code switch
        {
            404 => ("Sayfa bulunamadı", "Aradığınız sayfa taşınmış, silinmiş ya da adres hatalı yazılmış olabilir."),
            401 => ("Oturum açmanız gerekiyor", "Bu işlem için önce giriş yapın."),
            403 => ("Erişim engellendi", "Bu sayfayı görüntüleme yetkiniz yok."),
            405 => ("Yöntem desteklenmiyor", "Bu adres, gönderilen HTTP yöntemini (GET, POST...) kabul etmiyor."),
            409 => ("Çakışma", "Kayıt başka bir işlemle değişmiş ya da kilitli."),
            415 => ("Desteklenmeyen içerik türü", "Bu adres yalnızca application/json kabul eder."),
            429 => ("Çok fazla istek", "Kısa sürede çok fazla deneme yapıldı. Bir dakika sonra tekrar deneyin."),
            400 => ("Geçersiz istek", "Gönderilen istek işlenemedi. Sayfayı yenileyip tekrar deneyin."),
            _ => ("Beklenmeyen bir hata oluştu", "İşlem tamamlanamadı. Sorun devam ederse sistem yöneticisine hata kodunu iletin.")
        };

        Response.StatusCode = code;

        // API istemcileri HTML değil, standart JSON hata gövdesi (RFC 9457 ProblemDetails) alır.
        var originalPath = HttpContext.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath
                        ?? HttpContext.Features.Get<IExceptionHandlerPathFeature>()?.Path;
        if (originalPath is not null && ApiConventions.IsApiPath(originalPath))
            return Problem(title: title, detail: message, statusCode: code);

        ViewBag.Code = code;
        ViewBag.Title = title;
        ViewBag.Message = message;
        // Destek talebinde hata kaydını loglarda bulmak için istek kimliği gösterilir (iç ayrıntı gösterilmez).
        ViewBag.RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
        return View("Status");
    }
}
