using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>REST API: yetki, doğrulama, iş kuralları ve hata biçimi (ProblemDetails).</summary>
public class ApiTests : IClassFixture<TestAppFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TestAppFactory _factory;

    public ApiTests(TestAppFactory factory) => _factory = factory;

    private static object Closure(string code, string line = "HAT-01", int planned = 480, int produced = 440, int scrap = 6, int downtime = 20) =>
        new { shiftCode = code, shiftName = "1. Vardiya (08:00-16:00)", lineCode = line, plannedUnits = planned, producedUnits = produced, scrapUnits = scrap, downtimeMinutes = downtime };

    [Fact]
    public async Task Anonymous_Gets401_NotARedirect()
    {
        var response = await _factory.CreateClientAs(role: null).GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("Oturum açmanız gerekiyor", problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_RequiresLogin_AndListsEndpoints()
    {
        var anonymous = await _factory.CreateClientAs(role: null).GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var doc = await _factory.CreateClientAs(AppRoles.Worker).GetFromJsonAsync<JsonElement>("/openapi/v1.json", Json);
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/v1/shift-closures", paths);
        Assert.Contains("/api/v1/oee/summary", paths);
    }

    [Fact]
    public async Task Me_ReturnsCurrentRole()
    {
        var me = await _factory.CreateClientAs(AppRoles.Engineer).GetFromJsonAsync<JsonElement>("/api/v1/me", Json);

        Assert.Equal(AppRoles.Engineer, me.GetProperty("role").GetString());
        Assert.Equal("test.engineer", me.GetProperty("userName").GetString());
    }

    [Fact]
    public async Task Lines_AreReadableByWorker_AndComeFromDatabase()
    {
        var lines = await _factory.CreateClientAs(AppRoles.Worker).GetFromJsonAsync<JsonElement[]>("/api/v1/lines", Json);

        var codes = lines!.Select(l => l.GetProperty("code").GetString()).ToList();
        Assert.Contains("HAT-01", codes);
        Assert.Contains("HAT-03", codes);
    }

    [Theory]
    [InlineData("/api/v1/oee/summary")]
    [InlineData("/api/v1/shift-closures")]
    public async Task Worker_IsForbidden_OnManagementEndpoints(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Worker).GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Worker_CannotCloseShift()
    {
        var response = await _factory.CreateClientAs(AppRoles.Worker).PostAsJsonAsync("/api/v1/shift-closures", Closure("API-WORKER-01"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Engineer_ClosesShift_Then_SameShiftConflicts()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);

        var created = await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-ENG-01", "HAT-02"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);

        var body = await created.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("HAT-02", body.GetProperty("lineCode").GetString());
        Assert.Equal(96.4, body.GetProperty("oee").GetProperty("oee").GetDouble(), precision: 1); // 434 sağlam / 450 ideal (30 dk mola)
        Assert.True(body.GetProperty("isLocked").GetBoolean());

        // Location başlığındaki adres kaydı gerçekten döndürüyor mu?
        var fetched = await client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);

        // Kilitli vardiya ikinci kez kapatılamaz: 409 Conflict.
        var again = await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-ENG-01", "HAT-02"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Revision_WithStaleVersion_Gets409_AndFirstRevisionSurvives()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);
        var created = await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-OCC-01", "HAT-02"));
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
        using (var scope = _factory.Services.CreateScope())
        {
            var closures = scope.ServiceProvider.GetRequiredService<ShiftClosureService>();
            await closures.SetLockAsync(id, false, "Üretim adedi yanlış girilmiş", new AuditActor("Test Admin (T-001)", "Fabrika Müdürü"));
        }

        // İki istemci de aynı sürümü okur.
        var read = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/shift-closures/{id}", Json)).GetProperty("revision").GetInt32();
        object Revise(int produced) => new { shiftCode = "API-OCC-01", lineCode = "HAT-02", plannedUnits = 480, producedUnits = produced, revision = read };

        var first = await client.PostAsJsonAsync("/api/v1/shift-closures", Revise(450));
        var second = await client.PostAsJsonAsync("/api/v1/shift-closures", Revise(400));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
        var saved = await client.GetFromJsonAsync<JsonElement>($"/api/v1/shift-closures/{id}", Json);
        Assert.Equal(450, saved.GetProperty("producedUnits").GetInt32());
    }

    [Fact]
    public async Task CloseShift_WithUnknownLine_Returns400Problem()
    {
        var response = await _factory.CreateClientAs(AppRoles.Engineer).PostAsJsonAsync("/api/v1/shift-closures", Closure("API-BAD-01", "HAT-99"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Contains("HAT-99", problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task CloseShift_WithScrapAboveProduction_Returns400()
    {
        var response = await _factory.CreateClientAs(AppRoles.Engineer).PostAsJsonAsync("/api/v1/shift-closures", Closure("API-BAD-02", produced: 10, scrap: 50));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CloseShift_WithInvalidModel_Returns400ValidationProblem()
    {
        // producedUnits -1: [Range(0, ...)] ihlali, servis çağrılmadan [ApiController] tarafından reddedilir.
        // (plannedUnits artık hattın ana verisinden geldiği için 0 gönderilebilir; o yüzden üretim alanı kullanılır.)
        var response = await _factory.CreateClientAs(AppRoles.Engineer).PostAsJsonAsync("/api/v1/shift-closures", Closure("API-BAD-03", produced: -1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(problem.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task CloseShift_RejectsFormPost_OnlyJson()
    {
        // HTML formları JSON gönderemez: başka bir sitenin formuyla (CSRF) kapanış yapılamaz.
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["lineCode"] = "HAT-01", ["plannedUnits"] = "480" });
        var response = await _factory.CreateClientAs(AppRoles.Engineer).PostAsync("/api/v1/shift-closures", form);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task OeeSummary_ReflectsClosures()
    {
        var client = _factory.CreateClientAs(AppRoles.Admin);
        await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-OEE-01", "HAT-03", 480, 337, 0, 0)); // 45 adet/sa × 450 dk = 337

        var summary = await client.GetFromJsonAsync<JsonElement>("/api/v1/oee/summary?line=HAT-03", Json);

        Assert.Equal("HAT-03", summary.GetProperty("lineCode").GetString());
        Assert.Equal(1, summary.GetProperty("overall").GetProperty("closedShifts").GetInt32());
        Assert.Equal(100.0, summary.GetProperty("overall").GetProperty("oee").GetProperty("oee").GetDouble(), precision: 1);
    }

    [Fact]
    public async Task ShiftClosureList_IsPaged()
    {
        var client = _factory.CreateClientAs(AppRoles.Admin);
        await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-PAGE-01"));
        await client.PostAsJsonAsync("/api/v1/shift-closures", Closure("API-PAGE-02"));

        var response = await client.GetAsync("/api/v1/shift-closures?pageSize=1");
        var items = await response.Content.ReadFromJsonAsync<JsonElement[]>(Json);

        Assert.Single(items!);
        Assert.True(int.Parse(response.Headers.GetValues("X-Total-Count").Single()) >= 2);
    }

    [Fact]
    public async Task UnknownApiRoute_Returns404_AsJson()
    {
        var response = await _factory.CreateClientAs(AppRoles.Admin).GetAsync("/api/v1/boyle-bir-uc-yok");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task UnknownClosureId_Returns404()
    {
        var response = await _factory.CreateClientAs(AppRoles.Admin).GetAsync("/api/v1/shift-closures/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
