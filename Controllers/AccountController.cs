using System.Security.Claims;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    private readonly AppDbContext _db;

    public AccountController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        ViewBag.ReturnUrl = returnUrl;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(string username, string password, string? returnUrl = null)
    {
        var user = (username ?? string.Empty).Trim().ToLowerInvariant();

        var accounts = new Dictionary<string, (string FullName, string Role, string RoleTitle, string Sicil, string Department)>
        {
            ["admin"] = ("Selin Do\u011fan", "Yonetici", "Fabrika M\u00fcd\u00fcr\u00fc / \u0130K", "SF-301", "\u00dcretim Y\u00f6netimi"),
            ["muhendis"] = ("Zeynep Ko\u00e7", "Muhendis", "Vardiya M\u00fchendisi", "MH-202", "Montaj & Hat Operasyon"),
            ["operator"] = ("Mehmet Kaya", "Operator", "K\u0131demli Hat Operat\u00f6r\u00fc", "OP-101", "HAT-01 Montaj")
        };

        if (!accounts.TryGetValue(user, out var info) || string.IsNullOrWhiteSpace(password))
        {
            ViewBag.Error = "Ge\u00e7ersiz kullan\u0131c\u0131 ad\u0131 veya \u015fifre. A\u015fa\u011f\u0131daki kurumsal hesaplardan biriyle tek t\u0131kla giri\u015f yapabilirsiniz.";
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        await SignInUserAsync(info.FullName, info.Role, info.RoleTitle, info.Sicil, info.Department);

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Index", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> QuickLogin(string preset)
    {
        var (fullName, role, roleTitle, sicil, dept) = preset switch
        {
            "muhendis" => ("Zeynep Ko\u00e7", "Muhendis", "Vardiya M\u00fchendisi", "MH-202", "Montaj & Hat Operasyon"),
            "operator" => ("Mehmet Kaya", "Operator", "K\u0131demli Hat Operat\u00f6r\u00fc", "OP-101", "HAT-01 Montaj"),
            _ => ("Selin Do\u011fan", "Yonetici", "Fabrika M\u00fcd\u00fcr\u00fc / \u0130K", "SF-301", "\u00dcretim Y\u00f6netimi")
        };

        await SignInUserAsync(fullName, role, roleTitle, sicil, dept);
        return RedirectToAction("Index", "Home");
    }

    private async Task SignInUserAsync(string fullName, string role, string roleTitle, string sicil, string dept)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, fullName),
            new(ClaimTypes.Role, role),
            new("RoleTitle", roleTitle),
            new("Sicil", sicil),
            new("Department", dept)
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(12) });

        _db.Database.EnsureCreated();
        _db.AuditLogs.Add(new AuditLogRecord
        {
            UserName = $"{fullName} ({sicil})",
            Role = roleTitle,
            Module = "Kimlik Do\u011frulama",
            Action = "Oturum A\u00e7\u0131ld\u0131",
            Detail = $"{dept} yetki profiliyle sisteme giri\u015f yap\u0131ld\u0131."
        });
        _db.SaveChanges();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    public IActionResult AccessDenied()
    {
        return View();
    }
}