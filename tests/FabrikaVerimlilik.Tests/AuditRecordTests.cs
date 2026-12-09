using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Denetim kaydının içeriği: kim (ad + rol), ne zaman (saat sağlayıcıdan, UTC), eski değer, yeni değer ve hash zinciri.
/// Değişiklik ve silme işlemlerinin her biri için ayrı ayrı doğrulanır.
/// </summary>
public class AuditRecordTests : IDisposable
{
    private static readonly AuditActor Engineer = new("Zeynep Koç (MH-202)", "Vardiya Mühendisi");
    private static readonly AuditActor Admin = new("Selin Doğan (SF-301)", "Fabrika Müdürü");
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero));

    public AuditRecordTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.AddRange(
            new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true },
            new ProductionLine { Code = "HAT-02", Name = "HAT-02", IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private OperationRecordService Records(Data.AppDbContext db) => new(db, new AuditTrail(db, _clock), _clock);

    private async Task<AuditLogRecord> LastAuditAsync()
    {
        await using var db = _database.CreateContext();
        return await db.AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).FirstAsync();
    }

    private async Task<int> AddDowntimeAsync()
    {
        await using var db = _database.CreateContext();
        var result = await Records(db).AddAsync(new OperationRecordInput("DUR-1", "Duruş", "Rulman arızası", "HAT-01", 30, "Mehmet Kaya"),
            OperationRecordService.LossCategories, Engineer);
        return result.RecordId!.Value;
    }

    [Fact]
    public async Task Creation_StoresWho_When_AndTheNewValue()
    {
        await AddDowntimeAsync();

        var audit = await LastAuditAsync();
        Assert.Equal("Zeynep Koç (MH-202)", audit.UserName);                // kim
        Assert.Equal("Vardiya Mühendisi", audit.Role);                      // hangi rolle
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, audit.CreatedAt);      // ne zaman (UTC, saat sağlayıcıdan)
        Assert.Equal(DateTimeKind.Utc, audit.CreatedAt.Kind);
        Assert.Equal("Kayıt Eklendi", audit.Action);
        Assert.Contains("DUR-1 (HAT-01)", audit.Detail);
        Assert.Contains("Değer: 30", audit.Detail);                         // yeni değer
    }

    [Fact]
    public async Task Update_StoresTheOldAndTheNewValue()
    {
        var id = await AddDowntimeAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));

        await using (var db = _database.CreateContext())
        {
            var result = await Records(db).UpdateAsync(id,
                new OperationRecordInput("DUR-1", "Duruş", "Rulman arızası", "HAT-02", 45, "Mehmet Kaya", "İnceleniyor"), Admin);
            Assert.True(result.Success, result.Message);
        }

        var audit = await LastAuditAsync();
        Assert.Equal("Selin Doğan (SF-301)", audit.UserName);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, audit.CreatedAt);
        Assert.Equal("Kayıt Güncellendi", audit.Action);
        var parts = audit.Detail.Split('→');
        Assert.Equal(2, parts.Length);
        Assert.Contains("HAT-01", parts[0]);  // eski hat
        Assert.Contains("30", parts[0]);      // eski değer
        Assert.Contains("45", parts[1]);      // yeni değer
        Assert.Contains("İnceleniyor", parts[1]);
    }

    [Fact]
    public async Task Deletion_KeepsASummaryOfTheDeletedRecord()
    {
        var id = await AddDowntimeAsync();

        await using (var db = _database.CreateContext())
        {
            var result = await new RecordDeletionService(db, new AuditTrail(db, _clock)).DeleteAsync("Task", id, Admin);
            Assert.True(result.Success, result.Message);
        }

        var audit = await LastAuditAsync();
        Assert.Equal("Selin Doğan (SF-301)", audit.UserName);
        Assert.Equal("Kayıt Silindi", audit.Action);
        Assert.Contains("DUR-1 - Rulman arızası", audit.Detail);
        Assert.Contains("Hat: HAT-01", audit.Detail);
        Assert.Contains("Kayıp: 30", audit.Detail);                         // silinen değer kaybolmadı
    }

    [Fact]
    public async Task EveryChange_IsChained_AndTheChainVerifies()
    {
        var id = await AddDowntimeAsync();
        await using (var db = _database.CreateContext())
        {
            await Records(db).ToggleStatusAsync(id, Admin);
            await new RecordDeletionService(db, new AuditTrail(db, _clock)).DeleteAsync("Task", id, Admin);
        }

        await using var check = _database.CreateContext();
        var logs = await check.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(3, logs.Count);
        Assert.All(logs, l => Assert.Equal(64, l.ChainHash.Length));   // SHA-256, hex
        Assert.Equal(logs.Count, logs.Select(l => l.ChainHash).Distinct().Count());
        var report = await AuditChain.VerifyAsync(check);
        Assert.True(report.IsIntact);
        Assert.Equal(3, report.CheckedCount);
    }
}
