using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>Görev / duruş / fire kayıtları: ekleme, düzenleme, durum, dönem filtresi ve CSV.</summary>
public class OperationRecordServiceTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly IReadOnlyList<string> Loss = OperationRecordService.LossCategories;

    private readonly TestDatabase _database = new();

    public OperationRecordServiceTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.AddRange(
            new ProductionLine { Code = "HAT-01", Name = "Hat 1", IsActive = true },
            new ProductionLine { Code = "HAT-09", Name = "Kapalı hat", IsActive = false });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private static OperationRecordInput Input(string code = "DUR-10", string? category = "Duruş", string title = "Rulman arızası",
        string line = "HAT-01", int impact = 30, string? owner = "Zeynep Koç", string? status = null) =>
        new(code, category, title, line, impact, owner, status);

    private async Task<OperationResult> AddAsync(OperationRecordInput input, IReadOnlyCollection<string>? categories = null)
    {
        await using var db = _database.CreateContext();
        return await new OperationRecordService(db, new AuditTrail(db)).AddAsync(input, categories ?? Loss, Actor);
    }

    private async Task<T> RunAsync<T>(Func<OperationRecordService, Task<T>> action)
    {
        await using var db = _database.CreateContext();
        return await action(new OperationRecordService(db, new AuditTrail(db)));
    }

    [Fact]
    public void Query_ShiftFilter_TranslatesForPostgres()
    {
        using var db = new PostgresAppDbContext(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql("Host=localhost").Options);

        // Sunucuya bağlanmadan sorgu SQL'e çevrilir; çevrilemeyen bir ifade burada hata verir.
        var sql = new OperationRecordService(db, new AuditTrail(db)).Query(new OperationRecordFilter(Loss, Shift: 2)).ToQueryString();

        Assert.Contains("date_part", sql);
    }

    [Theory]
    [InlineData(1, "DUR-V1")]
    [InlineData(2, "DUR-V2")]
    [InlineData(3, "DUR-V3")]
    public async Task Query_FiltersByShift_InFactoryTime(int shift, string expected)
    {
        await using (var seed = _database.CreateContext())
        {
            foreach (var (code, hour) in new[] { ("DUR-V1", 8), ("DUR-V2", 23), ("DUR-V3", 0) })
            {
                seed.OperationTaskRecords.Add(new OperationTaskRecord
                {
                    Code = code, Category = "Duruş", Title = "Rulman", LineCode = "HAT-01", Status = "Açık", Owner = "A",
                    CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 12, 10, hour, 30, 0))
                });
            }
            await seed.SaveChangesAsync();
        }

        var list = await RunAsync(s => s.QueryAsync(new OperationRecordFilter(Loss, Shift: shift)));

        Assert.Equal(expected, Assert.Single(list).Code);
    }

    [Fact]
    public async Task Add_SavesRecordWithTimestamp_AndAudits()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        var result = await AddAsync(Input(code: "dur-10"));

        Assert.True(result.Success, result.Message);
        await using var db = _database.CreateContext();
        var record = await db.OperationTaskRecords.SingleAsync();
        Assert.Equal("DUR-10", record.Code);
        Assert.Equal("Açık", record.Status);
        Assert.True(record.CreatedAt >= before); // UTC saklanır
        Assert.Equal(DateTimeKind.Utc, record.CreatedAt.Kind);
        Assert.Contains("DUR-10", (await db.AuditLogs.SingleAsync()).Detail);
    }

    [Theory]
    [InlineData("D1", "Duruş", "Rulman arızası", "HAT-01", 30, "3 ile 24 karakter")]
    [InlineData("DUR-11", "Kalite", "Rulman arızası", "HAT-01", 30, "Tür yalnızca")]
    [InlineData("DUR-11", "Duruş", "Kı", "HAT-01", 30, "Açıklama en az 4")]
    [InlineData("DUR-11", "Duruş", "Rulman arızası", "HAT-09", 30, "pasif")]
    [InlineData("DUR-11", "Duruş", "Rulman arızası", "HAT-01", 0, "Etki değeri")]
    [InlineData("DUR-11", "Duruş", "Rulman arızası", "HAT-01", 481, "480 dakikayı aşamaz")]
    public async Task Add_RejectsInvalidInput(string code, string category, string title, string line, int impact, string expected)
    {
        var result = await AddAsync(Input(code, category, title, line, impact));

        Assert.False(result.Success);
        Assert.Contains(expected, result.Message);
        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.OperationTaskRecords.CountAsync());
    }

    [Fact]
    public async Task Scrap_MayExceedShiftMinutes_BecauseItIsAQuantity()
    {
        Assert.True((await AddAsync(Input(code: "FIR-10", category: "Fire", impact: 900))).Success);
    }

    [Fact]
    public async Task DuplicateCode_IsRejected_CaseInsensitive()
    {
        await AddAsync(Input(code: "DUR-20"));

        var second = await AddAsync(Input(code: "dur-20"));

        Assert.False(second.Success);
        Assert.Contains("zaten mevcut", second.Message);
    }

    [Fact]
    public async Task TaskForm_CannotCreateDowntime()
    {
        // Görev formu yalnızca "Görev" türü açabilir; tür alanı elle değiştirilse bile.
        var result = await AddAsync(Input(code: "GRV-01", category: "Duruş"), categories: new[] { OperationRecordService.CategoryTask });

        Assert.False(result.Success);
    }

    [Fact]
    public async Task EmptyOwner_DefaultsToCurrentUser()
    {
        await AddAsync(Input(code: "DUR-30", owner: " "));

        await using var db = _database.CreateContext();
        Assert.Equal(Actor.DisplayName, (await db.OperationTaskRecords.SingleAsync()).Owner);
    }

    [Fact]
    public async Task Update_RejectsUnknownStatus_AndKeepsRecord()
    {
        var id = (await AddAsync(Input(code: "DUR-40"))).RecordId!.Value;

        var result = await RunAsync(s => s.UpdateAsync(id, Input(code: "DUR-40", status: "Bitti"), Actor));

        Assert.False(result.Success);
        await using var db = _database.CreateContext();
        Assert.Equal("Açık", (await db.OperationTaskRecords.SingleAsync()).Status);
    }

    [Fact]
    public async Task Update_AcceptsValidChange_AndKeepsCreationTime()
    {
        var id = (await AddAsync(Input(code: "DUR-50"))).RecordId!.Value;
        DateTime created;
        await using (var db = _database.CreateContext())
            created = (await db.OperationTaskRecords.SingleAsync()).CreatedAt;

        var result = await RunAsync(s => s.UpdateAsync(id, Input(code: "DUR-50", impact: 45, status: "İnceleniyor"), Actor));

        Assert.True(result.Success, result.Message);
        await using var check = _database.CreateContext();
        var record = await check.OperationTaskRecords.SingleAsync();
        Assert.Equal(45, record.ImpactMinutesOrQty);
        Assert.Equal("İnceleniyor", record.Status);
        Assert.Equal(created, record.CreatedAt);
    }

    [Fact]
    public async Task ToggleStatus_SwitchesBetweenOpenAndClosed()
    {
        var id = (await AddAsync(Input(code: "DUR-60"))).RecordId!.Value;

        Assert.Contains("Kapandı", (await RunAsync(s => s.ToggleStatusAsync(id, Actor))).Message);
        Assert.Contains("Açık", (await RunAsync(s => s.ToggleStatusAsync(id, Actor))).Message);
    }

    [Fact]
    public async Task Query_FiltersByDateRange_IncludingWholeEndDay()
    {
        await using (var db = _database.CreateContext())
        {
            db.OperationTaskRecords.AddRange(
                // 7 Aralık 23:50 fabrika saati = 20:50 UTC: 7 Aralık'a aittir.
                new OperationTaskRecord { Code = "DUR-A", Category = "Duruş", Title = "Gece", LineCode = "HAT-01", ImpactMinutesOrQty = 5, CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 12, 7, 23, 50, 0)) },
                // 7 Aralık 22:30 UTC = 8 Aralık 01:30 fabrika saati: aralık dışı (UTC günüyle bakılsaydı yanlışlıkla dahil olurdu).
                new OperationTaskRecord { Code = "DUR-C", Category = "Duruş", Title = "Ertesi gece", LineCode = "HAT-01", ImpactMinutesOrQty = 5, CreatedAt = new DateTime(2026, 12, 7, 22, 30, 0, DateTimeKind.Utc) },
                new OperationTaskRecord { Code = "DUR-B", Category = "Duruş", Title = "Önceki ay", LineCode = "HAT-01", ImpactMinutesOrQty = 5, CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 11, 20, 10, 0, 0)) },
                new OperationTaskRecord { Code = "GRV-A", Category = "Görev", Title = "Görev", LineCode = "HAT-01", ImpactMinutesOrQty = 5, CreatedAt = FactoryTime.ToUtc(new DateTime(2026, 12, 7, 9, 0, 0)) });
            await db.SaveChangesAsync();
        }

        var list = await RunAsync(s => s.QueryAsync(new OperationRecordFilter(Loss, From: new DateOnly(2026, 12, 1), To: new DateOnly(2026, 12, 7))));

        Assert.Equal(new[] { "DUR-A" }, list.Select(r => r.Code)); // görev türü ve aralık dışı kayıt gelmez
    }

    [Fact]
    public void Csv_HasDateColumn_AndEscapesFormulas()
    {
        var csv = OperationRecordService.ToCsv(new[]
        {
            new OperationTaskRecord { Code = "DUR-1", Category = "Duruş", Title = "=HYPERLINK(\"x\")", LineCode = "HAT-01", ImpactMinutesOrQty = 10, Owner = "A", Status = "Açık", OccurredAt = new DateTime(2026, 12, 8, 6, 5, 0, DateTimeKind.Utc) }
        });

        Assert.StartsWith("Tarih (fabrika saati);Kod;", csv);
        Assert.Contains("2026-12-08 09:05;\"DUR-1\"", csv); // 06:05 UTC = 09:05 fabrika saati; metin hücreleri tırnak içinde
        Assert.Contains("\"'=HYPERLINK", csv);
    }

    [Theory]
    [InlineData("izin", "İZİN", true)]
    [InlineData(" Açık ", "açık", true)]
    [InlineData("Tümü", null, true)]
    public void ListFilter_ComparesWithTurkishRules(string filter, string? value, bool expected)
    {
        var items = new[] { value ?? "herhangi" };

        Assert.Equal(expected, items.AsQueryable().WhereEquals(filter, x => x).Any());
    }
}
