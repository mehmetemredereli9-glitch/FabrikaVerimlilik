using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Güvenlik kontrolleri, uygulamanın tamamı üzerinden: CSRF, XSS, SQL enjeksiyonu, giriş hız sınırı, güvenlik
/// başlıkları, loglarda şifre olmaması ve OpenTelemetry'nin gerçekten kurulması.
/// </summary>
public partial class SecurityTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public SecurityTests(TestAppFactory factory) => _factory = factory;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private static async Task<string> TokenAsync(HttpClient client, string pageUrl) =>
        TokenPattern().Match(await client.GetStringAsync(pageUrl)).Groups[1].Value;

    // ------------------------------------------------------------------ CSRF

    [Theory]
    [InlineData("/Portal/AddMasterCode")]
    [InlineData("/Portal/CloseShift")]
    [InlineData("/Portal/ToggleShiftLock")]
    [InlineData("/Portal/DeleteRecord")]
    [InlineData("/Users/Create")]
    public async Task FormPost_WithoutAntiforgeryToken_IsRejected(string url)
    {
        var client = _factory.CreateClientAs(AppRoles.Admin);

        var response = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "1" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ------------------------------------------------------------------ XSS

    [Fact]
    public async Task UserInput_IsHtmlEncoded_AndScriptsAreBlockedByCsp()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);
        const string payload = "<script>alert('xss')</script> Pres arızası";

        var post = await client.PostAsync("/Portal/AddSupportTicket", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["subject"] = payload, ["module"] = "Genel", ["priority"] = "Orta",
            ["__RequestVerificationToken"] = await TokenAsync(client, "/Portal/Support")
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);

        var page = await client.GetAsync("/Portal/Support");
        var html = await page.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert('xss')</script>", html);
        Assert.Contains("&lt;script&gt;", html);

        // İkinci savunma hattı: tarayıcı sayfaya gömülü betiği zaten çalıştırmaz.
        var csp = string.Join(" ", page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", csp);
    }

    // ------------------------------------------------------------------ SQL enjeksiyonu

    [Theory]
    [InlineData("/Portal/Support?search=' OR '1'='1")]
    [InlineData("/Portal/DowntimeAnalysis?search=x'; DROP TABLE OperationTaskRecords; --")]
    [InlineData("/Reports?line=HAT-01' OR 1=1 --")]
    [InlineData("/Portal/AuditLogs?actor=' OR 1=1 --&search=%25")]
    public async Task InjectionStrings_AreTreatedAsPlainText(string url)
    {
        var client = _factory.CreateClientAs(AppRoles.Admin);

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // hata yok, veritabanı sorguya parametre olarak gider
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Portal/DowntimeAnalysis")).StatusCode); // tablo yerinde
    }

    [Fact]
    public async Task Api_InjectionInQuery_IsRejectedOrHarmless_NeverAServerError()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);

        var response = await client.GetAsync("/api/v1/shift-closures?line=' OR 1=1 --&from=2026-01-01");

        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"Beklenmeyen: {response.StatusCode}");
    }

    // ------------------------------------------------------------------ Güvenlik başlıkları

    [Fact]
    public async Task Pages_SendSecurityHeaders()
    {
        var response = await _factory.CreateClient().GetAsync("/Account/Login");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    // ------------------------------------------------------------------ Giriş hız sınırı

    [Fact]
    public async Task LoginEndpoint_IsRateLimited()
    {
        // Ayrı bir uygulama örneği: sınır 5 (izin verilen en düşük değer), diğer testleri etkilemez.
        using var factory = new TestAppFactory { Settings = new Dictionary<string, string?> { ["Security:LoginRateLimitPerMinute"] = "5" } };
        var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();

        for (var i = 0; i < 6; i++)
        {
            var response = await client.PostAsync("/Account/Login",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = "x", ["password"] = "y" }));
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses.Take(5), s => Assert.NotEqual(HttpStatusCode.TooManyRequests, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[5]);
    }

    // ------------------------------------------------------------------ Loglarda hassas veri

    [Fact]
    public async Task Passwords_NeverAppearInLogs()
    {
        var logs = new ConcurrentQueue<string>();
        using var factory = new TestAppFactory { CapturedLogs = logs };
        var client = factory.CreateBrowserClient();
        const string secret = "GizliSifre-7Q2x!";

        for (var i = 0; i < 6; i++) // hesabı kilitleyecek kadar hatalı deneme: uyarı logu da üretilir
        {
            await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = "selin.dogan", ["password"] = secret + i,
                ["__RequestVerificationToken"] = await TokenAsync(client, "/Account/Login")
            }));
        }

        Assert.NotEmpty(logs);
        Assert.Contains(logs, l => l.Contains("kilitlendi")); // kilit olayı loglanıyor...
        Assert.DoesNotContain(logs, l => l.Contains(secret)); // ...ama şifre asla
    }

    // ------------------------------------------------------------------ OpenTelemetry

    [Fact]
    public void OpenTelemetry_IsWired_OnlyWhenAnEndpointIsConfigured()
    {
        using var withOtel = new TestAppFactory
        {
            Settings = new Dictionary<string, string?> { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:4317" }
        };
        Assert.NotNull(withOtel.Services.GetService<MeterProvider>());
        Assert.NotNull(withOtel.Services.GetService<TracerProvider>());

        Assert.Null(_factory.Services.GetService<MeterProvider>()); // ayar yoksa dış bağlantı da yok
    }
}
