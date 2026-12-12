using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>Herkese açık demoda yıkıcı kullanıcı işlemleri kapalı, gerçek kurulumda açık.</summary>
public partial class PublicDemoLockTests
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private static TestAppFactory Factory(bool demo) => new()
    {
        Settings = demo ? new Dictionary<string, string?> { ["Demo:QuickLogin"] = "true" } : null
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string formUrl, string url, params (string Key, string Value)[] fields)
    {
        var token = TokenPattern().Match(await client.GetStringAsync(formUrl)).Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(fields
            .Append(("__RequestVerificationToken", token))
            .ToDictionary(f => f.Item1, f => f.Item2)));
    }

    private static async Task<List<string>> SnapshotAsync(TestAppFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.SystemUsers.AsNoTracking().OrderBy(u => u.UserName)
            .Select(u => $"{u.UserName}|{u.RoleCode}|{u.IsActive}|{u.PasswordHash}|{u.EmployeeId}|{u.LockoutEndUtc != null}")
            .ToListAsync();
    }

    private static async Task<int> UserIdAsync(TestAppFactory factory, string userName)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.SystemUsers.SingleAsync(u => u.UserName == userName)).Id;
    }

    [Theory]
    [InlineData("Create", true)]
    [InlineData("Create", false)]
    [InlineData("Edit", true)]
    [InlineData("Edit", false)]
    [InlineData("SetActive", true)]
    [InlineData("SetActive", false)]
    [InlineData("ResetPassword", true)]
    [InlineData("ResetPassword", false)]
    public async Task UserManagement_IsBlocked_OnlyInPublicDemo(string action, bool demo)
    {
        using var factory = Factory(demo);
        var client = factory.CreateClientAs("Admin");
        var id = await UserIdAsync(factory, "mehmet.kaya");
        var before = await SnapshotAsync(factory);

        var response = await PostAsync(client, "/Users", action == "Create" ? "/Users/Create" : $"/Users/{action}/{id}",
            ("userName", "yeni.hesap"), ("fullName", "Yeni Hesap"), ("role", "Engineer"), ("isActive", "false"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(demo, before.SequenceEqual(await SnapshotAsync(factory)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unlock_IsBlocked_OnlyInPublicDemo(bool demo)
    {
        using var factory = Factory(demo);
        var client = factory.CreateClientAs("Admin");
        var id = await UserIdAsync(factory, "mehmet.kaya");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.SystemUsers.FindAsync(id))!.LockoutEndUtc = DateTimeOffset.UtcNow.AddMinutes(10);
            await db.SaveChangesAsync();
        }

        var before = await SnapshotAsync(factory);
        await PostAsync(client, "/Users", $"/Users/Unlock/{id}");

        Assert.Equal(demo, before.SequenceEqual(await SnapshotAsync(factory)));
    }

    // Demoda filtre işlemi çalıştırmadan ana sayfaya yönlendirir; gerçek kurulumda işlem kendi ekranına döner.
    [Theory]
    [InlineData("/Enterprise", "/Enterprise/BackupDatabase", true)]
    [InlineData("/Enterprise", "/Enterprise/BackupDatabase", false)]
    [InlineData("/Enterprise", "/Enterprise/SaveThresholds", true)]
    [InlineData("/Enterprise", "/Enterprise/SaveThresholds", false)]
    [InlineData("/Portal/ShiftClosures", "/Portal/CleanupDuplicateClosures", true)]
    [InlineData("/Portal/ShiftClosures", "/Portal/CleanupDuplicateClosures", false)]
    [InlineData("/Portal/ShiftClosures", "/Portal/BulkToggleShiftLock", true)]
    [InlineData("/Portal/ShiftClosures", "/Portal/BulkToggleShiftLock", false)]
    public async Task AdminDataOperations_AreBlocked_OnlyInPublicDemo(string formUrl, string url, bool demo)
    {
        using var factory = Factory(demo);
        var client = factory.CreateClientAs("Admin");

        var response = await PostAsync(client, formUrl, url,
            ("mode", "all"), ("reason", "test gerekçesi"), ("minimumOeeTarget", "80"), ("maxScrapThreshold", "50"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(demo, response.Headers.Location!.OriginalString == "/");
    }

    // null: kartı pasife alıp/açma; "Personnel": kartı silme.
    [Theory]
    [InlineData(null, true, true)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    [InlineData("Personnel", true, true)]
    [InlineData("Personnel", true, false)]
    [InlineData("Personnel", false, true)]
    public async Task PersonnelCard_IsLocked_OnlyWhenDemoAccountUsesIt(string? entity, bool demo, bool linked)
    {
        using var factory = Factory(demo);
        var client = factory.CreateClientAs("Admin");
        int id;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accountCards = db.SystemUsers.Where(u => u.EmployeeId != null).Select(u => u.EmployeeId!.Value);
            id = (await db.EmployeeRecords.FirstAsync(e => accountCards.Contains(e.Id) == linked)).Id;
        }

        var before = await CardStateAsync(factory, id);
        await PostAsync(client, "/Portal/Personnel", entity is null ? "/Portal/TogglePersonnel" : "/Portal/DeleteRecord",
            ("id", id.ToString()), ("entity", entity ?? string.Empty));

        Assert.Equal(demo && linked, before == await CardStateAsync(factory, id));
    }

    private static async Task<string?> CardStateAsync(TestAppFactory factory, int id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var card = await db.EmployeeRecords.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id);
        return card?.IsActive.ToString();
    }

    [Fact]
    public async Task DemoPassword_CannotBeChanged_AndPasswordLoginIsNotTrapped()
    {
        using var factory = Factory(demo: true);
        var client = factory.CreateBrowserClient();

        // Demo hesapları "ilk girişte değiştir" ile tohumlanır; demoda bu zorunluluk uygulanmaz.
        var login = await PostAsync(client, "/Account/Login", "/Account/Login",
            ("username", "selin.dogan"), ("password", DbInitializer.DemoInitialPassword));
        Assert.Equal("/", login.RequestMessage!.RequestUri!.AbsolutePath);

        var before = await SnapshotAsync(factory);
        var response = await PostAsync(client, "/Account/ChangePassword", "/Account/ChangePassword",
            ("currentPassword", DbInitializer.DemoInitialPassword),
            ("newPassword", "Yeni-Sifre-2026!"), ("confirmPassword", "Yeni-Sifre-2026!"));

        Assert.Contains("Canlı demoda bu işlem kapalı.", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(before, await SnapshotAsync(factory));
    }
}
