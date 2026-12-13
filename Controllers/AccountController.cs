using System.Security.Claims;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

// Dikkat: [AllowAnonymous] sınıfın tamamına değil, sadece giriş yapmamış kişinin
// görmesi gereken action'lara konur. Sınıf seviyesinde olsaydı [Authorize]'ı ezer ve
// şifre değiştirme ekranı da herkese açık olurdu.
public partial class AccountController : Controller
{
    private readonly AppDbContext _db;
    private readonly UserAuthService _auth;
    private readonly AuditTrail _audit;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public AccountController(AppDbContext db, UserAuthService auth, AuditTrail audit, IWebHostEnvironment env, IConfiguration config)
    {
        _db = db;
        _auth = auth;
        _audit = audit;
        _env = env;
        _config = config;
    }

    /// <summary>Hızlı demo girişi: geliştirmede hep açık; canlı ortamda yalnızca herkese açık demo sunucusunda (Demo:QuickLogin=true).</summary>
    public static bool QuickLoginEnabled(IWebHostEnvironment env, IConfiguration config) =>
        env.IsDevelopment() || BlockedInPublicDemoAttribute.IsPublicDemo(config);

    // ----------------------------------------------------------------------------------
    // Giriş
    // ----------------------------------------------------------------------------------

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToAction("Index", "Home");

