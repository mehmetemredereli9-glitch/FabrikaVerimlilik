using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FabrikaVerimlilik.Tests;

/// <summary>Kayıt kodu veritabanında benzersizdir: aynı anda gelen iki istek aynı kodu yazamaz.</summary>
public class RecordCodeTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private readonly TestDatabase _database = new();

    public RecordCodeTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "Hat 1", IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    /// <summary>Kaydetme anında, tam önce, başka bir istek aynı kodu yazar (yalnız ilk denemede).</summary>
    private sealed class SameCodeFirst(TestDatabase database) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                var code = eventData.Context!.ChangeTracker.Entries<OperationTaskRecord>().Single().Entity.Code;
                await using var other = database.CreateContext();
                other.OperationTaskRecords.Add(new OperationTaskRecord { Code = code, Title = "Diğer istek" });
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }

    private async Task<OperationResult> AddWithRaceAsync(string? code)
    {
        await using var db = _database.CreateContext(new SameCodeFirst(_database));
        return await new OperationRecordService(db, new AuditTrail(db)).AddAsync(
            new OperationRecordInput(code, "Duruş", "Rulman arızası", "HAT-01", 30, "Zeynep Koç"),
            OperationRecordService.LossCategories, Actor);
    }

    [Fact]
    public async Task ConcurrentSameCode_IsRejectedWithMessage()
    {
        var result = await AddWithRaceAsync("DUR-10");

        Assert.False(result.Success);
        Assert.Contains("zaten mevcut", result.Message);
        await using var db = _database.CreateContext();
        Assert.Equal("Diğer istek", (await db.OperationTaskRecords.SingleAsync()).Title);
        Assert.Empty(await db.AuditLogs.ToListAsync()); // kaybeden isteğin izi kalmaz
    }

    [Fact]
    public async Task ConcurrentGeneratedCode_IsRetriedWithNewCode()
    {
        var result = await AddWithRaceAsync(code: null);

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        var codes = await db.OperationTaskRecords.Select(r => r.Code).ToListAsync();
        Assert.Equal(2, codes.Distinct().Count());
        Assert.Single(await db.AuditLogs.ToListAsync());
    }
}

/// <summary>Güncelleme: eski kayıtlar olay zamanını kayıt zamanından alır, yinelenen kodlar silinmeden ayrılır.</summary>
public class OccurredAtMigrationTests
{
    [Fact]
    public void ExistingRows_GetOccurredAt_AndDuplicateCodesAreRenamed()
    {
        using var database = new TestDatabase(createSchema: false);
        using var db = database.CreateContext();
        db.GetService<IMigrator>().Migrate("20261213160419_ReasonCode");
        db.Database.ExecuteSqlRaw("""
            INSERT INTO OperationTaskRecords (Id, Code, Category, Title, LineCode, ImpactMinutesOrQty, Owner, Status, CreatedAt, LossClass, ReasonCode, SearchKey, CategoryKey, StatusKey, LineKey) VALUES
              (1, 'DUR-1', 'Duruş', 'a', 'HAT-01', 1, 'x', 'Açık', '2026-12-01 07:00:00', '', '', '', '', '', ''),
              (2, 'DUR-1', 'Duruş', 'b', 'HAT-01', 1, 'x', 'Açık', '2026-12-02 07:00:00', '', '', '', '', '', ''),
              (3, 'ABCDEFGHIJKLMNOPQRSTUVWX', 'Fire', 'c', 'HAT-01', 1, 'x', 'Açık', '2026-12-03 07:00:00', '', '', '', '', '', ''),
              (4, 'ABCDEFGHIJKLMNOPQRSTUVWX', 'Fire', 'd', 'HAT-01', 1, 'x', 'Açık', '2026-12-03 08:00:00', '', '', '', '', '', '')
            """);

        db.Database.Migrate();

        var rows = db.OperationTaskRecords.AsNoTracking().OrderBy(r => r.Id).ToList();
        Assert.Equal(new[] { "DUR-1", "DUR-1-2", "ABCDEFGHIJKLMNOPQRSTUVWX", "ABCDEFGHIJKLMNOPQRSTUV-4" }, rows.Select(r => r.Code));
        Assert.All(rows, r => Assert.Equal(r.CreatedAt, r.OccurredAt));
    }
}
