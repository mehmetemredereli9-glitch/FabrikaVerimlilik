using System.Diagnostics;
using System.Security.Claims;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FabrikaVerimlilik.Tests;

/// <summary>Saklanan arama anahtarları: sonuç eski tr_norm aramasıyla aynı, sorgu indeksi kullanır.</summary>
public class SearchKeyTests : IDisposable
{
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private static OperationTaskRecord Record(string code, string title, string owner, string category, string status) =>
        new() { Code = code, Title = title, Owner = owner, Category = category, Status = status, LineCode = "HAT-01" };

    private void SeedTurkish()
    {
        using var db = _database.CreateContext();
        db.OperationTaskRecords.AddRange(
            Record("DUR-1", "İBRAHİM ışık arızası", "Ayşe Yılmaz", "Duruş", "Açık"),
            Record("DUR-2", "Şaft ĞÜRÜLTÜSÜ", "IŞIL Kaya", " duruş ", "KAPANDI"),
            Record("FIR-3", "Yüzey çiziği", "Mehmet İnce", "Fire", "İnceleniyor"),
            Record("GRV-4", "  izin dönüşü eğitim  ", "Ali", "Görev", "Açık"));
        db.ShiftClosures.AddRange(
            new ShiftClosureRecord { ShiftCode = "V-1", ShiftName = "Gündüz", LineCode = "hat-02", ClosedBy = "Zeynep KOÇ", Notes = "Işık sorunu", ShiftDate = new DateOnly(2026, 1, 1), ShiftNo = 1 },
            new ShiftClosureRecord { ShiftCode = "V-2", ShiftName = "Gece", LineCode = "HAT-02", ClosedBy = "İsmail", Notes = "", ShiftDate = new DateOnly(2026, 1, 2), ShiftNo = 3 });
        db.SaveChanges();
    }

    [Theory]
    [InlineData("İBRAHİM")] [InlineData("ibrahim")] [InlineData("IŞIK")] [InlineData("ışık")] [InlineData("ISIK")]
    [InlineData("şaft")] [InlineData("ğürültü")] [InlineData("  İZİN  ")] [InlineData("ince")] [InlineData("hat-01")]
    [InlineData("koç")] [InlineData("ismail")] [InlineData("yok-böyle")]
    public void Arama_EskiTrNormAramasiylaAyniSonucuVerir(string term)
    {
        SeedTurkish();
        using var db = _database.CreateContext();

        Assert.Equal(
            db.OperationTaskRecords.Search(term, r => r.Code, r => r.Title, r => r.Owner, r => r.LineCode).Select(r => r.Id).OrderBy(i => i).ToList(),
            db.OperationTaskRecords.SearchByKey(term, r => r.SearchKey).Select(r => r.Id).OrderBy(i => i).ToList());
        Assert.Equal(
            db.ShiftClosures.Search(term, x => x.ShiftCode, x => x.ShiftName, x => x.ClosedBy, x => x.Notes).Select(r => r.Id).OrderBy(i => i).ToList(),
            db.ShiftClosures.SearchByKey(term, x => x.SearchKey).Select(r => r.Id).OrderBy(i => i).ToList());
    }

    [Theory]
    [InlineData("DURUŞ")] [InlineData("duruş")] [InlineData("Fire")] [InlineData("Tümü")] [InlineData("görev")]
    public void EsitlikFiltresi_EskiFiltreyleAyni(string category)
    {
        SeedTurkish();
        using var db = _database.CreateContext();

        Assert.Equal(
            db.OperationTaskRecords.WhereEquals(category, r => r.Category).Select(r => r.Id).OrderBy(i => i).ToList(),
            db.OperationTaskRecords.WhereKey(category, r => r.CategoryKey).Select(r => r.Id).OrderBy(i => i).ToList());
        Assert.Equal(2, db.ShiftClosures.WhereKey("HAT-02", x => x.LineKey).Count());
        Assert.Single(db.OperationTaskRecords.WhereKey("kapandı", r => r.StatusKey));
    }

    [Fact]
    public void Guncelleme_AnahtariYenilerVeSorguFonksiyonCagirmaz()
    {
        SeedTurkish();
        using (var db = _database.CreateContext())
        {
            var record = db.OperationTaskRecords.Single(r => r.Code == "FIR-3");
            record.Title = "ÇAPAK";
            record.Status = "KAPANDI";
            db.SaveChanges();
        }

        using var check = _database.CreateContext();
        var query = check.OperationTaskRecords.SearchByKey("çapak", r => r.SearchKey).WhereKey("Kapandı", r => r.StatusKey);
        Assert.Equal("FIR-3", Assert.Single(query.ToList()).Code);
        Assert.DoesNotContain("tr_norm", query.ToQueryString());
    }

