using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>Vardiya kapanışlarından üretilen OEE raporu: filtreler, toplamlar ve CSV.</summary>
public class ShiftReportServiceTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    /// <param name="closedAt">Fabrika saati; vardiya bu anı içeren vardiya sayılır, kayda UTC yazılır.</param>
    private static ShiftClosureRecord Closure(string line, DateTime closedAt, int planned, int produced, int scrap, int downtime,
        string shift = "1. Vardiya", string code = "VRD")
    {
        var window = ShiftCalendar.Containing(FactoryTime.ToUtc(closedAt));
        return new()
        {
            ShiftCode = $"{code}-{line}-{closedAt:MMddHHmm}", ShiftName = shift, LineCode = line, ClosedAt = FactoryTime.ToUtc(closedAt),
            ShiftDate = window.Date, ShiftNo = window.ShiftNo,
            ClosedBy = "Test", PlannedUnits = planned, ProducedUnits = produced, ScrapUnits = scrap, DowntimeMinutes = downtime, IsLocked = true
        };
    }

    private async Task SeedAsync(params ShiftClosureRecord[] closures)
    {
        await using var db = _database.CreateContext();
        db.ShiftClosures.AddRange(closures);
        await db.SaveChangesAsync();
    }

    private async Task<ShiftReport> BuildAsync(DateOnly? from = null, DateOnly? to = null, string? line = null, string? shift = null)
    {
        await using var db = _database.CreateContext();
        return await new ShiftReportService(db).BuildAsync(ShiftReportFilter.Create(from, to, line, shift, Today));
    }

    [Fact]
    public void Filter_DefaultsToLast30Days()
    {
        var f = ShiftReportFilter.Create(null, null, null, null, Today);

        Assert.Equal(Today, f.To);
        Assert.Equal(Today.AddDays(-29), f.From);
        Assert.Null(f.LineCode);
    }

    [Fact]
    public void Filter_SwapsReversedDates_AndCapsRangeToOneYear()
    {
        var swapped = ShiftReportFilter.Create(Today, Today.AddDays(-5), null, null, Today);
        Assert.Equal(Today.AddDays(-5), swapped.From);
        Assert.Equal(Today, swapped.To);

        var capped = ShiftReportFilter.Create(Today.AddYears(-5), Today, null, null, Today);
        Assert.Equal(ShiftReportFilter.MaxRangeDays - 1, capped.To.DayNumber - capped.From.DayNumber);
    }

    [Fact]
    public void Filter_TreatsTumuAsNoFilter_AndNormalizesLine()
    {
        var f = ShiftReportFilter.Create(null, null, " hat-02 ", "Tümü", Today);

        Assert.Equal("HAT-02", f.LineCode);
        Assert.Null(f.ShiftName);
    }

    [Fact]
    public async Task DateRange_IncludesWholeEndDay_AndExcludesOutside()
    {
        await SeedAsync(
            Closure("HAT-01", new DateTime(2026, 12, 8, 23, 30, 0), 480, 440, 6, 20),  // bitiş günü, gece: dahil
            Closure("HAT-01", new DateTime(2026, 12, 1, 0, 0, 0), 480, 440, 6, 20),    // başlangıç günü: dahil
            Closure("HAT-01", new DateTime(2026, 11, 30, 23, 59, 0), 480, 440, 6, 20)); // aralık dışı

        var report = await BuildAsync(new DateOnly(2026, 12, 1), Today);

        Assert.Equal(2, report.Closures.Count);
    }

    [Fact]
    public async Task EveningShift_ClosedAfterMidnight_CountsInItsOwnDay()
    {
        // 7 Aralık 2. vardiyası (16-24) 8 Aralık 00:20'de kapatıldı: rapor 7 Aralık'ta göstermeli.
        var closure = Closure("HAT-01", new DateTime(2026, 12, 8, 0, 20, 0), 480, 440, 6, 20, "2. Vardiya");
        closure.ShiftDate = new DateOnly(2026, 12, 7);
        closure.ShiftNo = 2;
        await SeedAsync(closure);

        Assert.Single((await BuildAsync(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 7))).Closures);
        Assert.Empty((await BuildAsync(new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 8))).Closures);
    }

    [Fact]
    public async Task OverallOee_IsComputedFromTotals_NotAverageOfShifts()
    {
        // Ortalama alınsaydı (100 + 50) / 2 = 75 çıkardı; toplamlardan hesap 950/1000 = %95 performans verir.
        await SeedAsync(
            Closure("HAT-01", Today.ToDateTime(new TimeOnly(10, 0)), 900, 900, 0, 0),
            Closure("HAT-01", Today.ToDateTime(new TimeOnly(18, 0)), 100, 50, 0, 0));

        var report = await BuildAsync();

        Assert.Equal(95.0, report.Overall.Oee.Performance, precision: 1);
        Assert.Equal(95.0, report.Overall.Oee.Oee, precision: 1);
    }

    [Fact]
    public async Task LineAndShiftFilters_AndGroupings_Work()
    {
        var at = Today.ToDateTime(new TimeOnly(12, 0));
        await SeedAsync(
            Closure("HAT-01", at, 480, 440, 6, 20, "1. Vardiya"),
            Closure("HAT-02", at.AddHours(-1), 480, 400, 10, 40, "1. Vardiya"),
            Closure("HAT-02", at.AddHours(-2), 480, 300, 5, 60, "2. Vardiya"));

        var all = await BuildAsync();
        Assert.Equal(new[] { "HAT-01", "HAT-02" }, all.ByLine.Select(r => r.Key));
        Assert.Equal(2, all.ByLine.Single(r => r.Key == "HAT-02").Totals.ClosedShifts);
        Assert.Equal(new[] { "1. Vardiya", "2. Vardiya" }, all.ByShift.Select(r => r.Key));

        var filtered = await BuildAsync(line: "HAT-02", shift: "2. Vardiya");
        Assert.Single(filtered.Closures);
        // Filtre seçenekleri seçili filtreden etkilenmez: kullanıcı başka hatta geçebilmeli.
        Assert.Contains("HAT-01", filtered.AvailableLines);
    }

    [Fact]
    public async Task Csv_HasHeaderRowsAndTotal_AndEscapesFormulas()
    {
        var closure = Closure("HAT-01", Today.ToDateTime(new TimeOnly(9, 0)), 480, 440, 6, 20);
        closure.ClosedBy = "=HYPERLINK(\"http://kotu.site\")";
        await SeedAsync(closure);

        var csv = ShiftReportService.ToCsv(await BuildAsync());
        var lines = csv.TrimEnd().Split(Environment.NewLine);

        Assert.Equal(3, lines.Length); // başlık + 1 kayıt + toplam
        Assert.StartsWith("Vardiya Günü;Kapanış (fabrika saati);", lines[0]);
        Assert.StartsWith("08.12.2026;08.12.2026 09:00;", lines[1]); // UTC değil, fabrika saati
        Assert.StartsWith("TOPLAM;", lines[2]);
        Assert.Contains("90,4", lines[1]); // Türkçe ondalık (434 sağlam / 480 teorik adet)
        Assert.Contains("\"'=HYPERLINK", lines[1]); // formül çalıştırılamaz
    }
}
