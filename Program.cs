using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Controllers;
using FabrikaVerimlilik.Controllers.Api;
using FabrikaVerimlilik.Hubs;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// Felaket kurtarma: "yedek-ac <yedek> <hedef>" yedeği SHA-256 doğrulayıp (şifreliyse çözüp) açar ve çıkar.
// Anahtar komut satırına yazılmaz, Backup__EncryptionKey ortam değişkeninden okunur (docs/FELAKET-KURTARMA.md).
if (args is ["yedek-ac", var backupPath, var restorePath])
{
    FabrikaVerimlilik.Services.Backup.BackupFiles.Open(backupPath, restorePath,
        Environment.GetEnvironmentVariable("Backup__EncryptionKey"));
    Console.WriteLine($"Yedek doğrulandı ve açıldı: {restorePath}");
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Fabrika saati: veritabanı UTC tutar, ekran / rapor / vardiya sınırları bu saat dilimine göre (bkz. FactoryTime).
FactoryTime.Configure(builder.Configuration["Factory:TimeZone"]);

// Canlı ekran (SignalR): kaydedilen kapanış / duruş / fire değişiklikleri açık ekranlara anında iletilir.
// Bildirimleri veritabanı katmanındaki tek bir yakalayıcı üretir (LiveUpdateInterceptor); servisler bundan habersizdir.
builder.Services.AddSignalR();
builder.Services.AddSingleton<ILiveUpdatePublisher, SignalRLiveUpdatePublisher>();
builder.Services.AddScoped<LiveUpdateInterceptor>();

// Sağlayıcı (SQLite ya da PostgreSQL) Database:Provider ayarından seçilir (bkz. Data/DatabaseSetup).
builder.Services.AddAppDatabase(builder.Configuration, (services, options) => options.AddInterceptors(
    services.GetRequiredService<ErpOutboxInterceptor>(),
    services.GetRequiredService<LiveUpdateInterceptor>()));

// Geliştirmede uygulama http://localhost üzerinden de açılabildiği için "SameAsRequest";
// canlı ortamda cookie'ler yalnızca HTTPS üzerinden gönderilir.
// Security:AllowHttp yalnızca kendi bilgisayarındaki Docker demosu içindir (docker-compose.yml);
// gerçek kurulumda uygulama TLS sonlandıran bir ters vekil sunucunun (reverse proxy) arkasında çalışmalıdır.
var allowHttp = builder.Configuration.GetValue<bool>("Security:AllowHttp");
var cookieSecurePolicy = builder.Environment.IsDevelopment() || allowHttp
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

// Ters vekil sunucu (Nginx, Traefik...): Security:KnownProxies ile vekilin IP'leri verilirse
// X-Forwarded-For / X-Forwarded-Proto YALNIZCA bu adreslerden kabul edilir. Böylece giriş hız sınırı
// gerçek istemci IP'sine göre çalışır (aksi halde herkes vekilin tek IP'sini paylaşırdı) ve HTTPS doğru algılanır.
var knownProxies = (builder.Configuration["Security:KnownProxies"] ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(IPAddress.Parse)
    .ToList();
if (knownProxies.Count > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Clear();
        foreach (var proxy in knownProxies)
            options.KnownProxies.Add(proxy);
    });
}

// Oturum ve antiforgery çerezlerini şifreleyen anahtarlar. Varsayılan konumları konteyner yeniden
// başlayınca silinir (herkesin oturumu düşer); bu ayar verilirse kalıcı bir klasörde saklanır.
if (builder.Configuration["Storage:DataProtectionKeys"] is { Length: > 0 } keysPath)
{
    StorageCheck.EnsureWritable(keysPath, "Oturum anahtarı (Storage:DataProtectionKeys)");
    builder.Services.AddDataProtection()
        .SetApplicationName("FabrikaVerimlilik")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    // ERP → MES (makineden makineye): yalnızca /api/v1/erp/* uç noktalarında, X-Api-Key ile.
    .AddScheme<AuthenticationSchemeOptions, ErpApiKeyAuthenticationHandler>(ErpApiKeyAuthenticationHandler.SchemeName, null)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";

        options.Cookie.Name = "FabrikaVerimlilik.Auth";
        options.Cookie.HttpOnly = true;                   // JavaScript cookie'yi okuyamaz (XSS ile oturum çalınamaz)
        options.Cookie.SameSite = SameSiteMode.Strict;    // başka sitelerden gelen isteklere cookie eklenmez (CSRF)
        options.Cookie.SecurePolicy = cookieSecurePolicy;

        // Bir vardiya (8 saat); kullanıcı aktif oldukça süre uzar, hareketsiz kalırsa oturum düşer.
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        // Her istekte: kullanıcı hâlâ aktif mi, güvenlik damgası değişmiş mi?
        options.Events.OnValidatePrincipal = SecurityStampValidator.ValidateAsync;

        // REST API (/api/...) istemcileri HTML giriş sayfasına yönlendirilmez: doğrudan
        // 401 (oturum yok) veya 403 (yetki yok) alır. Ekranlar eskisi gibi yönlendirilir.
        options.Events.OnRedirectToLogin = context =>
        {
            if (ApiConventions.IsApiRequest(context.Request))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = async context =>
        {
            var audit = context.HttpContext.RequestServices.GetRequiredService<AuditTrail>();
            audit.Add(AuditActor.From(context.HttpContext.User), SecurityEvents.Module, SecurityEvents.AccessDenied,
                $"{context.Request.Method} {context.Request.Path}");
            await context.HttpContext.RequestServices.GetRequiredService<AppDbContext>().SaveChangesAsync();

            if (ApiConventions.IsApiRequest(context.Request))
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
            else
                context.Response.Redirect(context.RedirectUri);
        };
    });

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "FabrikaVerimlilik.Antiforgery";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

