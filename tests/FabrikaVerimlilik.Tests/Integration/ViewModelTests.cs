using System.Net;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>Ekranların view model'i doğru dolduruluyor: gönderilen filtre ve oturum bilgisi forma geri yazılır.</summary>
public sealed class ViewModelTests : IDisposable
{
    private readonly TestAppFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<string> GetAsync(string url, string role = AppRoles.Admin)
    {
        var response = await _factory.CreateClientAs(role).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PersonelFiltreleri_FormaGeriYazilir()
    {
        var html = await GetAsync("/Portal/Personnel?search=ara-metni&status=Pasif&team=C+Ekibi");

        Assert.Contains("name=\"search\" value=\"ara-metni\"", html);
        Assert.Contains("<option value=\"Pasif\" selected=\"selected\">", html);
        Assert.Contains("<option value=\"C Ekibi\" selected=\"selected\">", html);
    }

    [Fact]
    public async Task DurusTarihAraligi_FormaGeriYazilir()
    {
        var html = await GetAsync("/Portal/DowntimeAnalysis?from=2026-01-05&to=2026-02-06");

        Assert.Contains("name=\"from\" value=\"2026-01-05\"", html);
        Assert.Contains("name=\"to\" value=\"2026-02-06\"", html);
    }

    [Fact]
    public async Task IzinEkrani_OperatoreKendiSiciliniGosterir()
    {
        var html = await GetAsync("/Portal/LeaveRequests", AppRoles.Worker);

        Assert.Contains("(T-001)", html);
    }
}