    [Fact]
    public void KategoriFiltresi_IndeksKullanir_OrtadaGecenAramaTarar()
    {
        SeedTurkish();
        using var db = _database.CreateContext();

        var list = Plan(db.OperationTaskRecords.WhereKey("Duruş", r => r.CategoryKey).OrderByDescending(r => r.OccurredAt));
        Assert.Contains("USING INDEX IX_OperationTaskRecords_CategoryKey_OccurredAt", list);
        Assert.Contains("USING INDEX IX_ShiftClosures_LineKey_ShiftDate", Plan(db.ShiftClosures.WhereKey("hat-02", x => x.LineKey)));
        // %x% araması: B-tree indeks kullanılamaz, tablo taranır (docs/PERFORMANS.md "Büyük veri").
        Assert.StartsWith("SCAN", Plan(db.OperationTaskRecords.SearchByKey("ışık", r => r.SearchKey)));
    }

    [Fact]
    public async Task Migration_MevcutKayitlarinAnahtariniDoldurur()
    {
        using var database = new TestDatabase(createSchema: false);
        await using var db = database.CreateContext();
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261212192653_Mfa");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO OperationTaskRecords (Code, Category, Title, LineCode, ImpactMinutesOrQty, Owner, Status, CreatedAt)
            VALUES ('DUR-9', ' DURUŞ ', 'IŞIK Arızası', 'HAT-01', 5, 'İsmail', 'Açık', '2026-01-01 08:00:00');
            INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail, ChainHash)
            VALUES ('2026-01-01 08:00:00', 'İsmail', 'r', 'm', 'a', 'd', '');
            """);

        await migrator.MigrateAsync();

        var record = await db.OperationTaskRecords.AsNoTracking().SingleAsync();
        Assert.Equal(ListFilter.Key("DUR-9", "IŞIK Arızası", "İsmail", "HAT-01"), record.SearchKey);
        Assert.Equal("duruş", record.CategoryKey);
        Assert.Equal("açık", record.StatusKey);
        Assert.Equal("ismail", (await db.AuditLogs.AsNoTracking().SingleAsync()).UserKey);
    }

    /// <summary>EF'in ürettiği komutun (parametreleriyle) SQLite sorgu planı.</summary>
    private static string Plan<T>(IQueryable<T> query)
    {
        using var command = query.CreateDbCommand();
        command.Connection!.Open();
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(3));
        return string.Join("\n", lines);
    }

    [Fact]
    public async Task Dashboard_IkiYillikVeriyle_IkiSaniyeninAltinda()
    {
        // 3 hat × 3 vardiya × 730 gün kapanış ve ~22 bin duruş / fire kaydı (denetim izi panoyu etkilemez, yazılmaz).
        var rnd = new Random(7);
        var today = DateOnly.FromDateTime(FactoryTime.Now);
        using (var db = _database.CreateContext())
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var d = 730; d >= 1; d--)
            {
                var day = today.AddDays(-d);
                foreach (var line in new[] { "HAT-01", "HAT-02", "HAT-03" })
                    foreach (var no in ShiftCalendar.ShiftNumbers)
                        db.ShiftClosures.Add(new ShiftClosureRecord
                        {
                            ShiftCode = $"{day:yyyyMMdd}-{no}", ShiftName = "Vardiya", LineCode = line, ShiftDate = day, ShiftNo = no,
                            ClosedAt = FactoryTime.DayStartUtc(day).AddHours(8 * no), ClosedBy = "Zeynep Koç", PlannedUnits = 480,
                            ProducedUnits = 430, ScrapUnits = 5, DowntimeMinutes = rnd.Next(0, 60), IsLocked = true
                        });
                for (var e = 0; e < 30; e++)
                {
                    var record = Record($"DUR-{d}-{e}", "Rulman arızası", "Ali", e % 3 == 0 ? "Fire" : "Duruş", d > 5 ? "Kapandı" : "Açık");
                    record.CreatedAt = FactoryTime.DayStartUtc(day).AddMinutes(e * 40);
                    db.OperationTaskRecords.Add(record);
                }
            }
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync();
        }

        using var read = _database.CreateContext();
        var admin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, AppRoles.Admin)], "test"));
        await new DashboardService(read).BuildAsync(admin, 30); // ısınma (model, bağlantı)
        var watch = Stopwatch.StartNew();
        var model = await new DashboardService(read).BuildAsync(admin, 30);
        watch.Stop();

        Assert.NotNull(model);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"dashboard {watch.ElapsedMilliseconds} ms");
    }
}