// Giriş ve şifre değiştirme için IP başına dakikada 30 deneme (Security:LoginRateLimitPerMinute ile değişir).
// Hesap kilidi tek bir hesabı korur; bu sınır ise aynı IP'den çok sayıda farklı kullanıcı adının denenmesini
// (password spraying) yavaşlatır. Fabrika tek bir NAT arkasındaysa vardiya değişiminde herkes aynı IP'yi paylaşır;
// sınır bu yüzden düşük tutulmadı ve ayarlanabilir.
var loginRateLimit = Math.Clamp(builder.Configuration.GetValue<int?>("Security:LoginRateLimitPerMinute") ?? 30, 5, 1000);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = loginRateLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // ERP → MES API: anahtar sızsa bile saniyede yüzlerce istekle veritabanı yorulamasın.
    options.AddPolicy("erp", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "Çok fazla deneme yapıldı. Lütfen bir dakika sonra tekrar deneyin.", cancellationToken);
    };
});

builder.Services.AddAuthorization();

// OpenAPI belgesi (/openapi/v1.json). Swagger arayüzü yalnızca geliştirme ortamında açılır.
builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "FabrikaVerimlilik MES API";
    document.Info.Version = "v1";
    document.Info.Description =
        "Vardiya kapanışı, OEE ve üretim hatları için REST API. Kimlik doğrulama, web arayüzüyle aynı oturum " +
        "çerezi (cookie) ile yapılır: önce /Account/Login üzerinden giriş yapın, ardından bu sayfadan istek gönderin.";
    return Task.CompletedTask;
}));

// Saat: iş kuralları "şimdi"yi buradan okur; testler FakeTimeProvider ile değiştirir (bkz. FactoryTime).
// Pilot simülasyonu (tools/PilotRunner) saati dışarıdan ilerletir; gerçek kurulumda her zaman sistem saati.
builder.Services.AddSingleton<TimeProvider>(SimulationClock.From(builder.Configuration, builder.Environment) ?? TimeProvider.System);

// İzleme (docs/IZLEME.md): uygulama ölçümleri (AppMetrics) her zaman üretilir, dışarı yalnızca istenirse çıkar.
//  • Monitoring:Enabled=true → Prometheus için /metrics (Bearer Monitoring:Token zorunlu). Varsayılan kapalı.
//  • OTEL_EXPORTER_OTLP_ENDPOINT → metrikler, istek izleri (trace) ve loglar OTLP ile gönderilir.
builder.Services.AddSingleton<AppMetrics>();
var monitoring = builder.Configuration.GetValue<bool>("Monitoring:Enabled");
var metricsToken = builder.Configuration["Monitoring:Token"] ?? string.Empty;
if (monitoring && metricsToken.Length < 16)
    throw new InvalidOperationException("Monitoring:Enabled=true iken en az 16 karakterlik Monitoring:Token gerekir.");
var otlp = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
if (monitoring || otlp)
{
    var telemetry = builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "FabrikaVerimlilik"))
        .WithMetrics(m =>
        {
            m.AddMeter(AppMetrics.MeterName, "Microsoft.AspNetCore.Server.Kestrel",
                    "Microsoft.AspNetCore.Diagnostics", "Microsoft.AspNetCore.RateLimiting", "Microsoft.EntityFrameworkCore")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation();
            if (monitoring)
                m.AddPrometheusExporter();
        });
    if (otlp)
        telemetry.WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
            .WithLogging()
            .UseOtlpExporter();
    builder.Services.AddHostedService<MonitoringCollector>();
}

