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
                        PlannedUnits, ProducedUnits, ScrapUnits, DowntimeMinutes, OeeScore, IsLocked, Notes, Revision, SearchKey, LineKey, BreakMinutes, PlannedStopMinutes)
                    VALUES ('VRD-20261201-1', '1. Vardiya (08:00-16:00)', 'HAT-01', '2026-12-01', 1, '2026-12-01 13:00:00',
                        'Diğer Mühendis', 480, 450, 3, 10, 93.0, 1, '', 0, '', 'hat-01', 0, 0)
                    """, cancellationToken);
            }
            return result;
        }
    }

    /// <summary>Kaydetme anında, tam önce, diğer mühendisin revizyonunu yazar (kayıt kilitlenir).</summary>
    private sealed class OtherEngineerRevisesFirst(TestDatabase database) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await using var other = database.CreateContext();
                var closure = await other.ShiftClosures.SingleAsync(cancellationToken);
                closure.ProducedUnits = 450;
                closure.ClosedBy = "Diğer Mühendis";
                closure.IsLocked = true;
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }

    private static CloseShiftRequest Request(int produced, int? revision = null) =>
        new(null, null, "HAT-01", 480, produced, 6, 30, null, Day, 1, revision);

    /// <summary>Vardiyayı kapatıp kilidini açar; iki mühendisin de okuduğu sürümü döndürür.</summary>
    private async Task<int> CloseAndUnlockAsync()
    {
        await using var db = _database.CreateContext();
        var service = new ShiftClosureService(db, new AuditTrail(db));
        var closed = await service.CloseShiftAsync(Request(440), Actor);
        await service.SetLockAsync(closed.ClosureId!.Value, false, "Fire adedi yanlış girilmiş", Actor);
        return (await db.ShiftClosures.AsNoTracking().SingleAsync()).Revision;
    }

    [Fact]
    public async Task SimultaneousRevision_SecondSaveIsRejected_AndFirstSurvives()
    {
        var read = await CloseAndUnlockAsync();

        await using (var db = _database.CreateContext(new OtherEngineerRevisesFirst(_database)))
        {
            var result = await new ShiftClosureService(db, new AuditTrail(db)).CloseShiftAsync(Request(400, read), Actor);

            Assert.False(result.Success);
            Assert.True(result.IsConflict);
            Assert.Equal(ShiftClosureService.StaleMessage, result.Message);
        }

        await using var check = _database.CreateContext();
        var closure = await check.ShiftClosures.SingleAsync();
        Assert.Equal("Diğer Mühendis", closure.ClosedBy);
        Assert.Equal(450, closure.ProducedUnits);
    }

    [Theory]
    [InlineData(false)] // eski sürüm
    [InlineData(true)]  // sürüm hiç gönderilmemiş
    public async Task StaleRevision_IsRejected_EvenAfterTheRecordIsUnlockedAgain(bool omitted)
    {
        var read = await CloseAndUnlockAsync();
        await using var db = _database.CreateContext();
        var service = new ShiftClosureService(db, new AuditTrail(db));

        var first = await service.CloseShiftAsync(Request(450, read), Actor);      // tekil revizyon eskisi gibi
        Assert.True(first.Success, first.Message);
        Assert.True(first.IsRevision);
        await service.SetLockAsync(first.ClosureId!.Value, false, "Üretim adedi tekrar kontrol edilecek", Actor);

        var second = await service.CloseShiftAsync(Request(400, omitted ? null : read), Actor);

        Assert.True(second.IsConflict);
        Assert.Equal(450, (await db.ShiftClosures.AsNoTracking().SingleAsync()).ProducedUnits);
    }

    [Fact]
    public async Task LockingWhileARevisionLandsFirst_IsRejected()
    {
        await CloseAndUnlockAsync();
        await using var db = _database.CreateContext(new OtherEngineerRevisesFirst(_database));
        var id = (await db.ShiftClosures.AsNoTracking().SingleAsync()).Id;

        var result = await new ShiftClosureService(db, new AuditTrail(db)).SetLockAsync(id, true, null, Actor);

        Assert.True(result.IsConflict);
        Assert.Equal(ShiftClosureService.StaleMessage, result.Message);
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
