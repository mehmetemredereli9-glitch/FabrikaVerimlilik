using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FabrikaVerimlilik.E2E;

// Testler yalnızca arayüz davranışına dayanır; iş kuralları tests/FabrikaVerimlilik.Tests altında sınanır.
public sealed class BrowserTests(AppFixture app) : IClassFixture<AppFixture>
{
    [BrowserFact] public Task Yonetici_girisi_ve_menusu() => RoleMenu("admin", users: 1, closures: 1);
    [BrowserFact] public Task Muhendis_girisi_ve_menusu() => RoleMenu("muhendis", users: 0, closures: 1);
    [BrowserFact] public Task Operator_girisi_ve_menusu() => RoleMenu("operator", users: 0, closures: 0);
    [BrowserFact] public Task Saha_girisi_ve_menusu() => RoleMenu("saha", users: 0, closures: 0);

    private Task RoleMenu(string preset, int users, int closures) => app.RunAsync(preset, async page =>
    {
        await Expect(page.Locator("#fvSidebar a[href='/Users']")).ToHaveCountAsync(users);
        await Expect(page.Locator("#fvSidebar a[href='/Portal/ShiftClosures']")).ToHaveCountAsync(closures);
        await Expect(page.Locator("#fvSidebar a[href='/Portal/Operator']")).ToHaveCountAsync(1);
    });

    [BrowserFact]
    public Task Dashboard_yuklenir_ve_canli_baglanti_kurulur() => app.RunAsync("admin", async page =>
    {
        await Expect(page.Locator("[data-live-key=oee]")).ToBeVisibleAsync();
        await Expect(page.Locator("#fvLive")).ToHaveAttributeAsync("data-state", "live");
        await Expect(page.Locator("#fvLive")).ToContainTextAsync("Canlı");
    });

    [BrowserFact]
    public Task Operator_ekranindan_durus_kaydi() => app.RunAsync("operator", async page =>
    {
        await page.GotoAsync("/Portal/Operator");
        var form = page.Locator("form:has(input[name=category][value='Duruş'])");
        await form.Locator("input[name=lineCode] + label").First.ClickAsync();
        await form.Locator("input[name=reasonCode] + label").First.ClickAsync();
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(page.Locator(".alert-success")).ToBeVisibleAsync();
    });

    [BrowserFact]
    public Task Vardiya_kapanisi_formu() => app.RunAsync("muhendis", async page =>
    {
        await page.GotoAsync("/Portal/ShiftClosures");
        var form = page.Locator("#fvCloseShiftForm");
        // Demo verisi son 30 günü doldurur; daha eski bir gün çakışmaz.
        await form.Locator("[name=shiftDate]").FillAsync(DateTime.Today.AddDays(-45).ToString("yyyy-MM-dd"));
        await form.Locator("[name=notes]").FillAsync("E2E kapanış");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(page.Locator(".alert-success")).ToBeVisibleAsync();
    });

    [BrowserFact]
    public Task Rapor_sayfasinda_SPC_grafigi_cizilir() => app.RunAsync("muhendis", async page =>
    {
        await page.GotoAsync("/Reports");
        await Expect(page.Locator("canvas[id^=spc]").First).ToBeVisibleAsync();
        // Chart.js grafiği canvas'a bağlanmış ve veri noktaları var.
        await page.WaitForFunctionAsync(
            "() => (Chart.getChart(document.querySelector('canvas[id^=spc]'))?.data.datasets[0].data.length ?? 0) > 1");
    });

    [BrowserFact]
    public Task Menu_grubu_acilip_kapanir_ve_durum_korunur() => app.RunAsync("admin", async page =>
    {
        var toggle = page.Locator("[data-nav-toggle=analiz]");
        var link = page.Locator("#fvSidebar a[href='/Reports']");
        await Expect(link).ToBeHiddenAsync();

        await toggle.ClickAsync();
        await Expect(link).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");

        await toggle.ClickAsync();
        await page.ReloadAsync();
        await Expect(link).ToBeHiddenAsync();
    });

    [BrowserFact]
    public Task Koyu_tema_gecisi_korunur() => app.RunAsync("admin", async page =>
    {
        var html = page.Locator("html");
        await Expect(html).ToHaveAttributeAsync("data-bs-theme", "light");
        await page.Locator("#fvThemeToggle").ClickAsync();
        await Expect(html).ToHaveAttributeAsync("data-bs-theme", "dark");
        await page.ReloadAsync();
        await Expect(html).ToHaveAttributeAsync("data-bs-theme", "dark");
    });

    [BrowserFact]
    public Task Iki_adimli_dogrulama_kurulumu_acilir() => app.RunAsync("admin", async page =>
    {
        await page.GotoAsync("/Account/MfaSetup");
        await Expect(page.GetByRole(AriaRole.Img, new() { NameRegex = new Regex("QR") })).ToBeVisibleAsync();
        await Expect(page.Locator("input[name=code]")).ToBeVisibleAsync();
    });
}
