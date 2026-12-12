using System.Security.Claims;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QRCoder;

namespace FabrikaVerimlilik.Controllers;

public partial class AccountController
{
    // Şifre doğrulandı, kod bekleniyor: 5 dakikalık, şifrelenmiş ve güvenlik damgasına bağlı jeton.
    private ITimeLimitedDataProtector MfaTicket =>
        HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Mfa.Ticket").ToTimeLimitedDataProtector();

    private MfaService MfaSvc => HttpContext.RequestServices.GetRequiredService<MfaService>();

    private IActionResult AskForCode(AuthenticatedUser user, string? returnUrl) => View("Mfa", new MfaViewModel(
        MfaTicket.Protect($"{user.UserName}\n{user.SecurityStamp}\n{returnUrl}", TimeSpan.FromMinutes(5))));

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Mfa(string? ticket, string? code)
    {
        string[] parts;
        try { parts = MfaTicket.Unprotect(ticket ?? string.Empty).Split('\n', 3); }
        catch (System.Security.Cryptography.CryptographicException) { return RedirectToAction(nameof(Login)); }

        var user = await MfaSvc.FindAsync(parts[0]);
        if (user is null || !user.IsActive || user.Employee is { IsActive: false } || user.SecurityStamp != parts[1])
            return RedirectToAction(nameof(Login));

        var result = await MfaSvc.VerifyAsync(user, code);
        if (result is MfaCodeResult.Invalid or MfaCodeResult.LockedOut)
        {
            var locked = result == MfaCodeResult.LockedOut;
            await WriteAuditAsync(user.UserName, "-",
                locked ? SecurityEvents.Locked : SecurityEvents.MfaFailed, "İkinci adım doğrulama kodu reddedildi.");
            return locked
                ? View(nameof(Login), new LoginViewModel(parts[2], InvalidLoginMessage))
                : View(nameof(Mfa), new MfaViewModel(ticket!, "Kod doğrulanamadı."));
        }

        var signedIn = (await _auth.FindActiveUserAsync(user.UserName))!;
        if (result == MfaCodeResult.Recovery)
            await WriteAuditAsync(user.UserName, signedIn.RoleLabel, SecurityEvents.MfaRecoveryUsed, "Girişte kurtarma kodu kullanıldı.");

        await SignInUserAsync(signedIn with { MustChangePassword = user.MustChangePassword }, method: "şifre ve doğrulama koduyla");
        return AfterSignIn(signedIn with { MustChangePassword = user.MustChangePassword }, parts[2]);
    }

    [HttpGet]
    public async Task<IActionResult> MfaSetup()
    {
        var user = await MfaSvc.FindAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return user is null ? NotFound() : View(SetupModel(user));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> MfaEnable(string? secret, string? password, string? code)
    {
        var user = await MfaSvc.FindAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (user is null || user.TotpSecret is not null || string.IsNullOrEmpty(secret) || secret.Length != 32)
            return RedirectToAction(nameof(MfaSetup));

        // Açık bırakılmış oturumdan başkasının telefonu bağlanamasın diye şifre yeniden istenir.
        if (!await PasswordMatchesAsync(user, password))
            return View(nameof(MfaSetup), SetupModel(user, "Şifre hatalı.", secret));

        var codes = await MfaSvc.EnableAsync(user, secret, code);
        if (codes is null)
            return View(nameof(MfaSetup), SetupModel(user, "Kod doğrulanamadı; telefonun saatini kontrol edin.", secret));

        await WriteAuditAsync(DisplayName(), User.FindFirstValue(AppClaims.RoleTitle) ?? "-", SecurityEvents.MfaEnabled, user.UserName);
        await SignInUserAsync((await _auth.FindActiveUserAsync(user.UserName))!, writeAudit: false);
        return View(nameof(MfaSetup), new MfaSetupViewModel(true, null, null, codes));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> MfaDisable(string? password, string? code)
    {
        var user = await MfaSvc.FindAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (user?.TotpSecret is null)
            return RedirectToAction(nameof(MfaSetup));

        if (!await PasswordMatchesAsync(user, password)
            || await MfaSvc.VerifyAsync(user, code) is MfaCodeResult.Invalid or MfaCodeResult.LockedOut)
            return View(nameof(MfaSetup), SetupModel(user, "Şifre ya da kod hatalı."));

        MfaService.Clear(user);
        await WriteAuditAsync(DisplayName(), User.FindFirstValue(AppClaims.RoleTitle) ?? "-", SecurityEvents.MfaDisabled, user.UserName);
        await SignInUserAsync((await _auth.FindActiveUserAsync(user.UserName))!, writeAudit: false);
        return RedirectToAction(nameof(MfaSetup));
    }

    private Task<bool> PasswordMatchesAsync(SystemUser user, string? password) => _auth.CheckPasswordAsync(user, password);

    private static MfaSetupViewModel SetupModel(SystemUser user, string? error = null, string? secret = null)
    {
        if (user.TotpSecret is not null)
            return new MfaSetupViewModel(true, null, null, null, error);

        secret ??= Totp.NewSecret();
        using var data = QRCodeGenerator.GenerateQrCode(Totp.Uri(user.UserName, secret), QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(5);
        return new MfaSetupViewModel(false, secret, "data:image/png;base64," + Convert.ToBase64String(png), null, error);
    }
}
