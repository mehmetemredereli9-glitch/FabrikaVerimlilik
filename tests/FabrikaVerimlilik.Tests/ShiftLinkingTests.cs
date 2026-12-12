using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Duruş / fire kayıtlarının vardiya kapanışına bağlanması: öneri doğru vardiyayı buluyor mu, bir kayıp iki
/// vardiyada sayılabiliyor mu, kilitli kapanışın kaydı değiştirilebiliyor mu?
/// Örnek vardiya: 1 Aralık 2026 gece vardiyası (3), HAT-02, fabrika saatiyle 00:00-08:00.
/// </summary>
public class ShiftLinkingTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly DateOnly Day = new(2026, 12, 1);
    private static readonly ShiftWindow Night = ShiftCalendar.Of(Day, 3);

    private readonly TestDatabase _database = new();

    public ShiftLinkingTests()
    {
        using var db = _database.CreateContext();
        foreach (var code in new[] { "HAT-01", "HAT-02" })
            db.ProductionLines.Add(new ProductionLine { Code = code, Name = code, IsActive = true });

        db.OperationTaskRecords.AddRange(
            Record("DUR-1", "Duruş", "HAT-02", 30, 12, 1, 2, 30),  // gece 02:30: dahil
            Record("FIR-1", "Fire", "HAT-02", 5, 12, 1, 7, 59),    // vardiya bitmeden bir dakika önce: dahil
            Record("DUR-2", "Duruş", "HAT-02", 40, 12, 1, 8, 0),   // 08:00 = 1. vardiya: hariç
            Record("DUR-3", "Duruş", "HAT-01", 50, 12, 1, 3, 0),   // başka hat: hariç
            Record("DUR-4", "Duruş", "HAT-02", 60, 11, 30, 23, 59), // önceki günün akşam vardiyası: hariç
            Record("GRV-1", "Görev", "HAT-02", 15, 12, 1, 4, 0));  // görev, kayıp değil: hariç
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    /// <summary>Saat fabrika saatidir; kayda UTC yazılır.</summary>
    private static OperationTaskRecord Record(string code, string category, string line, int impact, int month, int day, int hour, int minute) => new()
    {
        Code = code, Category = category, Title = code + " açıklama", LineCode = line, ImpactMinutesOrQty = impact,
        Owner = "Test", Status = "Açık", CreatedAt = FactoryTime.ToUtc(new DateTime(2026, month, day, hour, minute, 0))
    };

    private static CloseShiftRequest Request(int downtime = 30, int scrap = 5, string line = "HAT-02", DateOnly? day = null, int shiftNo = 3) =>
        new(null, null, line, 480, 440, scrap, downtime, null, day ?? Day, shiftNo);

    private async Task<ShiftClosureResult> CloseAsync(CloseShiftRequest request)
    {
        await using var db = _database.CreateContext();
        // Form gibi: varsa kaydın güncel sürümünü okuyup isteğe koyar.
        var revision = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.LineCode == request.LineCode && c.ShiftDate == request.ShiftDate && c.ShiftNo == request.ShiftNo)
            .Select(c => (int?)c.Revision).FirstOrDefaultAsync();
        return await new ShiftClosureService(db, new AuditTrail(db)).CloseShiftAsync(request with { Revision = revision }, Actor);
    }

    private async Task<ShiftLossSuggestion> SuggestAsync(int? ownClosureId = null)
    {
        await using var db = _database.CreateContext();
        return await new ShiftClosureService(db, new AuditTrail(db)).SuggestAsync("hat-02", Night, ownClosureId);
    }

    private async Task<Dictionary<string, int?>> LinksAsync()
    {
        await using var db = _database.CreateContext();
        return await db.OperationTaskRecords.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.ShiftClosureId);
    }

    private async Task UnlockAsync()
    {
        await using var db = _database.CreateContext();
        (await db.ShiftClosures.SingleAsync()).IsLocked = false;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Suggestion_UsesOnlyThisLineAndShiftHours_InFactoryTime()
    {
        var s = await SuggestAsync();

        Assert.Equal(30, s.DowntimeMinutes);
        Assert.Equal(5, s.ScrapUnits);
        Assert.Equal(new[] { "DUR-1", "FIR-1" }, s.Records.Select(r => r.Code));
        Assert.Equal("HAT-02", s.LineCode);
    }

    [Fact]
    public async Task Closing_UsesCalendarCodeAndName_AndLinksTheRecords()
    {
        var result = await CloseAsync(Request());

        Assert.True(result.Success, result.Message);
        Assert.Contains("2 duruş / fire kaydı bu kapanışa bağlandı", result.Message);

        await using var db = _database.CreateContext();
        var closure = await db.ShiftClosures.SingleAsync();
        Assert.Equal("VRD-20261201-3", closure.ShiftCode);
        Assert.Equal("3. Vardiya (00:00-08:00)", closure.ShiftName);
        Assert.Equal(Day, closure.ShiftDate);
        Assert.Equal(3, closure.ShiftNo);

        var links = await LinksAsync();
        Assert.Equal(closure.Id, links["DUR-1"]);
        Assert.Equal(closure.Id, links["FIR-1"]);
        Assert.Null(links["DUR-2"]);
        Assert.Null(links["DUR-3"]);
        Assert.Null(links["DUR-4"]);
        Assert.Null(links["GRV-1"]);
    }

    [Fact]
    public async Task LinkedRecords_AreNotSuggestedAgain_SoALossCountsOnce()
    {
        await CloseAsync(Request());

        var again = await SuggestAsync();
        Assert.Empty(again.Records);
        Assert.Equal(0, again.DowntimeMinutes);
    }

    [Fact]
    public async Task ValuesDifferentFromRecords_AreAllowed_ButAudited()
    {
        // Mühendis kayda girmemiş 15 dk mikro duruşu ekledi.
        var result = await CloseAsync(Request(downtime: 45));

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        Assert.Equal(45, (await db.ShiftClosures.SingleAsync()).DowntimeMinutes);
        var audit = await db.AuditLogs.SingleAsync();
        Assert.Contains("Kayıtlardan: Duruş 30dk, Fire 5 (DUR-1, FIR-1)", audit.Detail);
        Assert.Contains("GİRİLEN DEĞER KAYITLARDAN FARKLI", audit.Detail);
    }

    [Fact]
    public async Task MatchingValues_AreNotFlagged()
    {
        await CloseAsync(Request());

        await using var db = _database.CreateContext();
        Assert.DoesNotContain("FARKLI", (await db.AuditLogs.SingleAsync()).Detail);
    }

    [Fact]
    public async Task Revision_RelinksRecordsAddedAfterTheFirstClosing()
    {
        await CloseAsync(Request());
        await UnlockAsync();

        await using (var db = _database.CreateContext())
        {
            db.OperationTaskRecords.Add(Record("DUR-5", "Duruş", "HAT-02", 20, 12, 1, 5, 0)); // sonradan girilen arıza
            await db.SaveChangesAsync();
        }

        // Revizyonda kapanışın kendi kayıtları da öneride kalır (aksi halde ikinci kapanışta "kayıt yok" görünürdü).
        int closureId;
        await using (var db = _database.CreateContext())
            closureId = (await db.ShiftClosures.SingleAsync()).Id;
        Assert.Equal(50, (await SuggestAsync(closureId)).DowntimeMinutes);

        var result = await CloseAsync(Request(downtime: 50));
        Assert.True(result.Success, result.Message);
        Assert.True(result.IsRevision);

        var links = await LinksAsync();
        Assert.Equal(closureId, links["DUR-1"]);
        Assert.Equal(closureId, links["DUR-5"]);
    }

    [Fact]
    public async Task RecordOfLockedClosure_CannotBeChanged_UntilUnlocked()
    {
        await CloseAsync(Request());
        int recordId;
        await using (var db = _database.CreateContext())
            recordId = (await db.OperationTaskRecords.SingleAsync(r => r.Code == "DUR-1")).Id;

        async Task<OperationResult> EditAsync(int minutes)
        {
            await using var db = _database.CreateContext();
            return await new OperationRecordService(db, new AuditTrail(db)).UpdateAsync(recordId,
                new OperationRecordInput("DUR-1", "Duruş", "DUR-1 açıklama", "HAT-02", minutes, "Test", "Açık"), Actor);
        }

        var blocked = await EditAsync(90);
        Assert.False(blocked.Success);
        Assert.Contains("VRD-20261201-3", blocked.Message);

        // Değeri değiştirmeyen düzenleme (ör. yalnızca durum) serbest.
        var statusOnly = await EditAsync(30);
        Assert.True(statusOnly.Success, statusOnly.Message);

        await UnlockAsync();
        Assert.True((await EditAsync(90)).Success);

        await using var check = _database.CreateContext();
        Assert.Equal(90, (await check.OperationTaskRecords.SingleAsync(r => r.Code == "DUR-1")).ImpactMinutesOrQty);
    }

    [Fact]
    public async Task SameShift_ClosedEarlierUnderAnotherCode_IsRejected()
    {
        await using (var db = _database.CreateContext())
        {
            db.ShiftClosures.Add(new ShiftClosureRecord
            {
                ShiftCode = "ESKI-KOD", ShiftName = "3. Vardiya", LineCode = "HAT-02", ShiftDate = Day, ShiftNo = 3,
                ClosedAt = Night.EndUtc, ClosedBy = "Eski", PlannedUnits = 480, ProducedUnits = 400, IsLocked = true
            });
            await db.SaveChangesAsync();
        }

        var result = await CloseAsync(Request());

        Assert.False(result.Success);
        Assert.True(result.IsConflict);
        Assert.Contains("ESKI-KOD", result.Message);
    }

    [Fact]
    public async Task ShiftThatHasNotStarted_CannotBeClosed()
    {
        var result = await CloseAsync(Request(day: FactoryTime.Today.AddDays(2), shiftNo: 1));

        Assert.False(result.Success);
        Assert.Contains("henüz başlamadı", result.Message);
    }

    [Fact]
    public async Task DateWithoutShift_IsRejected()
    {
        var result = await CloseAsync(new CloseShiftRequest(null, null, "HAT-02", 480, 440, 5, 30, null, Day, null));

        Assert.False(result.Success);
        Assert.Contains("birlikte seçilmelidir", result.Message);
    }

    [Fact]
    public async Task DeletingAClosure_KeepsItsRecords_AndFreesThem()
    {
        await CloseAsync(Request());

        await using (var db = _database.CreateContext())
        {
            db.ShiftClosures.Remove(await db.ShiftClosures.SingleAsync());
            await db.SaveChangesAsync();
        }

        var links = await LinksAsync();
        Assert.Equal(6, links.Count);           // kayıtlar silinmedi
        Assert.Null(links["DUR-1"]);            // bağ boşaldı, yeni kapanışta yeniden önerilir
        Assert.Equal(2, (await SuggestAsync()).Records.Count);
    }

    // ------------------------------------------------------------------
    // Kilit açma gerekçesi ve revizyon izi
    // ------------------------------------------------------------------

    private async Task<ShiftClosureResult> SetLockAsync(bool locked, string? reason)
    {
        await using var db = _database.CreateContext();
        var id = (await db.ShiftClosures.SingleAsync()).Id;
        return await new ShiftClosureService(db, new AuditTrail(db)).SetLockAsync(id, locked, reason, Actor);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("düzeltme")] // tek kelime: neden belli değil
    public async Task Unlock_WithoutAProperReason_IsRejected_AndStaysLocked(string? reason)
    {
        await CloseAsync(Request());

        var result = await SetLockAsync(false, reason);

        Assert.False(result.Success);
        Assert.Contains("gerekçe", result.Message);
        await using var db = _database.CreateContext();
        Assert.True((await db.ShiftClosures.SingleAsync()).IsLocked);
    }

    [Fact]
    public async Task Unlock_WithReason_IsAudited_WithWhoAndWhy()
    {
        await CloseAsync(Request());

        var result = await SetLockAsync(false, "Fire adedi yanlış girilmiş, kalite raporuyla düzeltilecek");

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        var audit = await db.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("Vardiya Kilidi Açıldı", audit.Action);
        Assert.Equal(Actor.DisplayName, audit.UserName);
        Assert.Contains("Gerekçe: Fire adedi yanlış girilmiş", audit.Detail);
    }

    [Fact]
    public async Task Revision_AuditKeepsPreviousAndNewValues()
    {
        await CloseAsync(Request(downtime: 30, scrap: 5));
        await SetLockAsync(false, "Fire adedi yanlış girilmiş, kalite raporuyla düzeltilecek");

        var result = await CloseAsync(Request(downtime: 30, scrap: 9));

        Assert.True(result.IsRevision);
        await using var db = _database.CreateContext();
        var audit = await db.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("Vardiya Revize Edilip Yeniden Kilitlendi", audit.Action);
        Assert.Contains("Fire: 9", audit.Detail);
        Assert.Contains("Önceki: OEE", audit.Detail);
        Assert.Contains("Fire 5", audit.Detail);
    }

    [Fact]
    public async Task Relocking_NeedsNoReason()
    {
        await CloseAsync(Request());
        await SetLockAsync(false, "Fire adedi yanlış girilmiş, kalite raporuyla düzeltilecek");

        Assert.True((await SetLockAsync(true, null)).Success);
    }

    // ------------------------------------------------------------------
    // Toplu kilit (SetLocksAsync)
    // ------------------------------------------------------------------

    private async Task<ShiftClosureResult> BulkAsync(string mode, string? reason, string? line = null)
    {
        await using var db = _database.CreateContext();
        return await new ShiftClosureService(db, new AuditTrail(db)).SetLocksAsync(mode, null, line, reason, Actor);
    }

    [Fact]
    public async Task BulkUnlock_NeedsAReason_LikeASingleUnlock()
    {
        await CloseAsync(Request());

        var rejected = await BulkAsync("unlock", null, "HAT-02");
        Assert.False(rejected.Success);
        Assert.Contains("gerekçe", rejected.Message);

        var done = await BulkAsync("unlock", "Hat ölçüm cihazı arızalıydı, tüm vardiya yeniden girilecek", "HAT-02");
        Assert.True(done.Success, done.Message);

        await using var db = _database.CreateContext();
        Assert.False((await db.ShiftClosures.SingleAsync()).IsLocked);
        var audit = await db.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("Toplu Kilit Açma", audit.Action);
        Assert.Contains("Kapsam: HAT-02 hattı", audit.Detail);
        Assert.Contains("Gerekçe: Hat ölçüm cihazı arızalıydı", audit.Detail);
    }

    [Theory]
    [InlineData("hepsini-sil")]
    [InlineData("")]
    public async Task BulkLock_UnknownMode_IsRejected_NotTreatedAsUnlock(string mode)
    {
        await CloseAsync(Request());

        Assert.False((await BulkAsync(mode, "Yeterince uzun bir gerekçe metni")).Success);
        await using var db = _database.CreateContext();
        Assert.True((await db.ShiftClosures.SingleAsync()).IsLocked);
    }
}
