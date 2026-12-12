using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>Testler boyunca tek uygulama; ERP'nin gelen anahtarı tanımlı.</summary>
public sealed class ErpAppFixture : IDisposable
{
    public const string ApiKey = "test-erp-anahtari-uzun-ve-rastgele";

    public TestAppFactory Factory { get; } = new()
    {
        Settings = new Dictionary<string, string?> { ["Erp:InboundApiKey"] = ApiKey }
    };

    public HttpClient Erp(string? key = ApiKey)
    {
        var client = Factory.CreateClientAs(role: null);
        if (key is not null)
            client.DefaultRequestHeaders.Add(ErpApiKeyAuthenticationHandler.HeaderName, key);
        return client;
    }

    public void Dispose() => Factory.Dispose();
}

/// <summary>
/// ERP → MES iş emri ucu (PUT/GET /api/v1/erp/work-orders/{no}): makineler arası kimlik doğrulama
/// (yalnızca API anahtarı; kullanıcı oturumu bu uca giremez), tekrar güvenli PUT, sürüm kuralları, hata biçimi.
/// </summary>
public class WorkOrderApiTests(ErpAppFixture app) : IClassFixture<ErpAppFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateOnly Due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);

    private static string Url(string no) => $"/api/v1/erp/work-orders/{no}";

    private static object Order(int quantity = 1000, int revision = 1, string line = "HAT-02", bool cancelled = false, DateOnly? due = null) =>
        new { productCode = "PRD-A100", productName = "Ön panel braketi", lineCode = line, quantity, dueDate = due ?? Due, revision, cancelled };

    [Theory]
    [InlineData(null)]                // anahtar yok
    [InlineData("yanlis-anahtar")]    // yanlış anahtar
    public async Task WithoutAValidKey_Gets401(string? key)
    {
        var response = await app.Erp(key).PutAsJsonAsync(Url("WO-AUTH-1"), Order());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location); // giriş sayfasına yönlendirme değil
    }

    [Fact]
    public async Task LoggedInUser_CannotUseTheMachineEndpoint()
    {
        // Admin oturumu bile olsa: bu uç yalnızca ERP sisteminin anahtarını kabul eder.
        var response = await app.Factory.CreateClientAs(AppRoles.Admin).PutAsJsonAsync(Url("WO-AUTH-2"), Order());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task NoKeyConfigured_EndpointIsClosed()
    {
        using var factory = new TestAppFactory(); // Erp:InboundApiKey boş
        var client = factory.CreateClientAs(role: null);
        client.DefaultRequestHeaders.Add(ErpApiKeyAuthenticationHandler.HeaderName, "");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(Url("WO-AUTH-3"), Order())).StatusCode);
    }

    [Fact]
    public async Task Put_Creates201_ThenIsIdempotent_ThenUpdates()
    {
        var client = app.Erp();

        var created = await client.PutAsJsonAsync(Url("wo-api-0001"), Order());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.EndsWith(Url("WO-API-0001"), created.Headers.Location!.ToString());
        var dto = await created.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("WO-API-0001", dto.GetProperty("orderNo").GetString());
        Assert.Equal(WorkOrderStatus.Released, dto.GetProperty("status").GetString());
        Assert.Equal(1000, dto.GetProperty("remaining").GetInt32());

        // Ağ tekrarı: aynı istek → 200, değişiklik yok.
        var again = await client.PutAsJsonAsync(Url("WO-API-0001"), Order());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        var updated = await client.PutAsJsonAsync(Url("WO-API-0001"), Order(quantity: 1500, revision: 2));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var read = await client.GetFromJsonAsync<JsonElement>(Url("WO-API-0001"), Json);
        Assert.Equal(1500, read.GetProperty("quantity").GetInt32());
        Assert.Equal(2, read.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task OlderRevision_Gets409_AsProblemDetails()
    {
        var client = app.Erp();
        await client.PutAsJsonAsync(Url("WO-API-0002"), Order(revision: 3));

        var stale = await client.PutAsJsonAsync(Url("WO-API-0002"), Order(quantity: 10, revision: 2));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("application/problem+json", stale.Content.Headers.ContentType!.MediaType);
        Assert.Equal(1000, (await client.GetFromJsonAsync<JsonElement>(Url("WO-API-0002"), Json)).GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task InvalidOrder_Gets400_WithFieldErrors()
    {
        var response = await app.Erp().PutAsJsonAsync(Url("WO-API-0003"), Order(quantity: 0, line: "HAT-99"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("quantity", out _));
        Assert.True(errors.TryGetProperty("lineCode", out _));
    }

    [Fact]
    public async Task OrderInProduction_CannotBeCancelled()
    {
        var erp = app.Erp();
        // Teslimi en yakın açık iş emri olsun ki vardiya kapanışı ona bağlansın (demo verisinin iş emirlerinden önce).
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-300);
        Assert.Equal(HttpStatusCode.Created, (await erp.PutAsJsonAsync(Url("WO-API-0004"), Order(line: "HAT-03", due: due))).StatusCode);

        var closure = await app.Factory.CreateClientAs(AppRoles.Engineer).PostAsJsonAsync("/api/v1/shift-closures", new
        {
            shiftCode = "API-ERP-01", shiftName = "1. Vardiya", lineCode = "HAT-03",
            plannedUnits = 480, producedUnits = 440, scrapUnits = 6, downtimeMinutes = 20
        });
        Assert.Equal(HttpStatusCode.Created, closure.StatusCode);

        var progress = await erp.GetFromJsonAsync<JsonElement>(Url("WO-API-0004"), Json);
        Assert.Equal(434, progress.GetProperty("goodQuantity").GetInt32());
        Assert.Equal(WorkOrderStatus.InProgress, progress.GetProperty("status").GetString());

        var cancel = await erp.PutAsJsonAsync(Url("WO-API-0004"), Order(line: "HAT-03", due: due, revision: 2, cancelled: true));
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
    }

    [Fact]
    public async Task UnknownOrder_Gets404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await app.Erp().GetAsync(Url("WO-YOK-9999"))).StatusCode);
    }
}
