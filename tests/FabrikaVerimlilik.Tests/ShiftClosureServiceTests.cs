using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Vardiya kapanış iş kuralları. Bu testler daha önce tarayıcıda elle yapılan kontrollerin
/// otomatik hâlidir: artık her değişiklikten sonra saniyeler içinde tekrar çalıştırılabilir.
/// </summary>
public class ShiftClosureServiceTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");

    private static readonly string[] Lines = { "HAT-01", "HAT-02", "HAT-03" };

    private readonly TestDatabase _database = new();

    public ShiftClosureServiceTests()
    {
        // Hatların tek kaynağı ProductionLines tablosu; testler de oradan okur.
        using var db = _database.CreateContext();
        foreach (var code in Lines)
            db.ProductionLines.Add(new ProductionLine { Code = code, Name = code, IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private static CloseShiftRequest Request(
        string code = "VRD-TEST-01", string line = "HAT-02",
        int planned = 480, int produced = 440, int scrap = 6, int downtime = 20) =>
        new(code, "1. Vardiya", line, planned, produced, scrap, downtime, Notes: null);

    private async Task<ShiftClosureResult> CloseAsync(CloseShiftRequest request)
    {
        await using var db = _database.CreateContext();
        var service = new ShiftClosureService(db, new AuditTrail(db));
        // Form gibi: varsa kaydın güncel sürümünü okuyup isteğe koyar.
        var revision = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.ShiftCode == request.ShiftCode && c.LineCode == request.LineCode)
            .Select(c => (int?)c.Revision).FirstOrDefaultAsync();
        return await service.CloseShiftAsync(request with { Revision = revision }, Actor);
    }

    // ------------------------------------------------------------------
    // OEE formülü (saf fonksiyon, veritabanı gerekmez)
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(20, 480, 440, 6, 90.4)]   // 434 sağlam / 480 teorik adet
    [InlineData(20, 480, 300, 6, 61.3)]   // 294 sağlam / 480 teorik adet
    [InlineData(0, 480, 480, 0, 100.0)]   // kusursuz vardiya
    [InlineData(480, 480, 0, 0, 0.0)]     // tüm vardiya duruşta
    public void CalculateOee_ReturnsExpectedScore(int downtime, int planned, int produced, int scrap, double expectedOee)
    {
        var result = ShiftClosureService.CalculateOee(downtime, planned, produced, scrap);

        Assert.Equal(expectedOee, result.Oee, precision: 1);
    }

    // ------------------------------------------------------------------
    // Form doğrulama
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("HAT-09", 480, 440, 6, 20, "Geçersiz hat kodu")]
    [InlineData("HAT-01", 0, 440, 6, 20, "Planlanan üretim adedi")]
    [InlineData("HAT-01", 480, 100, 150, 20, "Fire adedi (150) üretilen adetten (100) büyük olamaz")]
    [InlineData("HAT-01", 480, 440, 6, 500, "Duruş süresi")]
    [InlineData("HAT-01", 480, -1, 0, 20, "Üretilen adet negatif")]
    public void Validate_RejectsInvalidInput(string line, int planned, int produced, int scrap, int downtime, string expectedMessagePart)
    {
        var error = ShiftClosureService.Validate(Request(line: line, planned: planned, produced: produced, scrap: scrap, downtime: downtime), line, Lines);

        Assert.NotNull(error);
        Assert.Contains(expectedMessagePart, error);
    }

    [Fact]
    public void Validate_AcceptsValidInput()
    {
        Assert.Null(ShiftClosureService.Validate(Request(), "HAT-02", Lines));
    }

    [Fact]
    public async Task Close_RejectsDeactivatedLine()
    {
        await using (var db = _database.CreateContext())
        {
            (await db.ProductionLines.SingleAsync(l => l.Code == "HAT-02")).IsActive = false;
            await db.SaveChangesAsync();
        }

        var result = await CloseAsync(Request(line: "HAT-02"));

        Assert.False(result.Success);
        Assert.Contains("pasif", result.Message);
    }

    [Fact]
    public async Task Close_AcceptsLineAddedByAdmin()
    {
        await using (var db = _database.CreateContext())
        {
            db.ProductionLines.Add(new ProductionLine { Code = "PAK-01", Name = "Paketleme", IsActive = true });
            await db.SaveChangesAsync();
        }

        var result = await CloseAsync(Request(line: "pak-01"));

        Assert.True(result.Success, result.Message);
    }

    // ------------------------------------------------------------------
    // Kapanış kuralları (gerçek SQLite veritabanıyla)
    // ------------------------------------------------------------------

    [Fact]
    public async Task NewClosure_IsSavedLockedAndAudited()
    {
        var result = await CloseAsync(Request());

        Assert.True(result.Success, result.Message);
        Assert.Contains("kapatıldı ve kilitlendi", result.Message);

        await using var db = _database.CreateContext();
        var closure = await db.ShiftClosures.SingleAsync();
        Assert.Equal("VRD-TEST-01", closure.ShiftCode);
        Assert.Equal("HAT-02", closure.LineCode);
        Assert.True(closure.IsLocked);
        Assert.Equal(90.4, closure.OeeScore, precision: 1);
        Assert.Equal(Actor.DisplayName, closure.ClosedBy);

        var audit = await db.AuditLogs.SingleAsync();
        Assert.Equal("Vardiya Kilitlendi", audit.Action);
        Assert.Equal(Actor.DisplayName, audit.UserName);
    }

    [Fact]
    public async Task SameShiftTwice_WhileLocked_IsRejectedAndDataIsUnchanged()
    {
        await CloseAsync(Request(produced: 440));

        var second = await CloseAsync(Request(produced: 300));

        Assert.False(second.Success);
        Assert.Contains("zaten kapatılmış ve kilitli", second.Message);

        await using var db = _database.CreateContext();
        var closure = await db.ShiftClosures.SingleAsync(); // hâlâ TEK kayıt
        Assert.Equal(440, closure.ProducedUnits);           // ilk değerler korunmuş
    }

    [Fact]
    public async Task SameShift_AfterUnlock_IsRevisedInsteadOfDuplicated()
    {
        await CloseAsync(Request(produced: 440));

        await using (var db = _database.CreateContext())
        {
            var closure = await db.ShiftClosures.SingleAsync();
            closure.IsLocked = false; // kullanıcının "Kilidi Aç" butonuna basması
            await db.SaveChangesAsync();
        }

        var revision = await CloseAsync(Request(produced: 300));

        Assert.True(revision.Success, revision.Message);
        Assert.Contains("revize edildi", revision.Message);

        await using var check = _database.CreateContext();
        var revised = await check.ShiftClosures.SingleAsync();
        Assert.Equal(300, revised.ProducedUnits);
        Assert.True(revised.IsLocked);
        Assert.Equal(61.3, revised.OeeScore, precision: 1);
        Assert.Contains(await check.AuditLogs.Select(a => a.Action).ToListAsync(),
            action => action == "Vardiya Revize Edilip Yeniden Kilitlendi");
    }

    [Fact]
    public async Task SameShiftCode_OnDifferentLines_AreSeparateClosures()
    {
        Assert.True((await CloseAsync(Request(line: "HAT-01"))).Success);
        Assert.True((await CloseAsync(Request(line: "HAT-02"))).Success);

        await using var db = _database.CreateContext();
        Assert.Equal(2, await db.ShiftClosures.CountAsync());
    }

    [Fact]
    public async Task LineCode_IsNormalizedToUpperCase()
    {
        await CloseAsync(Request(line: " hat-03 "));

        await using var db = _database.CreateContext();
        Assert.Equal("HAT-03", (await db.ShiftClosures.SingleAsync()).LineCode);
    }

    [Fact]
    public async Task ZeroDowntimeAndScrap_AreStoredAsEntered_NotFilledFromTasks()
    {
        await using (var db = _database.CreateContext())
        {
            db.OperationTaskRecords.AddRange(
                new OperationTaskRecord { Code = "DUR-A", Category = "Duruş", Title = "Rulman", LineCode = "HAT-02", ImpactMinutesOrQty = 30 },
                new OperationTaskRecord { Code = "DUR-B", Category = "Duruş", Title = "Sensör", LineCode = "HAT-02", ImpactMinutesOrQty = 15 },
                new OperationTaskRecord { Code = "FIR-A", Category = "Fire", Title = "Ölçü", LineCode = "HAT-02", ImpactMinutesOrQty = 7 },
                new OperationTaskRecord { Code = "DUR-C", Category = "Duruş", Title = "Başka hat", LineCode = "HAT-01", ImpactMinutesOrQty = 99 });
            await db.SaveChangesAsync();
        }

        // Eski sürüm 0'ı "girilmedi" sayıp hattın TÜM ZAMANLARDAKİ görevlerinden duruş / fire uyduruyordu.
        await CloseAsync(Request(downtime: 0, scrap: 0, produced: 480));

        await using var check = _database.CreateContext();
        var closure = await check.ShiftClosures.SingleAsync();
        Assert.Equal(0, closure.DowntimeMinutes);
        Assert.Equal(0, closure.ScrapUnits);
        Assert.Equal(480, closure.ProducedUnits);
        Assert.Equal(100.0, closure.OeeScore, precision: 1);
    }

    [Fact]
    public async Task Revision_KeepsOriginalClosingDate()
    {
        await CloseAsync(Request());
        var lastMonth = new DateTime(2026, 11, 3, 16, 5, 0);

        await using (var db = _database.CreateContext())
        {
            var closure = await db.ShiftClosures.SingleAsync();
            closure.ClosedAt = lastMonth;   // geçen ayın vardiyası
            closure.IsLocked = false;       // düzeltme için kilit açıldı
            await db.SaveChangesAsync();
        }

        await CloseAsync(Request(produced: 300));

        await using var check = _database.CreateContext();
        // Düzeltilen vardiya raporlarda bugüne kaymaz, kendi gününde kalır.
        Assert.Equal(lastMonth, (await check.ShiftClosures.SingleAsync()).ClosedAt);
    }

    [Fact]
    public void Validate_RejectsScrap_WhenNothingProduced()
    {
        var error = ShiftClosureService.Validate(Request(produced: 0, scrap: 5), "HAT-02", Lines);

        Assert.Contains("büyük olamaz", error);
    }

    [Fact]
    public async Task PlannedUnits_ComeFromLineTarget_NotFromTheForm()
    {
        // Plan adedini düşük girmek performansı %100'e sabitleyip OEE'yi şişiriyordu.
        await using (var db = _database.CreateContext())
        {
            (await db.ProductionLines.SingleAsync(l => l.Code == "HAT-02")).TargetUnitsPerHour = 60; // 480 adet / vardiya
            await db.SaveChangesAsync();
        }

        await CloseAsync(Request(planned: 440, produced: 440, scrap: 6, downtime: 20));

        await using var check = _database.CreateContext();
        var closure = await check.ShiftClosures.SingleAsync();
        Assert.Equal(480, closure.PlannedUnits);
        Assert.Equal(90.4, closure.OeeScore, precision: 1); // 440 girilseydi %94,4 olurdu
    }

    [Fact]
    public async Task InvalidRequest_SavesNothing()
    {
        var result = await CloseAsync(Request(line: "HAT-99"));

        Assert.False(result.Success);
        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.ShiftClosures.CountAsync());
        Assert.Equal(0, await db.AuditLogs.CountAsync());
    }
}
