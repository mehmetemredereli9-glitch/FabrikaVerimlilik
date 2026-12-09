using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Tests.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Saate bağlı kurallar sabit bir saatle (FakeTimeProvider) test edilir: gece yarısı, vardiya başlangıcı,
/// kilit süresinin dolması. Gerçek saate bağlı test, günün hangi saatinde çalıştığına göre farklı sonuç verirdi.
/// </summary>
public class ClockTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private readonly TestDatabase _database = new();

    public ClockTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    /// <summary>Fabrika saatiyle (İstanbul) verilen ana ayarlanmış saat.</summary>
    private static FakeTimeProvider At(int month, int day, int hour, int minute) =>
        new(new DateTimeOffset(FactoryTime.ToUtc(new DateTime(2026, month, day, hour, minute, 0)), TimeSpan.Zero));

    private async Task<ShiftClosureResult> CloseAsync(TimeProvider clock, CloseShiftRequest request)
    {
        await using var db = _database.CreateContext();
        return await new ShiftClosureService(db, new AuditTrail(db, clock), clock).CloseShiftAsync(request, Actor);
    }

    [Fact]
    public async Task AfterMidnight_ClosingWithoutAShift_GoesToTheEveningShiftOfThePreviousDay()
    {
        // 10 Aralık 00:30: biten vardiya 9 Aralık 2. vardiya (16-24); 10 Aralık'a ya da UTC gününe yazılmamalı.
        var clock = At(12, 10, 0, 30);
        var result = await CloseAsync(clock, new CloseShiftRequest("ESKI-API-1", "-", "HAT-01", 480, 440, 6, 20, null));

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        var closure = await db.ShiftClosures.SingleAsync();
        Assert.Equal(new DateOnly(2026, 12, 9), closure.ShiftDate);
        Assert.Equal(2, closure.ShiftNo);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, closure.ClosedAt);
    }

    [Fact]
    public async Task Shift_CanBeClosedOnlyOnceItHasStarted()
    {
        var clock = At(12, 9, 7, 59);
        var request = new CloseShiftRequest(null, null, "HAT-01", 480, 440, 6, 20, null, new DateOnly(2026, 12, 9), 1);

        var tooEarly = await CloseAsync(clock, request);
        Assert.False(tooEarly.Success);
        Assert.Contains("henüz başlamadı", tooEarly.Message);

        clock.Advance(TimeSpan.FromMinutes(1)); // 08:00: 1. vardiya başladı
        Assert.True((await CloseAsync(clock, request)).Success);
    }

    [Fact]
    public async Task AuditAndRecordTimestamps_ComeFromTheClock()
    {
        var clock = At(12, 9, 23, 59);
        await using (var db = _database.CreateContext())
        {
            var result = await new OperationRecordService(db, new AuditTrail(db, clock), clock).AddAsync(
                new OperationRecordInput("DUR-1", "Duruş", "Rulman arızası", "HAT-01", 30, "Test"),
                OperationRecordService.LossCategories, Actor);
            Assert.True(result.Success, result.Message);
        }

        await using var check = _database.CreateContext();
        var expected = clock.GetUtcNow().UtcDateTime;
        Assert.Equal(expected, (await check.OperationTaskRecords.SingleAsync()).CreatedAt);
        Assert.Equal(expected, (await check.AuditLogs.SingleAsync()).CreatedAt);
        Assert.Equal(new DateTime(2026, 12, 9, 23, 59, 0), expected.ToFactoryLocal()); // ekranda fabrika saati
    }

    [Fact]
    public async Task AccountLockout_EndsExactlyWhenItsTimeIsUp()
    {
        const string user = "test.muhendis", password = "DogruSifre2026";
        await using (var db = _database.CreateContext())
        {
            db.SystemUsers.Add(new SystemUser
            {
                UserName = user, FullName = "Test", RoleCode = AppRoles.Engineer, RoleLabel = "Mühendis",
                PasswordHash = UserAuthService.HashPassword(user, password), IsActive = true
            });
            await db.SaveChangesAsync();
        }

        var clock = At(12, 9, 10, 0);
        async Task<LoginStatus> LoginAsync(string pwd)
        {
            await using var db = _database.CreateContext();
            return (await new UserAuthService(db, NullLogger<UserAuthService>.Instance, clock).ValidateCredentialsAsync(user, pwd)).Status;
        }

        for (var i = 0; i < UserAuthService.MaxFailedAttempts; i++)
            await LoginAsync("yanlis");

        Assert.Equal(LoginStatus.LockedOut, await LoginAsync(password));      // doğru şifre de kilitliyken reddedilir

        clock.Advance(UserAuthService.LockoutDuration - TimeSpan.FromSeconds(1));
        Assert.Equal(LoginStatus.LockedOut, await LoginAsync(password));      // bir saniye kala hâlâ kilitli

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(LoginStatus.Success, await LoginAsync(password));        // süre dolunca açılır
    }

    [Fact]
    public async Task ClosingForm_AtNight_DefaultsToTheEveningShift_EndToEnd()
    {
        // Uygulamanın tamamı 10 Aralık 00:30 (İstanbul) saatiyle çalışıyor; form 9 Aralık 2. vardiyayı önermeli.
        using var factory = new TestAppFactory { Clock = At(12, 10, 0, 30) };
        var html = await factory.CreateClientAs(AppRoles.Engineer).GetStringAsync("/Portal/ShiftClosures");

        Assert.Contains("value=\"2026-12-09\"", html);
        Assert.Matches("<option value=\"2\" selected=\"selected\"", html);
    }
}
