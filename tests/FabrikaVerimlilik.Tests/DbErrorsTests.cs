using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Yalnızca benzersizlik ihlali "başka kullanıcı kapattı" çakışmasıdır; diğer veritabanı hataları
/// yanıltıcı bir mesajla örtülmemeli.
/// </summary>
public class DbErrorsTests : IDisposable
{
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private static ShiftClosureRecord Closure() => new()
    {
        ShiftCode = "VRD-20261201-1", ShiftName = "1. Vardiya", LineCode = "HAT-01", ShiftDate = new DateOnly(2026, 12, 1), ShiftNo = 1,
        ClosedBy = "Test", PlannedUnits = 480, ProducedUnits = 440, IsLocked = true
    };

    [Fact]
    public async Task DuplicateShift_IsAUniqueViolation()
    {
        await using (var db = _database.CreateContext())
        {
            db.ShiftClosures.Add(Closure());
            await db.SaveChangesAsync();
        }

        await using var second = _database.CreateContext();
        second.ShiftClosures.Add(Closure());
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());

        Assert.True(DbErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public async Task MissingForeignKey_IsNotTreatedAsAConflict()
    {
        await using var db = _database.CreateContext();
        db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = "DUR-1", Category = "Duruş", Title = "Test", LineCode = "HAT-01", ImpactMinutesOrQty = 5, ShiftClosureId = 999
        });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.False(DbErrors.IsUniqueViolation(ex));
    }
}
