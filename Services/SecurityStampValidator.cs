using System.Security.Claims;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Giriş cookie'si her istekte veritabanıyla karşılaştırılır. Kullanıcı pasife alınmışsa ya da
/// güvenlik damgası değişmişse (şifre sıfırlandı, rol değişti...) oturum anında sonlandırılır.
///
/// Bu kontrol olmasaydı cookie imzalı ve geçerli olduğu için, pasife alınan bir kullanıcı
/// cookie'nin süresi (8 saat) dolana kadar sistemi kullanmaya devam edebilirdi.
/// </summary>
public static class SecurityStampValidator
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var userName = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userName))
            return;

        var stampInCookie = principal!.FindFirstValue(AppClaims.SecurityStamp);

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var current = await db.SystemUsers.AsNoTracking()
            .Where(u => u.UserName == userName)
            .Select(u => new { u.IsActive, u.SecurityStamp })
            .FirstOrDefaultAsync();

        if (current is null || !current.IsActive || current.SecurityStamp != stampInCookie)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}
