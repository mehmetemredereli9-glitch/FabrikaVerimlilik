using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// UTC geçişi: eski sürümün yerel saatle (İstanbul) yazdığı kayıtlar UTC'ye doğru çevriliyor mu, eski kapanışlara
/// vardiya günü / numarası doğru yazılıyor mu ve denetim zinciri bozulmadan yeniden kuruluyor mu?
/// </summary>
public class UtcMigrationTests
{
    private const string LastMigrationBeforeUtc = "20261209074241_RemovePayroll";

    [Fact]
    public async Task LocalTimestamps_BecomeUtc_AndOldClosuresGetTheirShift()
    {
        using var database = new TestDatabase(createSchema: false);
        await using (var old = database.CreateContext())
        {
            old.GetService<IMigrator>().Migrate(LastMigrationBeforeUtc);
            old.Database.ExecuteSqlRaw("""
                INSERT INTO ShiftClosures (ShiftCode, ShiftName, LineCode, ClosedAt, ClosedBy, PlannedUnits, ProducedUnits, ScrapUnits, DowntimeMinutes, OeeScore, IsLocked, Notes) VALUES
                ('VRD-A', '2. Vardiya', 'HAT-01', '2026-12-02 00:20:00', 'Eski', 480, 440, 6, 20, 90.4, 1, ''),
                ('VRD-B', '1. Vardiya (08:00-16:00)', 'HAT-01', '2026-12-02 16:05:00.1234567', 'Eski', 480, 440, 6, 20, 90.4, 1, ''),
                ('VRD-C', 'Vardiya Kapanış Özeti', 'HAT-02', '2026-12-03 07:55:00', 'Eski', 480, 440, 6, 20, 90.4, 1, '');
                """);
            old.Database.ExecuteSqlRaw("""
                INSERT INTO OperationTaskRecords (Code, Category, Title, LineCode, ImpactMinutesOrQty, Owner, Status, CreatedAt) VALUES
                ('DUR-1', 'Duruş', 'Rulman', 'HAT-01', 30, 'Test', 'Açık', '2026-12-02 10:00:00');
                """);
            old.Database.ExecuteSqlRaw("""
                INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail, ChainHash) VALUES
                ('2026-12-02 10:00:00.5', 'Eski', 'Admin', 'Test', 'Eski Kayıt', '-', 'ESKI-OZET');
                """);
        }

        await using (var db = database.CreateContext())
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);

        await using var check = database.CreateContext();
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());

        var closures = await check.ShiftClosures.AsNoTracking().ToDictionaryAsync(c => c.ShiftCode);

        // Gece yarısından sonra kapatılan akşam vardiyası kendi gününe (1 Aralık) yazılır.
        Assert.Equal((new DateOnly(2026, 12, 1), 2), (closures["VRD-A"].ShiftDate, closures["VRD-A"].ShiftNo));
        Assert.Equal(new DateTime(2026, 12, 1, 21, 20, 0), closures["VRD-A"].ClosedAt);

        Assert.Equal((new DateOnly(2026, 12, 2), 1), (closures["VRD-B"].ShiftDate, closures["VRD-B"].ShiftNo));
        Assert.Equal(new DateTime(2026, 12, 2, 13, 5, 0).AddTicks(1234567), closures["VRD-B"].ClosedAt); // kesir korunur

        // Adında numara olmayan kapanış: sabah 07:55 → gece vardiyası.
        Assert.Equal((new DateOnly(2026, 12, 3), 3), (closures["VRD-C"].ShiftDate, closures["VRD-C"].ShiftNo));

        var task = await check.OperationTaskRecords.AsNoTracking().SingleAsync();
        Assert.Equal(new DateTime(2026, 12, 2, 7, 0, 0), task.CreatedAt);
        Assert.Equal(new DateTime(2026, 12, 2, 10, 0, 0), task.CreatedAt.ToFactoryLocal()); // ekranda eski saat görünür

        // Eski özet sıfırlandı, zincir en eski kayıttan yeniden kuruldu ve bu duyuruldu.
        var old1 = await check.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "Eski Kayıt");
        Assert.Equal(new DateTime(2026, 12, 2, 7, 0, 0).AddMilliseconds(500), old1.CreatedAt);
        Assert.NotEqual("ESKI-OZET", old1.ChainHash);
        Assert.Contains(await check.AuditLogs.AsNoTracking().ToListAsync(), a => a.Action == "Denetim Zinciri Oluşturuldu");
        var chain = await AuditChain.VerifyAsync(check);
        Assert.True(chain.IsIntact);
        Assert.Equal(0, chain.UnchainedCount);
    }

    [Fact]
    public async Task ChainThatAlreadyStarted_IsNeverRecomputed()
    {
        using var database = new TestDatabase();
        await using (var db = database.CreateContext())
        {
            new AuditTrail(db).Add("A", "-", "Test", "Bir", "-");
            await db.SaveChangesAsync();
            // Biri kaydı değiştirdi: yeniden bağlama bunu "onaylamamalı".
            await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Detail = 'değişti'");
        }

        await using var check = database.CreateContext();
        Assert.Equal(0, await AuditChain.RebuildIfUnchainedAsync(check, "test"));
        Assert.False((await AuditChain.VerifyAsync(check)).IsIntact);
    }
}
