using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Canlı ekran bildirimleri (SignalR'a giden olaylar): doğru olay, doğru kişiye, yalnızca kayıt başarılıysa.
/// SignalR'ın kendisi yerine sahte bir yayıncı kullanılır; uçtan uca bağlantı Integration/LiveHubTests'te.
/// </summary>
public class LiveUpdateTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly DateOnly Day = new(2026, 12, 1);

    private readonly TestDatabase _database = new();
    private readonly FakePublisher _publisher = new();

    public LiveUpdateTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-02", Name = "HAT-02", IsActive = true });
        db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = "DUR-1", Category = "Duruş", Title = "Rulman arızası", LineCode = "HAT-02", ImpactMinutesOrQty = 30,
            Owner = "Test", Status = "Açık", CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 12, 1, 2, 30, 0))
        });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private AppDbContext Context() => _database.CreateContext(new LiveUpdateInterceptor(_publisher, NullLogger<LiveUpdateInterceptor>.Instance));

    private async Task<ShiftClosureResult> CloseAsync(int shiftNo = 3, DateOnly? day = null)
    {
        await using var db = Context();
        var date = day ?? Day;
        var revision = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.LineCode == "HAT-02" && c.ShiftDate == date && c.ShiftNo == shiftNo)
            .Select(c => (int?)c.Revision).FirstOrDefaultAsync();
        return await new ShiftClosureService(db, new AuditTrail(db))
            .CloseShiftAsync(new CloseShiftRequest(null, null, "HAT-02", 480, 440, 5, 30, null, date, shiftNo, revision), Actor);
    }

    [Fact]
    public async Task ClosingAShift_AnnouncesOneClosure_ToEveryone_WithTheOee()
    {
        var result = await CloseAsync();
        Assert.True(result.Success, result.Message);

        var update = Assert.Single(_publisher.Updates);  // bağlanan duruş kaydı ayrıca duyurulmaz
        Assert.Equal("closure", update.Kind);
        Assert.Equal(LiveAudience.Everyone, update.Audience);
        Assert.Equal("HAT-02", update.LineCode);
        Assert.Contains("HAT-02 vardiyası kapatıldı", update.Title);
        Assert.Contains("OEE %", update.Detail);
        Assert.Contains("kilitlendi", update.Detail);
    }

    [Fact]
    public async Task RejectedClosure_AnnouncesNothing()
    {
        Assert.True((await CloseAsync()).Success);
        _publisher.Updates.Clear();

        var again = await CloseAsync();  // aynı vardiya ikinci kez kapatılamaz

        Assert.False(again.Success);
        Assert.Empty(_publisher.Updates);
    }

    [Fact]
    public async Task FailedDatabaseWrite_AnnouncesNothing()
    {
        await using var db = Context();
        // Aynı hat + vardiya kodu iki kez: benzersizlik kuralı kaydı reddeder.
        db.ShiftClosures.AddRange(Closure("VRD-X"), Closure("VRD-X"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Empty(_publisher.Updates);
    }

    [Fact]
    public async Task Unlocking_IsAnnouncedToManagersOnly_AndRevisionToEveryone()
    {
        var closed = await CloseAsync();
        _publisher.Updates.Clear();

        await using (var db = Context())
        {
            var unlock = await new ShiftClosureService(db, new AuditTrail(db))
                .SetLockAsync(closed.ClosureId!.Value, false, "Sayaç yanlış okunmuş, düzeltilecek", Actor);
            Assert.True(unlock.Success, unlock.Message);
        }

        var unlocked = Assert.Single(_publisher.Updates);
        Assert.Equal("closure-lock", unlocked.Kind);
        Assert.Equal(LiveAudience.Managers, unlocked.Audience);
        Assert.Contains("kilidi açıldı", unlocked.Title);
        _publisher.Updates.Clear();

        var revised = await CloseAsync();  // kilidi açık kapanış yeniden kapatılınca revize edilir
        Assert.True(revised.Success, revised.Message);
        var update = Assert.Single(_publisher.Updates);
        Assert.Equal(LiveAudience.Everyone, update.Audience);
        Assert.Contains("revize", update.Title);
    }

    [Theory]
    [InlineData("Duruş", "danger", "dk")]
    [InlineData("Fire", "warning", "adet")]
    [InlineData("Görev", "info", "HAT-02")]
    public async Task NewRecords_AreAnnounced_WithTheirOwnColour(string category, string severity, string expectedText)
    {
        await using var db = Context();
        db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = "NEW-1", Category = category, Title = "Konveyör sıkışması", LineCode = "HAT-02",
            ImpactMinutesOrQty = 12, Owner = "Test", Status = "Açık"
        });
        await db.SaveChangesAsync();

        var update = Assert.Single(_publisher.Updates);
        Assert.Equal(severity, update.Severity);
        Assert.Contains(expectedText, update.Detail);
        Assert.Contains("Konveyör sıkışması", update.Detail);
    }

    [Fact]
    public async Task ManyChangesAtOnce_AreSummarized_IntoOneNotification()
    {
        await using (var db = Context())
        {
            for (var i = 1; i <= 5; i++)
                db.ShiftClosures.Add(Closure($"VRD-{i}"));
            await db.SaveChangesAsync();
        }

        var update = Assert.Single(_publisher.Updates);
        Assert.Equal("5 vardiya kapanışı kaydedildi", update.Title);
        Assert.Contains("HAT-02", update.Detail);
    }

    [Fact]
    public async Task PublisherFailure_DoesNotBreakTheSave()
    {
        var failing = new FakePublisher { Fail = true };
        await using (var db = _database.CreateContext(new LiveUpdateInterceptor(failing, NullLogger<LiveUpdateInterceptor>.Instance)))
        {
            db.ShiftClosures.Add(Closure("VRD-OK"));
            await db.SaveChangesAsync();
        }

        await using var check = _database.CreateContext();
        Assert.True(await check.ShiftClosures.AnyAsync(c => c.ShiftCode == "VRD-OK"));
    }

    [Fact]
    public void Summarize_KeepsAudiencesApart()
    {
        var updates = Enumerable.Range(1, 4).Select(i => new LiveUpdate("closure-lock", "x", "y", "HAT-0" + i, LiveAudience.Managers, "warning"))
            .Append(new LiveUpdate("closure", "Kapandı", "z", "HAT-01", LiveAudience.Everyone, "success"))
            .ToList();

        var result = LiveUpdateInterceptor.Summarize(updates);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, u => u.Audience == LiveAudience.Managers && u.Title == "4 kapanışın kilidi değişti");
        Assert.Contains(result, u => u.Audience == LiveAudience.Everyone && u.Title == "Kapandı");
    }

    private static ShiftClosureRecord Closure(string code) => new()
    {
        ShiftCode = code, ShiftName = "Test", LineCode = "HAT-02", ShiftDate = Day, ShiftNo = 1,
        ClosedAt = DateTime.UtcNow, ClosedBy = "test", PlannedUnits = 480, ProducedUnits = 440, ScrapUnits = 5,
        DowntimeMinutes = 30, OeeScore = 80, IsLocked = true, Notes = string.Empty
    };

    private sealed class FakePublisher : ILiveUpdatePublisher
    {
        public List<LiveUpdate> Updates { get; } = new();
        public bool Fail { get; init; }

        public Task PublishAsync(IReadOnlyList<LiveUpdate> updates, CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new InvalidOperationException("SignalR kapalı");
            Updates.AddRange(updates);
            return Task.CompletedTask;
        }
    }
}
