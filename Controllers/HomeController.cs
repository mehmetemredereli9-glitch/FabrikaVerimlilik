using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

public class HomeController : Controller
{
    private readonly DashboardService _dashboard;

    public HomeController(DashboardService dashboard)
    {
        _dashboard = dashboard;
    }

    /// <param name="days">Dönem: 1 (bugün), 7 veya 30 gün. Geçersiz değer gelirse 7 gün.</param>
    /// <param name="line">Operatörün "Hattım" seçimi; bu cihazda çerezde hatırlanır.</param>
    public async Task<IActionResult> Index(int? days, string? line = null)
    {
        const string cookie = "fv-line";
        if (!string.IsNullOrWhiteSpace(line))
        {
            line = ProductionLineCatalog.Normalize(line);
            Response.Cookies.Append(cookie, line, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = Request.IsHttps, MaxAge = TimeSpan.FromDays(365)
            });
        }
        ViewData["MyLine"] = line ?? Request.Cookies[cookie];

        var model = await _dashboard.BuildAsync(User, days);
        return View(model);
    }
}
