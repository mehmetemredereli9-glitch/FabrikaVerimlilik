using System.Security.Claims;
using System.Text.Encodings.Web;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Uygulamanın TAMAMINI (middleware, yetki filtreleri, controller'lar, view'lar) bellekte başlatır
/// ve gerçek HTTP istekleri gönderir. Gerçek veritabanına dokunulmaz: her fabrika kendi geçici
/// SQLite dosyasını kullanır; migration'lar ve demo verisi uygulamanın kendi açılış kodu ile kurulur.
///
/// Ortam "Testing": geliştirme kolaylıkları (hızlı giriş, Swagger, ayrıntılı hata sayfası) KAPALI,
/// yani canlı ortamdaki davranış test edilir. Bu yüzden istemci HTTPS ile bağlanır (cookie Secure).
/// </summary>
public sealed class TestAppFactory : WebApplicationFactory<Program>
{
    public const string RoleHeader = "X-Test-Role";
    private const string TestScheme = "Test";
    private const string SmartScheme = "TestOrCookie";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fv-test-{Guid.NewGuid():N}.db");

    /// <summary>Verilirse uygulama SQLite yerine bu PostgreSQL veritabanıyla açılır (bkz. PostgresTests).</summary>
    public string? PostgresConnection { get; init; }

    /// <summary>Verilirse uygulamanın saati bu olur (FakeTimeProvider ile gece yarısı gibi anları sabitlemek için).</summary>
    public TimeProvider? Clock { get; init; }

    /// <summary>Ek yapılandırma (ör. düşük giriş sınırı, OpenTelemetry uç noktası); uygulama açılmadan önce uygulanır.</summary>
    public IReadOnlyDictionary<string, string?>? Settings { get; init; }

    /// <summary>Verilirse uygulamanın tüm log satırları buraya toplanır (ör. "şifre loga yazılıyor mu?" testi).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string>? CapturedLogs { get; init; }

    /// <summary>Verilirse uygulamanın DbContext'ine eklenir (ör. giden SQL'i yakalamak için).</summary>
    public Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? Interceptor { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (PostgresConnection is not null)
        {
            builder.UseSetting("Database:Provider", "Postgres");
            builder.UseSetting("ConnectionStrings:Postgres", PostgresConnection);
        }
        foreach (var (key, value) in Settings ?? new Dictionary<string, string?>())
            builder.UseSetting(key, value);

        // Uygulama logları test çıktısını kalabalıklaştırmasın; hata olursa test mesajı zaten anlatır.
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            if (CapturedLogs is not null)
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                logging.AddProvider(new CapturingLoggerProvider(CapturedLogs));
            }
        });

        builder.ConfigureTestServices(services =>
        {
            if (PostgresConnection is null)
            {
                // Gerçek veritabanı kaydını tamamen kaldırıp geçici dosyayı bağla.
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddDbContext<AppDbContext>((sp, o) => o.UseSqlite($"Data Source={_dbPath}")
                    .AddInterceptors(sp.GetRequiredService<ErpOutboxInterceptor>(), sp.GetRequiredService<LiveUpdateInterceptor>())
                    .AddInterceptors(Interceptor is null ? [] : [Interceptor]));
            }

            // Antiforgery ve oturum çerezlerini şifreleyen anahtarlar test süresince yalnızca bellekte tutulur.
            // Varsayılan davranış anahtarı kullanıcının ev dizinine (~/.aspnet/DataProtection-Keys) yazmaktır;
            // o dizin yazılamayan bir ortamda (salt okunur klon, kısıtlı CI / sandbox) form içeren her sayfa
            // 500 dönüyordu. Testler artık makinenin ayarlarına bağlı değil.
            services.AddDataProtection().UseEphemeralDataProtectionProvider();

            if (Clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(Clock);
            }

            // İstekte X-Test-Role başlığı varsa o rolle oturum açılmış sayılır; yoksa gerçek
            // cookie doğrulaması çalışır (giriş akışı testleri bunu kullanır).
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, HeaderRoleAuthHandler>(TestScheme, _ => { })
                .AddPolicyScheme(SmartScheme, SmartScheme, o => o.ForwardDefaultSelector = ctx =>
                    ctx.Request.Headers.ContainsKey(RoleHeader) ? TestScheme : CookieAuthenticationDefaults.AuthenticationScheme);
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultScheme = SmartScheme;
                o.DefaultAuthenticateScheme = SmartScheme;
                o.DefaultChallengeScheme = SmartScheme;
                o.DefaultForbidScheme = SmartScheme;
            });
        });
    }

    /// <summary>Yönlendirmeleri takip ETMEYEN istemci: 302'nin nereye gittiğini doğrulamak için.</summary>
    public HttpClient CreateClientAs(string? role) =>
        WithHeaders(CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        }), role);

    /// <summary>Yönlendirmeleri ve cookie'leri takip eden istemci (tarayıcı gibi).</summary>
    public HttpClient CreateBrowserClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, BaseAddress = new Uri("https://localhost") });

    private static HttpClient WithHeaders(HttpClient client, string? role)
    {
        if (role is not null)
            client.DefaultRequestHeaders.Add(RoleHeader, role);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools(); // dosya kilidi bırakılsın ki silinebilsin
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { File.Delete(path); } catch (IOException) { /* geçici klasör; silinemezse önemsiz */ }
        }
    }

    /// <summary>X-Test-Role başlığındaki rolle sahte bir kullanıcı oluşturur.</summary>
    private sealed class HeaderRoleAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers[RoleHeader].ToString();
            if (role is not (AppRoles.Admin or AppRoles.Engineer or AppRoles.Worker))
                return Task.FromResult(AuthenticateResult.Fail("Geçersiz test rolü"));

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, $"test.{role.ToLowerInvariant()}"),
                new Claim(ClaimTypes.Name, $"Test {role}"),
                new Claim(ClaimTypes.Role, role),
                new Claim(AppClaims.RoleTitle, $"Test {role}"),
                new Claim(AppClaims.Sicil, "T-001"),
                new Claim(AppClaims.Department, "Test")
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, TestScheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, TestScheme)));
        }
    }
}

/// <summary>Log satırlarını (biçimlenmiş mesaj + istisna) bir kuyruğa yazar.</summary>
internal sealed class CapturingLoggerProvider(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, sink);
    public void Dispose() { }

    private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}

