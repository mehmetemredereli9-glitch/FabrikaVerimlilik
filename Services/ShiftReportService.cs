using System.Globalization;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Rapor filtresi. Tarihler dahil (inclusive) gün aralığıdır.</summary>
public sealed record ShiftReportFilter(DateOnly From, DateOnly To, string? LineCode, string? ShiftName)
{
    public const int MaxRangeDays = 366;

    /// <summary>Boş ya da hatalı gelen değerleri güvenli varsayılanlara çeker (son 30 gün, en fazla 1 yıl).</summary>
    public static ShiftReportFilter Create(DateOnly? from, DateOnly? to, string? lineCode, string? shiftName, DateOnly today)
    {
        var end = to ?? today;
        var start = from ?? end.AddDays(-29);
        if (start > end) (start, end) = (end, start);
        if (end.DayNumber - start.DayNumber >= MaxRangeDays) start = end.AddDays(-(MaxRangeDays - 1));

        static string? Clean(string? v) =>
            string.IsNullOrWhiteSpace(v) || v.Trim().Equals("Tümü", StringComparison.OrdinalIgnoreCase) ? null : v.Trim();

        var line = Clean(lineCode);
        return new ShiftReportFilter(start, end, line is null ? null : ProductionLineCatalog.Normalize(line), Clean(shiftName));
    }
}

public sealed record ShiftReportRow(string Key, OeeTotals Totals);

public sealed record ShiftReport(
    ShiftReportFilter Filter,
    OeeTotals Overall,
    IReadOnlyList<ShiftReportRow> ByLine,
    IReadOnlyList<ShiftReportRow> ByShift,
    IReadOnlyList<ShiftClosureRecord> Closures,
    IReadOnlyList<string> AvailableLines,
    IReadOnlyList<string> AvailableShifts);

/// <summary>
/// Vardiya kapanışlarından üretim / OEE raporu. Eski rapor ekranı artık veri girilmeyen ShiftRuns
/// tablosunu okuyordu; tüm üretim verisi vardiya kapanışlarında olduğu için rapor buraya taşındı.
/// Toplam OEE, vardiya OEE'lerinin ortalaması değil, toplam adet ve sürelerden hesaplanır (dashboard ile aynı formül).
/// </summary>
public sealed class ShiftReportService
{
    private static readonly CultureInfo Tr = new("tr-TR");
    private readonly AppDbContext _db;

    public ShiftReportService(AppDbContext db) => _db = db;

    public async Task<ShiftReport> BuildAsync(ShiftReportFilter filter)
    {
        // Yalnızca kilitli (onaylı) kapanışlar: revizyondaki kayıt rapora, API'ye ve CSV'ye girmez.
        // Gün filtresi vardiyanın üretim gününe göredir, kapanış anına değil: 1 Aralık 2. vardiyası (16-24)
        // gece yarısından sonra kapatılsa da 1 Aralık'ta sayılır.
        var inRange = (await _db.ShiftClosures.AsNoTracking()
            .Where(c => c.IsLocked && c.ShiftDate >= filter.From && c.ShiftDate <= filter.To)
            .ToListAsync())
            .OrderByDescending(c => c.ShiftDate).ThenByDescending(c => ShiftOrder(c.ShiftNo)).ThenByDescending(c => c.Id)
            .ToList();

        // Filtre seçenekleri, seçili filtreden bağımsız olarak tarih aralığındaki tüm kayıtlardan gelir.
        var availableLines = inRange.Select(c => ProductionLineCatalog.Normalize(c.LineCode))
            .Concat(await ProductionLineCatalog.ActiveCodesAsync(_db))
            .Where(c => c.Length > 0).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        var availableShifts = inRange.Select(c => c.ShiftName.Trim())
            .Where(s => s.Length > 0).Distinct().OrderBy(s => s, StringComparer.Create(Tr, false)).ToList();

        IEnumerable<ShiftClosureRecord> query = inRange;
        if (filter.LineCode is not null)
            query = query.Where(c => ProductionLineCatalog.Normalize(c.LineCode) == filter.LineCode);
        if (filter.ShiftName is not null)
            query = query.Where(c => string.Equals(c.ShiftName.Trim(), filter.ShiftName, StringComparison.CurrentCultureIgnoreCase));

        var closures = query.ToList();

        return new ShiftReport(
            filter,
            OeeTotals.From(closures),
            Group(closures, c => ProductionLineCatalog.Normalize(c.LineCode)),
            Group(closures, c => string.IsNullOrWhiteSpace(c.ShiftName) ? "-" : c.ShiftName.Trim()),
            closures,
            availableLines,
            availableShifts);
    }

    /// <summary>Gün içindeki sıra: 3 (00-08), 1 (08-16), 2 (16-24).</summary>
    internal static int ShiftOrder(int shiftNo) => shiftNo switch { 3 => 0, 1 => 1, 2 => 2, _ => -1 };

    private static List<ShiftReportRow> Group(IEnumerable<ShiftClosureRecord> closures, Func<ShiftClosureRecord, string> key) =>
        closures.GroupBy(key)
            .Select(g => new ShiftReportRow(g.Key, OeeTotals.From(g.ToList())))
            .OrderBy(r => r.Key, StringComparer.Ordinal)
            .ToList();

    /// <summary>Excel uyumlu CSV (noktalı virgül ayraçlı, Türkçe ondalık, formül enjeksiyonuna karşı korumalı).</summary>
    public static string ToCsv(ShiftReport report)
    {
        static string N(double v) => v.ToString("0.0", Tr);

        var sb = new StringBuilder();
        sb.AppendLine("Vardiya Günü;Kapanış (fabrika saati);Vardiya Kodu;Vardiya;Hat;Planlanan;Üretilen;Fire;Sağlam;Duruş (dk);Kullanılabilirlik %;Performans %;Kalite %;OEE %;Kilit;Kapatan");
        foreach (var c in report.Closures)
        {
            var oee = ShiftClosureService.CalculateOee(c.DowntimeMinutes, c.PlannedUnits, c.ProducedUnits, c.ScrapUnits);
            sb.AppendLine(string.Join(';',
                c.ShiftDate.ToString("dd.MM.yyyy", Tr),
                c.ClosedAt.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm", Tr),
                CsvText.Cell(c.ShiftCode),
                CsvText.Cell(c.ShiftName),
                CsvText.Cell(c.LineCode),
                c.PlannedUnits, c.ProducedUnits, c.ScrapUnits, Math.Max(0, c.ProducedUnits - c.ScrapUnits), c.DowntimeMinutes,
                N(oee.Availability), N(oee.Performance), N(oee.Quality), N(oee.Oee),
                c.IsLocked ? "Kilitli" : "Açık",
                CsvText.Cell(c.ClosedBy)));
        }

        var t = report.Overall;
        sb.AppendLine(string.Join(';', "TOPLAM", "", "", $"{t.ClosedShifts} vardiya", "",
            t.PlannedUnits, t.ProducedUnits, t.ScrapUnits, Math.Max(0, t.ProducedUnits - t.ScrapUnits), t.DowntimeMinutes,
            N(t.Oee.Availability), N(t.Oee.Performance), N(t.Oee.Quality), N(t.Oee.Oee), "", ""));
        return sb.ToString();
    }
}
