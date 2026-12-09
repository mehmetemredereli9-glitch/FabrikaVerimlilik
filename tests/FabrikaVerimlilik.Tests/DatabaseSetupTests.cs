using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Veritabanı kurulumu: migration'lar, örnek veriler ve eski veritabanı köprüsü.
///
/// Bu testler aynı zamanda bir güvence: biri modeli değiştirip migration eklemeyi unutursa
/// EF Core "bekleyen model değişikliği" hatası verir ve bu testler kırmızıya düşer.
/// </summary>
public class DatabaseSetupTests
{
    private const string LastMigrationBeforeBaseline = "20261128191537_AddPortalModules";

    [Fact]
    public async Task FreshInstall_AppliesAllMigrations_AndSeedsDemoData()
    {
        // GitHub'dan projeyi indirip ilk kez çalıştıran birinin durumu: hiç veritabanı yok.
        using var database = new TestDatabase(createSchema: false);
        await using var db = database.CreateContext();

        await DbInitializer.InitializeAsync(db, NullLogger.Instance);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        var users = await db.SystemUsers.AsNoTracking().ToListAsync();
        Assert.Equal(4, users.Count);
        Assert.All(users, u => Assert.True(u.MustChangePassword)); // ilk girişte şifre değiştirme zorunlu
        Assert.All(users, u => Assert.False(u.PasswordHash.Length == 64 && u.PasswordHash.All(Uri.IsHexDigit))); // tuzsuz SHA-256 yok

        Assert.Equal(3, await db.ThresholdRules.CountAsync());
        Assert.True(await db.EmployeeRecords.AnyAsync());
        Assert.True(await db.ProductionLines.AnyAsync());
    }

