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
    public async Task<IActionResult> Index(int? days)
    {
        var model = await _dashboard.BuildAsync(User, days);
        return View(model);
    }
}
