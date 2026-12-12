using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// ERP → MES istekleri için API anahtarı doğrulaması (makineden makineye; kullanıcı oturumu yok).
///  • Anahtar "X-Api-Key" başlığında gelir; Erp:InboundApiKey ile sabit sürede (timing-safe) karşılaştırılır.
///  • Anahtar tanımlı değilse gelen API kapalıdır (her istek 401).
///  • Başarılı istek "ErpSystem" rolüyle doğrulanır; bu rol yalnızca ERP uç noktalarında geçerlidir, ekranlara
///    ve diğer API'lere erişim vermez.
/// Üretimde istekler HTTPS ters vekil arkasından gelmelidir (anahtar düz metin taşınır).
/// </summary>
public sealed class ErpApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> schemeOptions,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IOptions<ErpOptions> erpOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(schemeOptions, loggerFactory, encoder)
{
    public const string SchemeName = "ErpApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string Role = "ErpSystem";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var provided) || string.IsNullOrWhiteSpace(provided))
            return Task.FromResult(AuthenticateResult.NoResult());

        var expected = erpOptions.Value.InboundApiKey;
        if (string.IsNullOrWhiteSpace(expected))
            return Task.FromResult(AuthenticateResult.Fail("ERP API anahtarı tanımlı değil (Erp:InboundApiKey)."));

        // Uzunluk farkı bile sızmasın: iki tarafın özeti karşılaştırılır.
        var match = CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(provided.ToString())),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        if (!match)
        {
            Logger.LogWarning("ERP API: geçersiz anahtarla istek ({Ip})", Context.Connection.RemoteIpAddress);
            return Task.FromResult(AuthenticateResult.Fail("Geçersiz API anahtarı."));
        }

        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "ERP"),
            new Claim(ClaimTypes.Role, Role)
        }, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