// Uygulama servisleri: her HTTP isteği için bir örnek (DbContext ile aynı ömür).
builder.Services.AddScoped<AuditTrail>();
builder.Services.AddScoped<UserAuthService>();
builder.Services.AddScoped<MfaService>();
builder.Services.AddScoped<EnterpriseGovernanceService>();
builder.Services.AddScoped<CorrectiveActionService>();
builder.Services.AddScoped<ShiftHandoverService>();
builder.Services.AddScoped<DatabaseBackupService>();
// Otomatik yedek (Backup:Enabled, varsayılan kapalı; herkese açık demoda her zaman kapalı).
if (FabrikaVerimlilik.Services.Backup.BackupOptions.AutomaticEnabled(builder.Configuration))
    builder.Services.AddHostedService<FabrikaVerimlilik.Services.Backup.BackupWorker>();
builder.Services.AddScoped<LeaveService>();
builder.Services.AddScoped<PersonnelService>();
builder.Services.AddScoped<FacilityService>();
builder.Services.AddSingleton(builder.Configuration.GetSection("Shift").Get<ShiftTimeOptions>() ?? new ShiftTimeOptions());
builder.Services.AddScoped<ShiftClosureService>();
builder.Services.AddScoped<RecordDeletionService>();
builder.Services.AddScoped<OperationRecordService>();
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database")
    .AddCheck<MachineHealthCheck>("machines")
    .AddCheck<ErpHealthCheck>("erp")
    .AddCheck<FabrikaVerimlilik.Services.Backup.BackupHealthCheck>("backup");

// ERP entegrasyonu (bkz. README → ERP entegrasyonu):
//  • Gelen: ERP iş emirlerini PUT /api/v1/erp/work-orders/{no} ile gönderir (Erp:InboundApiKey).
//  • Giden: kilitlenen vardiya kapanışı aynı işlemde kuyruğa (outbox) yazılır, arka plan servisi ERP'ye gönderir.
builder.Services.Configure<ErpOptions>(builder.Configuration.GetSection(ErpOptions.Section));
builder.Services.AddScoped<WorkOrderService>();
builder.Services.AddScoped<ErpOutboxProcessor>();
builder.Services.AddScoped<ErpOutboxInterceptor>();
builder.Services.AddScoped<ErpOverviewService>();
builder.Services.AddHttpClient<IErpClient, ErpHttpClient>((services, http) =>
{
    var erp = services.GetRequiredService<IOptions<ErpOptions>>().Value;
    if (Uri.TryCreate(erp.BaseUrl, UriKind.Absolute, out var baseUri))
        http.BaseAddress = baseUri;
    http.Timeout = TimeSpan.FromSeconds(Math.Clamp(erp.TimeoutSeconds, 1, 120));
});
if (builder.Configuration.GetValue<bool>($"{ErpOptions.Section}:Enabled"))
    builder.Services.AddHostedService<ErpOutboxDispatcher>();

// Herkese açık demo: sahte ERP ve sahte makine uygulamanın içinde (bkz. Services/Demo). Gerçek kurulumda kapalı.
var inProcessSimulators = InProcessSimulators.Enabled(builder.Configuration);
if (inProcessSimulators)
{
    builder.Services.AddSingleton<DemoErpState>();
    if (builder.Configuration.GetValue<bool>($"{ErpOptions.Section}:Enabled"))
        builder.Services.AddHostedService<DemoErpSeeder>();
}

// Makine bağlantısı (OPC UA): varsayılan kapalı. Açmak için Machines:Enabled=true (bkz. README → Makine bağlantısı).
// Kapalıyken de durum deposu ve kayıt kuralları kayıtlıdır (dashboard kartı "kapalı" der, testler kuralları çalıştırır).
builder.Services.Configure<MachineOptions>(builder.Configuration.GetSection(MachineOptions.Section));
builder.Services.AddSingleton<MachineStateStore>();
builder.Services.AddScoped<MachineDowntimeRecorder>();
if (builder.Configuration.GetValue<bool>($"{MachineOptions.Section}:Enabled"))
{
    if (inProcessSimulators)
        builder.Services.AddSingleton<IMachineConnector, DemoMachineConnector>();
    else
    {
        var machines = builder.Configuration.GetSection(MachineOptions.Section).Get<MachineOptions>()!;
        if (machines.SecurityError(builder.Environment.IsDevelopment()) is { } securityError)
            throw new InvalidOperationException(securityError);
        builder.Services.AddSingleton<IMachineConnector, OpcUaMachineConnector>();
    }
    builder.Services.AddHostedService<MachineMonitorService>();
}
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<ShiftReportService>();
builder.Services.AddScoped<UserManagementService>();

