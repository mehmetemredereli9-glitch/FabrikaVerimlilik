using System.Runtime.CompilerServices;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace FabrikaVerimlilik.E2E;

/// <summary>
/// Tarayıcı testi: CI'da her zaman koşar; yerelde yalnızca Playwright tarayıcısı zaten kuruluysa koşar
/// (testler kendi başına hiçbir şey indirmez).
/// </summary>
public sealed class BrowserFactAttribute : FactAttribute
{
    private static readonly string? SkipReason = Check();

    public BrowserFactAttribute() => Skip = SkipReason;

    private static string? Check()
    {
        if (Environment.GetEnvironmentVariable("CI") is not null) return null;
        if (AppFixture.Channel is not null) return null;
        using var playwright = Playwright.CreateAsync().GetAwaiter().GetResult();
        return File.Exists(playwright.Chromium.ExecutablePath) ? null : "Playwright tarayıcısı kurulu değil (CI'da koşar).";
    }
}

/// <summary>Uygulama gerçek bir Kestrel portunda (Development, geçici SQLite, demo veri) + tek bir Chromium.</summary>
public sealed class AppFixture : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fv-e2e-{Guid.NewGuid():N}.db");
    private WebApplicationFactory<Program>? _factory;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _baseUrl = "";

    // Yerelde indirme yapmadan kurulu tarayıcıyla denemek için: E2E_CHANNEL=msedge
    public static string? Channel { get; } = Environment.GetEnvironmentVariable("E2E_CHANNEL");

    public static string ArtifactDir { get; } =
        Environment.GetEnvironmentVariable("E2E_ARTIFACTS") ?? Path.Combine(AppContext.BaseDirectory, "e2e-artifacts");

    public async Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_dbPath}");
            builder.UseSetting("Security:LoginRateLimitPerMinute", "1000");
        });
        _factory.UseKestrel(0);
        _factory.StartServer();
        _baseUrl = _factory.ClientOptions.BaseAddress.ToString().TrimEnd('/');

        // Demo hesaplar "ilk girişte şifre değiştir" işaretli; testler o ekranı değil uygulamayı sınar.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.SystemUsers.ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, false));
        }

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = Channel });
    }

    /// <summary>
    /// Temiz bir tarayıcı oturumunda hızlı girişle <paramref name="preset"/> olarak girip testi çalıştırır.
    /// Hata olursa ekran görüntüsü ve trace <see cref="ArtifactDir"/> altına yazılır.
    /// </summary>
    public async Task RunAsync(string preset, Func<IPage, Task> test, [CallerMemberName] string name = "")
    {
        await using var context = await _browser!.NewContextAsync(new()
        {
            BaseURL = _baseUrl,
            Locale = "tr-TR",
            ColorScheme = ColorScheme.Light,
            ViewportSize = new() { Width = 1366, Height = 900 }
        });
        await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        var page = await context.NewPageAsync();
        try
        {
            await page.GotoAsync("/Account/Login");
            await page.Locator($"form:has(input[name=preset][value={preset}]) button").ClickAsync();
            await page.Locator("#fvSidebar").WaitForAsync(new() { State = WaitForSelectorState.Attached });
            await test(page);
            await context.Tracing.StopAsync();
        }
        catch
        {
            Directory.CreateDirectory(ArtifactDir);
            var file = Path.Combine(ArtifactDir, $"{name}-{preset}");
            await page.ScreenshotAsync(new() { Path = file + ".png", FullPage = true });
            await context.Tracing.StopAsync(new() { Path = file + ".zip" });
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_dbPath) + "*"))
            File.Delete(file);
    }
}