    [Fact]
    public async Task FreshInstall_DemoAdmin_CanLogInWithInitialPassword_AndMustChangeIt()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var setup = database.CreateContext())
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance);

        await using var db = database.CreateContext();
        var result = await new UserAuthService(db, NullLogger<UserAuthService>.Instance)
            .ValidateCredentialsAsync("selin.dogan", DbInitializer.DemoInitialPassword);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(AppRoles.Admin, result.User!.RoleCode);
        Assert.True(result.User.MustChangePassword);
    }

    [Fact]
    public async Task FreshInstall_WithoutInitialPassword_RefusesToCreateAccounts()
    {
        // Canlı ortamda Seed__InitialPassword verilmezse herkesin bildiği şifreyle Admin açılmamalı.
        using var database = new TestDatabase(createSchema: false);
        await using var db = database.CreateContext();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DbInitializer.InitializeAsync(db, NullLogger.Instance, initialPassword: null));

        Assert.Contains("Seed__InitialPassword", error.Message);
        Assert.Equal(0, await db.SystemUsers.CountAsync());
    }

    [Fact]
    public async Task FreshInstall_WithConfiguredPassword_DoesNotAcceptDemoPassword()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var setup = database.CreateContext())
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance, initialPassword: "Kurulum2026x");

        await using var db = database.CreateContext();
        var auth = new UserAuthService(db, NullLogger<UserAuthService>.Instance);

        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.ValidateCredentialsAsync("selin.dogan", DbInitializer.DemoInitialPassword)).Status);
        Assert.Equal(LoginStatus.Success, (await auth.ValidateCredentialsAsync("selin.dogan", "Kurulum2026x")).Status);
    }

    [Fact]
    public async Task StoredOeeScores_AreRecalculatedWithCurrentFormula()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var setup = database.CreateContext())
        {
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance);
            setup.ShiftClosures.Add(new FabrikaVerimlilik.Models.Entities.ShiftClosureRecord
            {
                ShiftCode = "VRD-ESKI", ShiftName = "1. Vardiya", LineCode = "HAT-01", ClosedAt = DateTime.Now, ClosedBy = "Test",
                PlannedUnits = 480, ProducedUnits = 440, ScrapUnits = 6, DowntimeMinutes = 20,
                OeeScore = 86.6, // eski formülün (duruşu iki kez sayan) sonucu
                IsLocked = true
            });
            await setup.SaveChangesAsync();
        }

        await using (var again = database.CreateContext())
            await DbInitializer.InitializeAsync(again, NullLogger.Instance);

        await using var db = database.CreateContext();
        Assert.Equal(90.4, (await db.ShiftClosures.SingleAsync(c => c.ShiftCode == "VRD-ESKI")).OeeScore, precision: 1);
    }

    [Fact]
    public async Task DemoOperations_AreRealistic_AndSeededOnlyOnce()
    {
        using var database = new TestDatabase(createSchema: false);
        for (var i = 0; i < 2; i++)
        {
            await using var setup = database.CreateContext();
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance, seedDemoOperations: true);
        }

        await using var db = database.CreateContext();
        var closures = await db.ShiftClosures.AsNoTracking().ToListAsync();

        Assert.InRange(closures.Count, 250, 270);                            // 3 hat × 3 vardiya × ~30 gün, ikinci açılışta tekrar yok
        Assert.All(closures, c => Assert.InRange(c.ScrapUnits, 0, c.ProducedUnits));
        Assert.All(closures, c => Assert.InRange(c.DowntimeMinutes, 0, 480));
        Assert.All(closures, c => Assert.Equal(ShiftClosureService.CalculateOee(c.DowntimeMinutes, c.PlannedUnits, c.ProducedUnits, c.ScrapUnits).Oee, c.OeeScore));
        Assert.InRange(OeeTotals.From(closures).Oee.Oee, 70, 92);            // gerçekçi fabrika OEE'si (%100 değil)

        var losses = await db.OperationTaskRecords.AsNoTracking().Where(t => t.Code.StartsWith("DUR-") || t.Code.StartsWith("FIR-")).ToListAsync();
        Assert.True(losses.Count > 30);
        Assert.True(losses.Select(t => t.CreatedAt.Date).Distinct().Count() > 20); // kayıtlar döneme yayılmış

        // Kapanış kodları vardiya takviminden; duruş / fire kayıtları kendi hattının, kendi vardiyasının kapanışına bağlı.
        Assert.All(closures, c => Assert.Equal(ShiftCalendar.Of(c.ShiftDate, c.ShiftNo).Code, c.ShiftCode));
        var byId = closures.ToDictionary(c => c.Id);
        var linked = losses.Where(t => t.ShiftClosureId != null).ToList();
        Assert.True(linked.Count > losses.Count / 2);
        Assert.All(linked, t =>
        {
            var owner = byId[t.ShiftClosureId!.Value];
            Assert.Equal(owner.LineCode, t.LineCode);
            Assert.True(ShiftCalendar.Of(owner.ShiftDate, owner.ShiftNo).Contains(t.CreatedAt));
        });
    }

    [Fact]
    public async Task ProductionInstall_CreatesOnlyOneAdmin_AndNoDemoRecords()
    {
        // Gerçek kurulum: ortak şifreli 4 demo hesap ya da sahte bordro / izin kaydı olmamalı.
        using var database = new TestDatabase(createSchema: false);
        await using (var setup = database.CreateContext())
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance, initialPassword: "Kurulum2026x", seedDemoData: false);

        await using var db = database.CreateContext();
        var user = await db.SystemUsers.SingleAsync();
        Assert.Equal(DbInitializer.BootstrapAdminUserName, user.UserName);
        Assert.Equal(AppRoles.Admin, user.RoleCode);
        Assert.True(user.MustChangePassword);
        Assert.Equal(0, await db.EmployeeRecords.CountAsync());
        Assert.Equal(0, await db.LeaveRequestRecords.CountAsync());
        Assert.Equal(0, await db.ShiftClosures.CountAsync());
    }

    [Fact]
    public async Task DemoRecords_DoNotComeBack_AfterATableIsEmptied()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var setup = database.CreateContext())
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance);

        await using (var admin = database.CreateContext())
        {
            admin.LeaveRequestRecords.RemoveRange(admin.LeaveRequestRecords);
            await admin.SaveChangesAsync();
        }

        await using (var restart = database.CreateContext())
            await DbInitializer.InitializeAsync(restart, NullLogger.Instance);

        await using var db = database.CreateContext();
        Assert.Equal(0, await db.LeaveRequestRecords.CountAsync()); // eskiden her açılışta geri geliyordu
    }

    [Fact]
    public async Task InitializingTwice_IsHarmless()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var first = database.CreateContext())
            await DbInitializer.InitializeAsync(first, NullLogger.Instance);

        await using var second = database.CreateContext();
        await DbInitializer.InitializeAsync(second, NullLogger.Instance);

        Assert.Equal(4, await second.SystemUsers.CountAsync()); // örnek veriler ikinci kez eklenmedi
        Assert.Equal(3, await second.ThresholdRules.CountAsync());
    }

    [Fact]
    public async Task LegacyDatabase_IsUpgradedWithoutDataLoss()
    {
        // Migration öncesi sürümün bıraktığı veritabanını taklit ediyoruz:
        // eski migration'lar uygulanmış, bazı tablolar ise koddan elle yaratılmış.
        using var database = new TestDatabase(createSchema: false);
        await using (var legacy = database.CreateContext())
        {
            legacy.GetService<IMigrator>().Migrate(LastMigrationBeforeBaseline);

            legacy.Database.ExecuteSqlRaw(@"
                CREATE TABLE AuditLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT, CreatedAt TEXT NOT NULL, UserName TEXT NOT NULL,
                    Role TEXT NOT NULL, Module TEXT NOT NULL, Action TEXT NOT NULL, Detail TEXT NOT NULL);");
            legacy.Database.ExecuteSqlRaw(@"
                INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail) VALUES
                ('01.12.2026 22:49:09', 'Selin Doğan', 'Admin', 'Çalışma Planları', 'Eski Kayıt', 'gg.aa.yyyy biçimi'),
                ('2026-12-08 12:35:30.67633', 'Selin Doğan', 'Admin', 'Kimlik Doğrulama', 'Yeni Kayıt', 'EF biçimi');");

            // Eski SystemUsers: güvenlik kolonları henüz yok, şifre tuzsuz SHA-256 ("1234").
            legacy.Database.ExecuteSqlRaw(@"
                CREATE TABLE SystemUsers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT, UserName TEXT NOT NULL UNIQUE, FullName TEXT NOT NULL,
                    RoleCode TEXT NOT NULL, RoleLabel TEXT NOT NULL, PasswordHash TEXT NOT NULL, IsActive INTEGER NOT NULL DEFAULT 1);");
            legacy.Database.ExecuteSqlRaw(@"
                INSERT INTO SystemUsers (UserName, FullName, RoleCode, RoleLabel, PasswordHash, IsActive) VALUES
                ('eski.kullanici', 'Eski Kullanıcı', 'Admin', 'Admin', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1);");
        }

        await using (var db = database.CreateContext())
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);

        await using var check = database.CreateContext();

        // Şema artık tamamen migration düzeninde.
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Contains(await check.Database.GetAppliedMigrationsAsync(), m => m.EndsWith("_ConsolidateSchema"));

        // Eski tarih düzeltildi: 01.12.2026 → 1 Aralık (12 Ocak değil); yerel saat (UTC+3) UTC'ye çevrildi.
        var oldEntry = await check.AuditLogs.SingleAsync(a => a.Action == "Eski Kayıt");
        Assert.Equal(new DateTime(2026, 12, 1, 19, 49, 9), oldEntry.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, oldEntry.CreatedAt.Kind);
        var newEntry = await check.AuditLogs.SingleAsync(a => a.Action == "Yeni Kayıt");
        Assert.Equal(new DateTime(2026, 12, 8, 9, 35, 30).AddTicks(6763300), newEntry.CreatedAt); // salise kaybolmadı

        // Veri kaybı yok; eski kayıtlar hash zincirine bağlandı ve bu bir denetim kaydıyla duyuruldu.
        Assert.Equal(3, await check.AuditLogs.CountAsync());
        Assert.Contains(await check.AuditLogs.ToListAsync(), a => a.Action == "Denetim Zinciri Oluşturuldu");
        var chain = await AuditChain.VerifyAsync(check);
        Assert.True(chain.IsIntact);
        Assert.Equal(0, chain.UnchainedCount);

        // Eski kullanıcı korunmuş; seed onu ezmedi, demo kullanıcılar da eklenmedi.
        var users = await check.SystemUsers.AsNoTracking().ToListAsync();
        Assert.Single(users);
        Assert.True(users[0].MustChangePassword); // yeni kolon varsayılanı: ilk girişte değiştir

        // Eski şifreyle giriş hâlâ çalışıyor (ve hash yükseltiliyor).
        var login = await new UserAuthService(check, NullLogger<UserAuthService>.Instance)
            .ValidateCredentialsAsync("eski.kullanici", "1234");
        Assert.Equal(LoginStatus.Success, login.Status);

        // Köprünün yarattığı tablolar EF ile kullanılabiliyor.
        Assert.Equal(3, await check.ThresholdRules.CountAsync());
        Assert.Equal(0, await check.ActionItems.CountAsync());
    }
}