builder.Services.AddScoped<EnterpriseWeeklyScheduleService>();

// Türkçe karakterler HTML'de "&#x131;" yerine olduğu gibi yazılsın. Güvenlik kodlaması
// (<, >, &, ", ') değişmez; yalnızca harfler için gereksiz kaçış kaldırılır.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
    options.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.AddControllersWithViews(options =>
{
    var policy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.Filters.Add(new AuthorizeFilter(policy));
});

// Portal modül controller'ları (Personnel, Leave, ShiftClosures...) ekranlarını ortak
// Views/Portal klasöründen alır. Varsayılan arama yolları (Views/{Controller}, Views/Shared)
// korunur, bu klasör sona eklenir.
builder.Services.Configure<RazorViewEngineOptions>(options =>
    options.ViewLocationFormats.Add("/Views/Portal/{0}" + RazorViewEngine.ViewExtension));

var app = builder.Build();

// Telefonunu ve kurtarma kodlarını kaybeden tek yönetici için: "mfa-sifirla <kullanıcı>" (sunucuya erişim gerekir).
if (args is ["mfa-sifirla", var mfaUser])
{
    using var scope = app.Services.CreateScope();
    var user = await scope.ServiceProvider.GetRequiredService<MfaService>().FindAsync(mfaUser);
    if (user is null)
    {
        Console.Error.WriteLine("Kullanıcı bulunamadı.");
        Environment.ExitCode = 1;
        return;
    }
    MfaService.Clear(user);
    scope.ServiceProvider.GetRequiredService<AuditTrail>()
        .Add("sunucu komutu", "-", SecurityEvents.Module, SecurityEvents.MfaReset, user.UserName);
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
    Console.WriteLine($"{user.UserName} için iki adımlı doğrulama sıfırlandı.");
    return;
}

// Veritabanı hazırlığı: eski veritabanı köprüsü → migration'lar → örnek veriler.
// Şemanın TEK sahibi migration'lardır; burada elle tablo yaratan SQL yoktur.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    // İlk kurulumda oluşturulan hesapların ilk şifresi. Geliştirme / test ortamında bilinen demo şifresi;
    // canlı ortamda (Docker dahil) Seed:InitialPassword ayarından gelir: herkesin bildiği bir şifreyle
    // Admin hesabı açılmaz.
    var initialPassword = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing")
        ? DbInitializer.DemoInitialPassword
        : app.Configuration["Seed:InitialPassword"] is { Length: >= 8 } configured ? configured : null;
    // Demo hesaplar ve örnek veriler: geliştirme ve test ortamında açık; Docker demosu Seed__DemoData=true ile açar.
    // Gerçek kurulumda (ayar yok) yalnızca tek bir "admin" hesabı açılır, hiçbir örnek kayıt yazılmaz.
    var demoData = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing")
                   || app.Configuration.GetValue<bool>("Seed:DemoData");
    var demoOperations = app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Seed:DemoData");
    // Seed:DemoDays: örnek geçmişin gün sayısı (varsayılan 30); büyük veri ölçümü 730 ile çalışır (docs/PERFORMANS.md).
    await DbInitializer.InitializeAsync(db, logger, initialPassword, demoOperations, demoData,
        app.Configuration.GetValue("Seed:DemoDays", 30));
}

if (knownProxies.Count > 0)
    app.UseForwardedHeaders();   // diğer tüm ara katmanlardan önce

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");   // kullanıcıya iç ayrıntı göstermeyen hata sayfası
    if (!allowHttp)
    {
        app.UseHsts();               // tarayıcıya "bu siteye hep HTTPS ile gel" der
        // http:// isteklerini https:// adresine yönlendirir. Uygulama içi sahte ERP'ye kendi kendine yapılan
        // istek konteynerin içinde HTTP'dir; yönlendirilmez (InProcessSimulators açıkken).
        app.UseWhen(context => !(inProcessSimulators && context.Request.Path == InProcessSimulators.ConfirmationPath),
            branch => branch.UseHttpsRedirection());
    }
}

// 404 / 403 gibi gövdesiz yanıtlar boş beyaz sayfa yerine anlaşılır bir hata sayfası gösterir.
app.UseStatusCodePagesWithReExecute("/Error/{0}");   // /api istekleri için JSON (ProblemDetails) döner

