using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Eşzamanlı kapanış: iki mühendis aynı vardiyayı aynı anda kapatıyor. Servisin "zaten kapatılmış mı?" kontrolü
/// ikisinde de "hayır" der; yarışı veritabanının benzersiz index'i çözer. Kaybeden taraf yanıltıcı bir hata değil,
/// anlaşılır bir çakışma mesajı almalı ve yarım kayıt (kapanışsız denetim kaydı, bağlanmış duruş) kalmamalı.
/// </summary>
public class ConcurrencyTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly DateOnly Day = new(2026, 12, 1);
    private readonly TestDatabase _database = new();

    public ConcurrencyTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true });
        db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = "DUR-1", Category = "Duruş", Title = "Rulman", LineCode = "HAT-01", ImpactMinutesOrQty = 30, Owner = "Test",
            CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 12, 1, 10, 0, 0))
        });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    /// <summary>Kaydetme anında, tam önce, diğer mühendisin kapanışını veritabanına yazar.</summary>
    private sealed class OtherEngineerClosesFirst(TestDatabase database) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                // Diğer mühendisin isteği: ayrı bir DbContext (aynı veritabanı).
                await using var other = database.CreateContext();
                await other.Database.ExecuteSqlRawAsync("""
                    INSERT INTO ShiftClosures (ShiftCode, ShiftName, LineCode, ShiftDate, ShiftNo, ClosedAt, ClosedBy,
                        PlannedUnits, ProducedUnits, ScrapUnits, DowntimeMinutes, OeeScore, IsLocked, Notes)
                    VALUES ('VRD-20261201-1', '1. Vardiya (08:00-16:00)', 'HAT-01', '2026-12-01', 1, '2026-12-01 13:00:00',
                        'Diğer Mühendis', 480, 450, 3, 10, 93.0, 1, '')
                    """, cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task SimultaneousClosing_LoserGetsAConflict_AndNothingHalfSaved()
    {
        await using (var db = _database.CreateContext(new OtherEngineerClosesFirst(_database)))
        {
            var result = await new ShiftClosureService(db, new AuditTrail(db)).CloseShiftAsync(
                new CloseShiftRequest(null, null, "HAT-01", 480, 440, 6, 30, null, Day, 1), Actor);

            Assert.False(result.Success);
            Assert.True(result.IsConflict);
            Assert.Contains("az önce başka bir kullanıcı", result.Message);
        }

        await using var check = _database.CreateContext();
        var closure = await check.ShiftClosures.SingleAsync();           // yalnızca kazananın kaydı
        Assert.Equal("Diğer Mühendis", closure.ClosedBy);
        Assert.Empty(await check.AuditLogs.ToListAsync());               // kaybedenin denetim kaydı da geri alındı
        Assert.Null((await check.OperationTaskRecords.SingleAsync()).ShiftClosureId); // duruş yarım bağlanmadı
    }
}
