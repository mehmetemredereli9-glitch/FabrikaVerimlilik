using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>Kayıt silme kuralları (eskiden controller'daydı, şimdi RecordDeletionService'te).</summary>
public class RecordDeletionServiceTests : IDisposable
{
    private static readonly AuditActor Admin = new("Selin Doğan (SF-301)", "Fabrika Müdürü");
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private async Task<OperationResult> DeleteAsync(string entity, int id)
    {
        await using var db = _database.CreateContext();
        return await new RecordDeletionService(db, new AuditTrail(db)).DeleteAsync(entity, id, Admin);
    }

    private async Task<T> AddAsync<T>(T entity) where T : class
    {
        await using var db = _database.CreateContext();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static ShiftClosureRecord Closure(bool locked) => new()
    {
        ShiftCode = "VRD-20261201-1", ShiftName = "1. Vardiya", LineCode = "HAT-01", ShiftDate = new DateOnly(2026, 12, 1), ShiftNo = 1,
        ClosedBy = "Test", PlannedUnits = 480, ProducedUnits = 440, IsLocked = locked
    };

    [Fact]
    public async Task LockedClosure_CannotBeDeleted()
    {
        var closure = await AddAsync(Closure(locked: true));

        var result = await DeleteAsync("ShiftClosure", closure.Id);

        Assert.False(result.Success);
        Assert.Contains("kilitli", result.Message);
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.ShiftClosures.CountAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [Fact]
    public async Task UnlockedClosure_IsDeleted_AndAudited_WithItsValues()
    {
        var closure = await AddAsync(Closure(locked: false));

        var result = await DeleteAsync("ShiftClosure", closure.Id);

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        Assert.Empty(await db.ShiftClosures.ToListAsync());
        var audit = await db.AuditLogs.SingleAsync();
        Assert.Equal("Vardiya Kapanışı Silindi", audit.Action);
        Assert.Contains("Üretim: 440/480", audit.Detail);
    }

    [Fact]
    public async Task LossCountedInALockedClosure_CannotBeDeleted()
    {
        var closure = await AddAsync(Closure(locked: true));
        var loss = await AddAsync(new OperationTaskRecord
        {
            Code = "DUR-1", Category = "Duruş", Title = "Rulman", LineCode = "HAT-01", ImpactMinutesOrQty = 30, Owner = "Test",
            ShiftClosureId = closure.Id
        });

        var result = await DeleteAsync("Task", loss.Id);

        Assert.False(result.Success);
        Assert.Contains("VRD-20261201-1", result.Message);
    }

    [Fact]
    public async Task DeletingAnEmployee_SignsOutTheLinkedAccount()
    {
        var employee = await AddAsync(new EmployeeRecord { Code = "OP-900", FullName = "Test Operatör", Role = "Operatör", TeamName = "A Ekibi" });
        var account = await AddAsync(new SystemUser
        {
            UserName = "test.operator", FullName = "Test Operatör", RoleCode = AppRoles.Worker, RoleLabel = "Operatör",
            PasswordHash = "x", IsActive = true, EmployeeId = employee.Id
        });
        var stampBefore = account.SecurityStamp;

        Assert.True((await DeleteAsync("Personnel", employee.Id)).Success);

        await using var db = _database.CreateContext();
        var after = await db.SystemUsers.SingleAsync(u => u.Id == account.Id);
        Assert.NotEqual(stampBefore, after.SecurityStamp); // açık oturum bir sonraki istekte düşer
        Assert.Null(after.EmployeeId);
    }

    [Theory]
    [InlineData("Bilinmeyen", 1, "Desteklenmeyen")]
    [InlineData("Task", 0, "Geçersiz")]
    [InlineData("Task", 999, "bulunamadı")]
    public async Task InvalidRequests_AreRejected_WithAClearMessage(string entity, int id, string expected)
    {
        var result = await DeleteAsync(entity, id);

        Assert.False(result.Success);
        Assert.Contains(expected, result.Message);
    }
}
