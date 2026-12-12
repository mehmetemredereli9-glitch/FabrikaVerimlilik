using System.Net;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Rol tabanlı erişim, gerçek HTTP istekleriyle: hangi rol hangi ekranı açabilir?
/// Bir controller'dan [Authorize] satırı silinirse ya da yanlış rol yazılırsa bu testler kırılır.
/// </summary>
public class AuthorizationTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public AuthorizationTests(TestAppFactory factory) => _factory = factory;

    // Yalnızca Admin
    public static TheoryData<string> AdminOnlyPages => new()
    {
        "/Users",
        "/Portal/Stations",
        "/Portal/AuditLogs",
        "/Portal/Personnel",
        "/Portal/Teams",
        "/Portal/Branches",
        "/Portal/WorkSchedules",
        "/Portal/OvertimeRules",
        "/Enterprise"
    };

    // Admin ve Mühendis
    public static TheoryData<string> ManagerPages => new()
    {
        "/Reports",
        "/Portal/ShiftClosures"
    };

    // Herkes (giriş yapmış)
    public static TheoryData<string> CommonPages => new()
    {
        "/",
        "/Portal/Attendance",
        "/Portal/LeaveRequests",
        "/Portal/Tasks",
        "/Portal/DowntimeAnalysis",
        "/Portal/LateArrivals",
        "/Portal/MasterCodes",
        "/Portal/Support",
        "/Portal/Settings",
        "/Portal/UserGuide"
    };

    [Theory]
    [MemberData(nameof(CommonPages))]
    [MemberData(nameof(AdminOnlyPages))]
    public async Task Anonymous_IsRedirectedToLogin(string url)
    {
        var response = await _factory.CreateClientAs(role: null).GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [MemberData(nameof(AdminOnlyPages))]
    [MemberData(nameof(ManagerPages))]
    public async Task Worker_IsForbidden_OnManagementPages(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Worker).GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(AdminOnlyPages))]
    public async Task Engineer_IsForbidden_OnAdminOnlyPages(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Engineer).GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(ManagerPages))]
    [MemberData(nameof(CommonPages))]
    public async Task Engineer_CanOpen_ManagerAndCommonPages(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Engineer).GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(AdminOnlyPages))]
    [MemberData(nameof(ManagerPages))]
    [MemberData(nameof(CommonPages))]
    public async Task Admin_CanOpen_EveryPage(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Admin).GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(CommonPages))]
    public async Task Worker_CanOpen_CommonPages(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Worker).GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthEndpoint_IsAnonymous_AndRevealsNothing()
    {
        // İzleme araçları giriş yapmadan kontrol edebilmeli; yanıt yalnızca durum kelimesi olmalı.
        var response = await _factory.CreateClientAs(null).GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Worker_CannotExportShiftClosures()
    {
        // Ekran ve REST API aynı kuralı uygular: kapanış verisi yönetici / mühendis içindir.
        var response = await _factory.CreateClientAs(AppRoles.Worker).GetAsync("/Portal/ExportShiftClosuresCsv");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UnknownPage_Returns404_WithFriendlyPage()
    {
        var response = await _factory.CreateClientAs(AppRoles.Worker).GetAsync("/boyle-bir-sayfa-yok");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Sayfa bulunamadı", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EveryResponse_HasSecurityHeaders()
    {
        var response = await _factory.CreateClientAs(role: null).GetAsync("/Account/Login");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.True(response.Headers.Contains("Referrer-Policy"));
    }

    [Fact]
    public async Task ContentSecurityPolicy_AllowsOnlyOwnScripts()
    {
        var response = await _factory.CreateClientAs(AppRoles.Admin).GetAsync("/");
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        Assert.Contains("script-src 'self'", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    /// <summary>
    /// CSP gömülü betiği engellediği için sayfalarda onclick="..." ya da içerikli &lt;script&gt; kalırsa o özellik
    /// tarayıcıda sessizce çalışmaz. Bu test, böyle bir kodun geri gelmesini derleme anında yakalar.
    /// (Yalnızca src'li betikler ve çalıştırılmayan application/json veri blokları serbest.)
    /// </summary>
    [Theory]
    [MemberData(nameof(AdminOnlyPages))]
    [MemberData(nameof(ManagerPages))]
    [MemberData(nameof(CommonPages))]
    public async Task Pages_HaveNoInlineScriptOrEventHandlers(string url)
    {
        var html = await _factory.CreateClientAs(AppRoles.Admin).GetStringAsync(url);

        Assert.DoesNotMatch(@"\son[a-z]+\s*=\s*[""']", html);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cdn.jsdelivr", html);
        foreach (System.Text.RegularExpressions.Match tag in System.Text.RegularExpressions.Regex.Matches(html, "<script(?<attrs>[^>]*)>"))
        {
            var attrs = tag.Groups["attrs"].Value;
            Assert.True(attrs.Contains("src=") || attrs.Contains("application/json"), $"{url}: gömülü betik bulundu: {tag.Value}");
        }
    }

    [Fact]
    public async Task QuickLogin_IsDisabled_OutsideDevelopment()
    {
        // Demo hızlı giriş düğmesi canlı ortamda şifresiz giriş kapısı olmamalı.
        var response = await _factory.CreateClientAs(role: null).GetAsync("/Account/Login");
        var html = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("QuickLogin", html);
    }

    [Fact]
    public async Task QuickLogin_IsShown_OnPublicDemoServer()
    {
        // Herkese açık demo sunucusu (render.yaml) Demo__QuickLogin=true ile tek tıkla girişi açar.
        using var demo = new TestAppFactory { Settings = new Dictionary<string, string?> { ["Demo:QuickLogin"] = "true" } };
        var html = await (await demo.CreateClientAs(role: null).GetAsync("/Account/Login")).Content.ReadAsStringAsync();

        Assert.Contains("QuickLogin", html);
    }
}