        return View(new LoginViewModel(returnUrl));
    }

    private const string InvalidLoginMessage =
        "Kullanıcı adı veya şifre hatalı. Art arda hatalı denemelerde hesap güvenlik için 15 dakika kilitlenir.";

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(string? username, string? password, string? returnUrl = null)
    {
        var result = await _auth.ValidateCredentialsAsync(username, password);

        if (result.Status == LoginStatus.LockedOut)
        {
            var minutesLeft = Math.Max(1, (int)Math.Ceiling((result.LockoutEnd!.Value - this.Clock().GetUtcNow()).TotalMinutes));

            await WriteAuditAsync(Truncate(username, 100), "-", SecurityEvents.Locked,
                $"{UserAuthService.MaxFailedAttempts} hatalı deneme sınırına ulaşıldı. Kilit bitimine ~{minutesLeft} dk.");

            // Kilit ekranda AYRI bir mesajla gösterilmez: aksi halde 5 deneme, kullanıcı adının var olup
            // olmadığını ele verir. Kilit bilgisi ve kalan süre denetim izinde.
            return View(new LoginViewModel(returnUrl, InvalidLoginMessage));
        }

        if (result.Status == LoginStatus.InvalidCredentials)
        {
            // Kullanıcı yok / şifre yanlış / hesap pasif: hepsine AYNI mesaj.
            // Farklı mesaj verirsek saldırgan hangi kullanıcı adlarının var olduğunu öğrenir.
            await WriteAuditAsync(Truncate(username, 100), "-", SecurityEvents.LoginFailed,
                "Kullanıcı adı veya şifre doğrulanamadı.");

            return View(new LoginViewModel(returnUrl, InvalidLoginMessage));
        }

        var user = result.User!;
        if (result.Status == LoginStatus.MfaRequired)
            return AskForCode(user, returnUrl);

        await SignInUserAsync(user);
        return AfterSignIn(user, returnUrl);
    }

    private IActionResult AfterSignIn(AuthenticatedUser user, string? returnUrl)
    {
        // İlk giriş ya da admin tarafından sıfırlanmış şifre: önce şifre değiştirilmeli.
        if (MustForcePasswordChange(user))
            return RedirectToAction(nameof(ChangePassword));

        // Open redirect koruması: sadece kendi sitemizdeki adreslere yönlendir.
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Index", "Home");
    }

    /// <summary>
    /// Demo için tek tıkla giriş. Şifre sormadığı için YALNIZCA Development ortamında ya da
    /// Demo:QuickLogin=true verilmiş demo sunucusunda çalışır; gerçek kurulumda bu adres hiç yokmuş gibi 404 döner.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> QuickLogin(string? preset)
    {
        if (!QuickLoginEnabled(_env, _config))
            return NotFound();

        var userName = preset switch
        {
            "muhendis" => "zeynep.koc",
            "operator" => "mehmet.kaya",
            "saha" => "ali.yilmaz",
            _ => "selin.dogan"
        };

        var user = await _auth.FindActiveUserAsync(userName);
        if (user is null)
        {
            return View(nameof(Login), new LoginViewModel(Error: "Demo kullanıcısı veritabanında bulunamadı."));
        }

        // Demo hızlı girişinde MFA hiçbir zaman zorunlu tutulmaz.
        await SignInUserAsync(user, requireMfa: false, method: BlockedInPublicDemoAttribute.IsPublicDemo(_config)
            ? "herkese açık demo hızlı girişiyle"
            : "geliştirme ortamı hızlı demo girişiyle");
        return RedirectToAction("Index", "Home");
    }

    // ----------------------------------------------------------------------------------
    // Şifre değiştirme (giriş yapmış kullanıcılar)
    // ----------------------------------------------------------------------------------

    [HttpGet]
    public IActionResult ChangePassword()
    {
        return View(new ChangePasswordViewModel(User.HasClaim(AppClaims.MustChangePassword, "true"), new()));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")] // mevcut şifreyi deneme yanılmayla bulmaya karşı
    [BlockedInPublicDemo]
    public async Task<IActionResult> ChangePassword(string? currentPassword, string? newPassword, string? confirmPassword)
    {
        var userName = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userName))
            return RedirectToAction(nameof(Login));

        var errors = await _auth.ChangePasswordAsync(userName, currentPassword, newPassword, confirmPassword);
        if (errors.Count > 0)
        {
            return View(new ChangePasswordViewModel(User.HasClaim(AppClaims.MustChangePassword, "true"), errors));
        }

        await WriteAuditAsync(DisplayName(), User.FindFirstValue(AppClaims.RoleTitle) ?? "-",
            "Şifre Değiştirildi", $"{userName} kullanıcısı şifresini değiştirdi.");

        // Cookie'deki "MustChangePassword" bilgisini temizlemek için oturumu yenile.
        var user = await _auth.FindActiveUserAsync(userName);
        if (user is not null)
            await SignInUserAsync(user, writeAudit: false);

        TempData["SuccessMessage"] = "Şifreniz başarıyla değiştirildi.";
        return RedirectToAction("Index", "Home");
    }

    // ----------------------------------------------------------------------------------
    // Çıkış ve erişim reddi
    // ----------------------------------------------------------------------------------

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        return View();
    }

    // ----------------------------------------------------------------------------------
    // Yardımcılar
    // ----------------------------------------------------------------------------------

    private async Task SignInUserAsync(AuthenticatedUser user, bool writeAudit = true, string method = "şifre doğrulamasıyla",
        bool requireMfa = true)
    {
        // Sicil ve bölüm, hesabın BAĞLI OLDUĞU personel kartından gelir (eskiden ad soyad metniyle
        // eşleştiriliyordu). Bağlı kart yoksa "-" yazılır.
        var sicil = string.IsNullOrWhiteSpace(user.EmployeeCode) ? "-" : user.EmployeeCode;
        var department = string.IsNullOrWhiteSpace(user.Department) ? "-" : user.Department;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.UserName),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Role, user.RoleCode),
            new(AppClaims.RoleTitle, user.RoleLabel),
            new(AppClaims.Sicil, sicil),
            new(AppClaims.Department, department),
            new(AppClaims.SecurityStamp, user.SecurityStamp)
        };

        if (MustForcePasswordChange(user))
            claims.Add(new Claim(AppClaims.MustChangePassword, "true"));

        // Security:RequireAdminMfa: MFA'sı olmayan yönetici, kurulumu bitirmeden başka sayfaya geçemez.
        if (requireMfa && !user.MfaEnabled && user.RoleCode == AppRoles.Admin
            && _config.GetValue<bool>("Security:RequireAdminMfa") && !BlockedInPublicDemoAttribute.IsPublicDemo(_config))
            claims.Add(new Claim(AppClaims.MustSetupMfa, "true"));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            // IsPersistent = false: tarayıcı kapanınca oturum biter. Fabrikadaki ortak
            // bilgisayarlarda bir sonraki kişinin önceki kullanıcının oturumunda kalmasını önler.
            new AuthenticationProperties { IsPersistent = false });

        if (writeAudit)
        {
            await WriteAuditAsync($"{user.FullName} ({sicil})", user.RoleLabel, SecurityEvents.SignedIn,
                $"{user.UserName} kullanıcısı {method} giriş yaptı.");
        }
    }

    // Demoda şifre değiştirmek kapalı; zorunlu kılınsaydı şifreyle giren ziyaretçi o ekranda takılırdı.
    private bool MustForcePasswordChange(AuthenticatedUser user) =>
        user.MustChangePassword && !BlockedInPublicDemoAttribute.IsPublicDemo(_config);

    private string DisplayName()
    {
        var name = User.FindFirstValue(ClaimTypes.Name) ?? "-";
        var sicil = User.FindFirstValue(AppClaims.Sicil) ?? "-";
        return $"{name} ({sicil})";
    }

    private async Task WriteAuditAsync(string userName, string role, string action, string detail)
    {
        _audit.Add(userName, role, "Kimlik Doğrulama", action, detail);
        await _db.SaveChangesAsync(HttpContext.RequestAborted);
    }

    private static string Truncate(string? value, int max)
    {
        var v = (value ?? string.Empty).Trim();
        return v.Length <= max ? v : v[..max];
    }
}
