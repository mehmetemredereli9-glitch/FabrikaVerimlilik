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

var app = builder.Build();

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
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStaticFiles();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();