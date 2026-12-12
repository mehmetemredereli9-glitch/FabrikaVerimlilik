namespace FabrikaVerimlilik.Controllers;

/// <summary>Operatörün "Hattım" seçimi: bu cihazda çerezde hatırlanır.</summary>
internal static class LineCookie
{
    public const string Name = "fv-line";

    public static void Remember(HttpContext context, string line) =>
        context.Response.Cookies.Append(Name, line, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = context.Request.IsHttps, MaxAge = TimeSpan.FromDays(365)
        });
}