// Güvenlik başlıkları: her yanıta eklenir.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";                 // tarayıcı dosya türünü tahmin etmesin
    headers["X-Frame-Options"] = "DENY";                           // site başka bir sitede iframe içinde açılamaz (clickjacking)
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin"; // dış sitelere tam adres sızmasın
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

    // Content-Security-Policy: tarayıcı yalnızca bu sunucudaki betikleri çalıştırır. Sayfalarda gömülü
    // JavaScript yok (onclick / <script>...</script>); kütüphaneler wwwroot/lib altında, CDN kullanılmaz.
    // Böylece bir alana HTML/JS enjekte edilse bile tarayıcı onu çalıştırmaz (XSS'e karşı ikinci savunma hattı).
    // style-src 'unsafe-inline': Bootstrap/Chart.js'in style özniteliği kullanımı için; stil enjeksiyonu kod çalıştıramaz.
    // Swagger arayüzü (geliştirmede ve demoda açılır) kendi gömülü betiklerini kullandığı için bu kuralın dışında.
    if (!context.Request.Path.StartsWithSegments("/swagger"))
    {
        headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
            "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    }
    await next();
});

// /metrics tarayıcı oturumu değil, izleme aracının anahtarını ister.
if (monitoring)
{
    var expected = System.Text.Encoding.UTF8.GetBytes($"Bearer {metricsToken}");
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/metrics") && !System.Security.Cryptography.CryptographicOperations
                .FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString()), expected))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Unauthorized");
            return;
        }
        await next();
    });
}

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// İlk giriş şifresi değiştirilmeden uygulamanın geri kalanına geçilemez.
// Kullanıcı hangi adrese giderse gitsin şifre değiştirme ekranına yönlendirilir;
// sadece /Account altındaki sayfalar (şifre değiştirme, çıkış) serbesttir.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true
        && context.User.HasClaim(AppClaims.MustChangePassword, "true")
        && !context.Request.Path.StartsWithSegments("/Account"))
    {
        if (ApiConventions.IsApiRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { title = "Önce geçici şifrenizi değiştirmelisiniz.", status = 403 });
            return;
        }
        context.Response.Redirect("/Account/ChangePassword");
        return;
    }

    await next();
});

// Zorunlu MFA kurulmadan (Security:RequireAdminMfa) uygulamanın geri kalanına geçilemez.
app.Use(async (context, next) =>
{
    if (context.User.HasClaim(AppClaims.MustSetupMfa, "true") && !context.Request.Path.StartsWithSegments("/Account"))
    {
        if (ApiConventions.IsApiRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { title = "Önce iki adımlı doğrulamayı kurmalısınız.", status = 403 });
        }
        else
            context.Response.Redirect("/Account/MfaSetup");
        return;
    }

    await next();
});

// Sağlık kontrolü: oturum gerektirmez, yalnızca "Healthy" / "Unhealthy" döner (ayrıntı vermez).
app.MapHealthChecks("/health").AllowAnonymous();
if (monitoring)
    app.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();

// Canlı güncelleme kanalı; oturum ister (genel yetki politikası), anonim bağlantı 401 alır.
app.MapHub<LiveHub>(LiveHub.Path);

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

if (inProcessSimulators)
    app.MapDemoErp();

// API belgesi oturum ister; Swagger arayüzü geliştirmede açıktır (gerçek kurulumda API yüzeyi ilan edilmez).
// Herkese açık demoda ikisi de girişsiz açılır, ama arayüzden yalnızca GET denenebilir (salt okunur).
var publicDemo = BlockedInPublicDemoAttribute.IsPublicDemo(app.Configuration);
var openApi = app.MapOpenApi();
if (publicDemo)
    openApi.AllowAnonymous();
else
    openApi.RequireAuthorization();
if (app.Environment.IsDevelopment() || publicDemo)
{
    app.UseSwaggerUI(options =>
    {
        if (!app.Environment.IsDevelopment())
            options.SupportedSubmitMethods(Swashbuckle.AspNetCore.SwaggerUI.SubmitMethod.Get);
        options.SwaggerEndpoint("/openapi/v1.json", "FabrikaVerimlilik MES API v1");
        options.RoutePrefix = "swagger";
        options.DocumentTitle = "FabrikaVerimlilik MES API";
    });
}

app.Run();

/// <summary>Entegrasyon testleri (WebApplicationFactory) uygulamayı bu sınıf üzerinden başlatır.</summary>
public partial class Program;