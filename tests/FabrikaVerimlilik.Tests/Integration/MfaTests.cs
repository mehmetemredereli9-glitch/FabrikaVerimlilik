using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>TOTP (RFC 6238), iki adımlı giriş, zorunlu kılma ayarı ve güvenlik olayları.</summary>
public sealed partial class MfaTests : IDisposable
{
    private const string User = "selin.dogan";
    private readonly List<TestAppFactory> _factories = [];

    public void Dispose() => _factories.ForEach(f => f.Dispose());

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [Theory] // RFC 6238 Ek B, SHA-1 örnekleri
    [InlineData(59, "94287082")]
    [InlineData(1111111109, "07081804")]
    [InlineData(2000000000, "69279037")]
    public void Totp_MatchesRfcVectors(long unixSeconds, string expected)
    {
        var key = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal(expected, Totp.Code(key, Totp.Step(DateTimeOffset.FromUnixTimeSeconds(unixSeconds)), digits: 8));
        Assert.Equal(key, Totp.FromBase32(Totp.Base32(key)));
    }

    [Fact]
    public void Totp_RejectsReusedAndOldCodes()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var code = Totp.Code(Totp.FromBase32(secret), Totp.Step(now));

        var step = Totp.Match(secret, code, now, 0);
        Assert.Equal(Totp.Step(now), step);
        Assert.Null(Totp.Match(secret, code, now, step!.Value));
        Assert.Null(Totp.Match(secret, code, now.AddMinutes(5), 0));
    }

    private TestAppFactory Factory(Dictionary<string, string?>? settings = null)
    {
        var factory = new TestAppFactory { Settings = settings };
        _factories.Add(factory);
        using var scope = factory.CreateScopeAfterStart();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().SystemUsers
            .ExecuteUpdate(s => s.SetProperty(u => u.MustChangePassword, false));
        return factory;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string formUrl, string postUrl,
        Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(formUrl);
        fields["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value;
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string user = User) =>
        PostAsync(client, "/Account/Login", "/Account/Login",
            new() { ["username"] = user, ["password"] = DbInitializer.DemoInitialPassword });

    private static async Task<HttpResponseMessage> SecondStepAsync(HttpClient client, HttpResponseMessage page, string code)
    {
        var html = await page.Content.ReadAsStringAsync();
        return await client.PostAsync("/Account/Mfa", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value,
            ["ticket"] = Regex.Match(html, "name=\"ticket\" value=\"([^\"]+)\"").Groups[1].Value,
            ["code"] = code
        }));
    }

    private static async Task<(string Secret, List<string> Recovery)> EnableAsync(HttpClient client)
    {
        var setup = await client.GetStringAsync("/Account/MfaSetup");
        var secret = Regex.Match(setup, "name=\"secret\" value=\"([A-Z2-7]+)\"").Groups[1].Value;
        var response = await PostAsync(client, "/Account/MfaSetup", "/Account/MfaEnable", new()
        {
            ["secret"] = secret,
            ["password"] = DbInitializer.DemoInitialPassword,
            ["code"] = Totp.Code(Totp.FromBase32(secret), Totp.Step(DateTimeOffset.UtcNow))
        });
        var codes = Regex.Matches(await response.Content.ReadAsStringAsync(), "<li class=\"col\">([A-Z2-7]+)</li>")
            .Select(m => m.Groups[1].Value).ToList();
        return (secret, codes);
    }

    [Fact]
    public async Task EnabledAccount_NeedsCode_RecoveryCodeWorksOnce()
    {
        var factory = Factory();
        var owner = factory.CreateBrowserClient();
        await LoginAsync(owner);
        var (_, recovery) = await EnableAsync(owner);
        Assert.Equal(MfaService.RecoveryCodeCount, recovery.Count);

        var client = factory.CreateBrowserClient();
        var page = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode); // şifre tek başına yetmez

        page = await SecondStepAsync(client, page, "000000x");
        await SecondStepAsync(client, page, recovery[0]);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);

        var again = factory.CreateBrowserClient();
        await SecondStepAsync(again, await LoginAsync(again), recovery[0]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.GetAsync("/api/v1/me")).StatusCode);

        var events = await client.GetStringAsync("/Security?type=" + Uri.EscapeDataString("Başarısız giriş"));
        Assert.Contains("MFA Kodu Reddedildi", System.Net.WebUtility.HtmlDecode(events));
    }

    [Fact]
    public async Task WrongCodes_LockTheAccount_EvenAcrossNewPasswordLogins()
    {
        var factory = Factory();
        var owner = factory.CreateBrowserClient();
        await LoginAsync(owner);
        var (secret, _) = await EnableAsync(owner);

        var client = factory.CreateBrowserClient();
        for (var i = 0; i < UserAuthService.MaxFailedAttempts; i++)
            await SecondStepAsync(client, await LoginAsync(client), "000000x");

        // Kilitliyken doğru kod da geçmez: şifre adımı zaten reddedilir.
        var html = await (await LoginAsync(client)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("name=\"ticket\"", html);
        Assert.NotEmpty(secret);
    }

    [Fact]
    public async Task RequireAdminMfa_ForcesSetup_ForAdminOnly()
    {
        var factory = Factory(new() { ["Security:RequireAdminMfa"] = "true" });

        var admin = factory.CreateBrowserClient();
        var page = await LoginAsync(admin);
        Assert.Equal("/Account/MfaSetup", page.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/v1/me")).StatusCode);

        await EnableAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/me")).StatusCode);

        var engineer = factory.CreateBrowserClient();
        await LoginAsync(engineer, "zeynep.koc");
        Assert.Equal(HttpStatusCode.OK, (await engineer.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task AccessDenied_IsRecorded()
    {
        var factory = Factory();
        var client = factory.CreateBrowserClient();
        await LoginAsync(client, "mehmet.kaya");
        await client.GetAsync("/Security");

        using var scope = factory.CreateScopeAfterStart();
        var row = Assert.Single(scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogs
            .Where(a => a.Action == SecurityEvents.AccessDenied).ToList());
        Assert.Equal("GET /Security", row.Detail);
    }
}

file static class FactoryScope
{
    public static IServiceScope CreateScopeAfterStart(this TestAppFactory factory)
    {
        _ = factory.Server; // uygulama açılsın (veritabanı kurulsun)
        return factory.Services.CreateScope();
    }
}
