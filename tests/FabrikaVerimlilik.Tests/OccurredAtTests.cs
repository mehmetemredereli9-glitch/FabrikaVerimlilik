using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Duruş / fire kaydı girildiği ana değil olayın olduğu ana aittir: geç girilen kayıt doğru vardiyaya düşer,
/// kilitli vardiyaya ve geleceğe kayıt girilemez.
/// </summary>
public class OccurredAtTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly DateOnly Day = new(2026, 12, 9);
    private readonly TestDatabase _database = new();
    // Kayıt 2. vardiyada (17:00) giriliyor; olay 1. vardiyada olmuş.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(FactoryTime.ToUtc(new DateTime(2026, 12, 9, 17, 0, 0))));

    public OccurredAtTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "Hat 1", IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private static DateTime Local(int hour, int minute = 0) => new(2026, 12, 9, hour, minute, 0);

    private static OperationRecordInput Input(DateTime? occurred, string code = "DUR-10") =>
        new(code, "Duruş", "Rulman arızası", "HAT-01", 30, "Zeynep Koç", OccurredAt: occurred);

    private async Task<OperationResult> AddAsync(OperationRecordInput input)
    {
        await using var db = _database.CreateContext();
        return await new OperationRecordService(db, new AuditTrail(db), _clock)
            .AddAsync(input, OperationRecordService.LossCategories, Actor);
    }

    private async Task<int> SuggestedDowntimeAsync(int shiftNo)
    {
        await using var db = _database.CreateContext();
        var service = new ShiftClosureService(db, new AuditTrail(db), _clock);
        return (await service.SuggestAsync("HAT-01", ShiftCalendar.Of(Day, shiftNo))).DowntimeMinutes;
    }

    private async Task LockFirstShiftAsync()
    {
        await using var db = _database.CreateContext();
        db.ShiftClosures.Add(new ShiftClosureRecord
        {
            ShiftCode = "VRD-20261209-1", LineCode = "HAT-01", ShiftDate = Day, ShiftNo = 1, IsLocked = true,
            ClosedAt = _clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task LateEntry_IsCountedInShiftOfEvent()
    {
        Assert.True((await AddAsync(Input(Local(15, 30)))).Success);

        Assert.Equal(30, await SuggestedDowntimeAsync(1));
        Assert.Equal(0, await SuggestedDowntimeAsync(2));
    }

    [Fact]
    public async Task WithoutOccurredAt_UsesNow()
    {
        Assert.True((await AddAsync(Input(null))).Success);

        await using var db = _database.CreateContext();
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, (await db.OperationTaskRecords.SingleAsync()).OccurredAt);
    }

    [Fact]
    public async Task BackdatedIntoLockedShift_IsRejected()
    {
        await LockFirstShiftAsync();

        var result = await AddAsync(Input(Local(10)));

        Assert.False(result.Success);
        Assert.Contains("kilitli", result.Message);
    }

    [Fact]
    public async Task MovingRecordIntoLockedShift_IsRejected()
    {
        var added = await AddAsync(Input(null));
        await LockFirstShiftAsync();

        await using var db = _database.CreateContext();
        var result = await new OperationRecordService(db, new AuditTrail(db), _clock)
            .UpdateAsync(added.RecordId!.Value, Input(Local(10)), Actor);

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData(4, true)]   // istemci saati birkaç dakika ileride olabilir
    [InlineData(10, false)]
    public async Task FutureTime_AllowsOnlySmallClockSkew(int minutesAhead, bool accepted)
    {
        var result = await AddAsync(Input(Local(17, minutesAhead)));

        Assert.Equal(accepted, result.Success);
    }
}
