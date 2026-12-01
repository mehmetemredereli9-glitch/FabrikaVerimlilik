using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=FabrikaVerimlilik.db"));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
    });

builder.Services.AddAuthorization();

builder.Services.AddControllersWithViews(options =>
{
    var policy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.Filters.Add(new AuthorizeFilter(policy));
});

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession();
var app = builder.Build();
var reliabilitySvc = new EnterpriseReliabilityService(app.Environment.ContentRootPath);
reliabilitySvc.HardenDatabaseAndEnsureIntegrityChain();
var enterpriseSvc = new EnterpriseGovernanceService(app.Environment.ContentRootPath);
enterpriseSvc.EnsureEnterpriseSchemaAndSeed();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();

    db.Database.ExecuteSqlRaw(@"
        CREATE TABLE IF NOT EXISTS AuditLogs (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            CreatedAt TEXT NOT NULL,
            UserName TEXT NOT NULL,
            Role TEXT NOT NULL,
            Module TEXT NOT NULL,
            Action TEXT NOT NULL,
            Detail TEXT NOT NULL
        );");

    db.Database.ExecuteSqlRaw(@"
        CREATE TABLE IF NOT EXISTS ShiftClosures (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            ShiftCode TEXT NOT NULL,
            ShiftName TEXT NOT NULL,
            LineCode TEXT NOT NULL,
            ClosedAt TEXT NOT NULL,
            ClosedBy TEXT NOT NULL,
            PlannedUnits INTEGER NOT NULL,
            ProducedUnits INTEGER NOT NULL,
            ScrapUnits INTEGER NOT NULL,
            DowntimeMinutes INTEGER NOT NULL,
            OeeScore REAL NOT NULL,
            IsLocked INTEGER NOT NULL,
            Notes TEXT NOT NULL
        );");

        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS SystemUsers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserName TEXT NOT NULL UNIQUE,
                FullName TEXT NOT NULL,
                RoleCode TEXT NOT NULL,
                RoleLabel TEXT NOT NULL,
                PasswordHash TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1
            );
        ");
        db.Database.ExecuteSqlRaw(@"
            INSERT OR IGNORE INTO SystemUsers (UserName, FullName, RoleCode, RoleLabel, PasswordHash, IsActive) VALUES
            ('selin.dogan', 'Selin Doğan', 'Admin', 'Fabrika Müdürü / Admin', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
            ('zeynep.koc', 'Zeynep Koç', 'Engineer', 'Vardiya Mühendisi', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
            ('mehmet.kaya', 'Mehmet Kaya', 'Worker', 'Hat Operatörü', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
            ('ali.yilmaz', 'Ali Yılmaz', 'Worker', 'Düz İşçi / Saha Personeli', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1);
        ");
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStaticFiles();
app.UseRouting();
app.UseSession();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();