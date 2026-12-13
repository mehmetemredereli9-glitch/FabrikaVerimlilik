using System.Globalization;
using System.Security.Claims;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Bir dönemin (ya da bir hattın, bir günün) toplanmış üretim değerleri ve OEE'si.</summary>
/// <remarks>Toplamlar long: bir yıllık, çok hatlı raporda adet toplamı int sınırını (2,1 milyar) aşabilir.</remarks>
public sealed record OeeTotals(int ClosedShifts, long PlannedMinutes, long DowntimeMinutes, long PlannedUnits, long ProducedUnits, long ScrapUnits, OeeBreakdown Oee)
{
    /// <summary>Performansı %100'ü aşan (verisi şüpheli) vardiya sayısı; toplam içinde kaybolmasın diye ayrıca sayılır.</summary>
    public int SuspectShifts { get; init; }

    public static OeeTotals From(IReadOnlyCollection<ShiftClosureRecord> closures)
    {
        var plannedMinutes = closures.Sum(c => (long)c.PlannedMinutes);
        var downtime = closures.Sum(c => (long)c.DowntimeMinutes);
        var plannedUnits = closures.Sum(c => (long)c.PlannedUnits);
        var produced = closures.Sum(c => (long)c.ProducedUnits);
        var scrap = closures.Sum(c => (long)c.ScrapUnits);
        return new OeeTotals(closures.Count, plannedMinutes, downtime, plannedUnits, produced, scrap,
            OeeCalculator.Calculate(plannedMinutes, downtime, plannedUnits, produced, scrap))
        {
            SuspectShifts = closures.Count(c => ShiftClosureService.CalculateOee(c).Suspect)
        };
    }
}

public sealed record LineOee(string LineCode, OeeTotals Totals);

/// <summary>Trend grafiğinin bir günü. O gün kapanış yoksa Oee null'dır (grafikte boşluk olarak görünür).</summary>
public sealed record DailyOee(DateOnly Day, double? Oee, int ClosedShifts);

public sealed record ParetoItem(string Reason, int Minutes, double CumulativePercent);

public sealed record DashboardAlert(string Severity, string Title, string Detail, string ActionUrl, string ActionText);

public sealed record PriorityTask(string Code, string Category, string Title, string LineCode, int Impact, string Status);

public sealed class DashboardViewModel
{
    public int PeriodDays { get; init; }
    public DateTime PeriodStart { get; init; }
    public double OeeTarget { get; init; }

    public OeeTotals Overall { get; init; } = OeeTotals.From(Array.Empty<ShiftClosureRecord>());
    public IReadOnlyList<LineOee> Lines { get; init; } = Array.Empty<LineOee>();
    public IReadOnlyList<DailyOee> Trend { get; init; } = Array.Empty<DailyOee>();
    public IReadOnlyList<ParetoItem> DowntimePareto { get; init; } = Array.Empty<ParetoItem>();
    public IReadOnlyList<DashboardAlert> Alerts { get; init; } = Array.Empty<DashboardAlert>();
    public IReadOnlyList<PriorityTask> PriorityTasks { get; init; } = Array.Empty<PriorityTask>();

    public int OpenTasks { get; init; }
    public double AverageDowntimeEventMinutes { get; init; }

    // Rol bazlı kartlar: null ise kullanıcı bu bilgiyi görmeye yetkili değildir.
    public int? PendingLeaves { get; init; }
    public int? AttendanceDeviations { get; init; }
    public int? ActivePersonnel { get; init; }
    public int? TotalPersonnel { get; init; }
    public IReadOnlyList<AuditLogRecord>? RecentLogs { get; init; }
}

/// <summary>
/// Ana sayfa (dashboard) verisi. Tüm OEE değerleri seçilen dönemdeki GERÇEK vardiya
/// kapanışlarından, tek formülle (OeeCalculator) hesaplanır.
///
/// Rol bazlı görünürlük de burada belirlenir: kullanıcının görmeye yetkili olmadığı veri
/// ekrana gönderilmez bile (sadece gizlemek yetmez).
/// </summary>
public sealed class DashboardService
{
    public static readonly int[] AllowedPeriods = { 1, 7, 30 };
    public const int DefaultPeriodDays = 7;

    private static readonly CultureInfo Tr = new("tr-TR");
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;

    public DashboardService(AppDbContext db, TimeProvider? clock = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Gösterge panelinin tüm kartlarını ve grafik verilerini tek seferde hazırlar.</summary>
    /// <param name="user">Oturumdaki kullanıcı; rolüne göre görünen kartlar değişir.</param>
    /// <param name="periodDays">Grafik dönemi (gün); geçersizse varsayılan 7 gün.</param>
    /// <param name="now">Fabrika saati; verilmezse saat sağlayıcıdan (TimeProvider) okunur.</param>
    public async Task<DashboardViewModel> BuildAsync(ClaimsPrincipal user, int? periodDays, DateTime? now = null)
    {
        var days = periodDays is { } d && AllowedPeriods.Contains(d) ? d : DefaultPeriodDays;
        var today = (now ?? _clock.FactoryNow()).Date;
        var periodStart = today.AddDays(-(days - 1)); // 1 gün = sadece bugün
        var periodFirstDay = DateOnly.FromDateTime(periodStart);
        var periodStartUtc = FactoryTime.DayStartUtc(periodFirstDay);

        var isAdmin = user.IsInRole(AppRoles.Admin);
        var isEngineer = user.IsInRole(AppRoles.Engineer);

        // Yalnızca kilitli (onaylı) kapanışlar: kilidi açılıp düzeltilmekte olan kayıt hesaba girmez.
        var closures = await _db.ShiftClosures.AsNoTracking()
            .Where(c => c.IsLocked && c.ShiftDate >= periodFirstDay) // vardiyanın günü: gece vardiyası kendi gününde sayılır
            .ToListAsync();

        var target = await OeeTarget.LoadAsync(_db);

        // --- OEE: genel, hat bazlı, günlük trend ---
        var overall = OeeTotals.From(closures);

        var lines = closures
            .GroupBy(c => c.LineCode)
            .OrderBy(g => g.Key)
            .Select(g => new LineOee(g.Key, OeeTotals.From(g.ToList())))
            .ToList();

        var trend = Enumerable.Range(0, days)
            .Select(i => periodStart.AddDays(i))
            .Select(day =>
            {
                var ofDay = closures.Where(c => c.ShiftDate == DateOnly.FromDateTime(day)).ToList();
                return new DailyOee(DateOnly.FromDateTime(day), ofDay.Count > 0 ? OeeTotals.From(ofDay).Oee.Oee : null, ofDay.Count);
            })
            .ToList();

        // --- Duruş Pareto'su: seçili dönemde oluşturulan duruş kayıtları ---
        // Açık görevler ise dönemden bağımsızdır: eski ama hâlâ açık bir iş de takip listesinde kalmalı.
        var downtimeTasks = await _db.OperationTaskRecords.AsNoTracking()
            .Where(t => t.CreatedAt >= periodStartUtc && t.CategoryKey == "duruş")
            .OrderBy(t => t.Id) // Pareto'da eşit süreli nedenler kayıt sırasıyla kalır
            .Select(t => new OperationTaskRecord { Title = t.Title, ReasonCode = t.ReasonCode, ImpactMinutesOrQty = t.ImpactMinutesOrQty })
            .ToListAsync();
        var pareto = BuildPareto(downtimeTasks);

        var open = _db.OperationTaskRecords.AsNoTracking().Where(t => t.StatusKey != "kapandı");
        var openTasks = await open.CountAsync();
        var priorityTasks = await open
            .OrderByDescending(t => (t.ImpactMinutesOrQty > 1 ? t.ImpactMinutesOrQty : 1) * (t.StatusKey == "açık" ? 3 : 2))
            .ThenBy(t => t.Id)
            .Take(5)
            .Select(t => new PriorityTask(t.Code, t.Category, t.Title, t.LineCode, t.ImpactMinutesOrQty, t.Status))
            .ToListAsync();

        // --- Rol bazlı veriler ---
        int? pendingLeaves = null, deviations = null, activePersonnel = null, totalPersonnel = null;
        List<AuditLogRecord>? recentLogs = null;

        if (isAdmin || isEngineer)
        {
            // LeaveStatus.IsPending'in SQL karşılığı.
            pendingLeaves = await _db.LeaveRequestRecords.CountAsync(l =>
                ListFilter.Normalize(l.Status) == "bekliyor" || ListFilter.Normalize(l.Status) == "beklemede");

            // PDKS sapmaları seçili dönemle sınırlı (eskiden kayıtta tarih olmadığı için tüm zamanlar sayılıyordu).
            deviations = await _db.AttendanceRecords.CountAsync(a => a.WorkDate >= periodFirstDay &&
                (ListFilter.Normalize(a.Status).Contains("geç") || ListFilter.Normalize(a.Status).Contains("erken")));
        }

        if (isAdmin)
        {
            activePersonnel = await _db.EmployeeRecords.CountAsync(e => e.IsActive);
            totalPersonnel = await _db.EmployeeRecords.CountAsync();
            recentLogs = await _db.AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).Take(6).ToListAsync();
        }

        return new DashboardViewModel
        {
            PeriodDays = days,
            PeriodStart = periodStart,
            OeeTarget = target,
            Overall = overall,
            Lines = lines,
            Trend = trend,
            DowntimePareto = pareto,
            PriorityTasks = priorityTasks,
            OpenTasks = openTasks,
            AverageDowntimeEventMinutes = downtimeTasks.Count > 0
                ? Math.Round(downtimeTasks.Average(t => Math.Max(0, t.ImpactMinutesOrQty)), 1)
                : 0,
            Alerts = BuildAlerts(overall, lines, target, openTasks, pendingLeaves, deviations, canManageClosures: isAdmin || isEngineer),
            PendingLeaves = pendingLeaves,
            AttendanceDeviations = deviations,
            ActivePersonnel = activePersonnel,
            TotalPersonnel = totalPersonnel,
            RecentLogs = recentLogs
        };
    }

    /// <summary>Duruş nedenleri, süreye göre büyükten küçüğe; ilk 7 neden + "Diğer". Kümülatif yüzde 80/20 kuralı için.</summary>
    public static List<ParetoItem> BuildPareto(IEnumerable<OperationTaskRecord> downtimeTasks)
    {
        var grouped = downtimeTasks
            .GroupBy(t => t.ReasonCode.Length > 0 ? t.ReasonCode : DowntimeReasons.FromText(t.Title))
            .Select(g => (Reason: DowntimeReasons.Label(g.Key), Minutes: g.Sum(t => Math.Max(0, t.ImpactMinutesOrQty))))
            .Where(x => x.Minutes > 0)
            .OrderByDescending(x => x.Minutes)
            .ToList();

        if (grouped.Count > 8)
        {
            var other = grouped.Skip(7).Sum(x => x.Minutes);
            grouped = grouped.Take(7).Append(("Diğer", other)).ToList();
        }

        var total = grouped.Sum(x => x.Minutes);
        var running = 0;
        return grouped.Select(x =>
        {
            running += x.Minutes;
            return new ParetoItem(x.Reason, x.Minutes, total == 0 ? 0 : Math.Round(running * 100.0 / total, 1));
        }).ToList();
    }

    private static List<DashboardAlert> BuildAlerts(OeeTotals overall, IReadOnlyList<LineOee> lines, double target,
        int openTasks, int? pendingLeaves, int? deviations, bool canManageClosures)
    {
        // Uyarının düğmesi yalnızca kullanıcının açabildiği sayfaya gider: saha personeli kapanış ekranını göremez.
        var alerts = new List<DashboardAlert>();

        if (overall.ClosedShifts == 0)
        {
            alerts.Add(new("info", "Bu dönemde kapatılmış vardiya yok",
                "OEE göstergeleri vardiya kapanışlarından hesaplanır. Vardiya sonunda kapanış alındığında burada görünür.",
                canManageClosures ? "/Portal/ShiftClosures" : "/Portal/Tasks",
                canManageClosures ? "Vardiya Kapanışı" : "Görevler"));
        }
        else if (overall.Oee.Oee < target)
        {
            alerts.Add(new("danger", "OEE hedefin altında",
                $"Dönem OEE'si %{overall.Oee.Oee.ToString("0.0", Tr)}, hedef %{target.ToString("0.#", Tr)}.",
                "/Portal/DowntimeAnalysis", "Duruşları İncele"));
        }

        foreach (var line in lines.Where(l => l.Totals.Oee.Oee < target))
        {
            alerts.Add(new("warning", $"{line.LineCode} hedefin altında",
                $"%{line.Totals.Oee.Oee.ToString("0.0", Tr)} OEE • {line.Totals.DowntimeMinutes} dk duruş • {line.Totals.ScrapUnits} adet fire ({line.Totals.ClosedShifts} vardiya).",
                canManageClosures ? "/Portal/ShiftClosures" : $"/Portal/DowntimeAnalysis?line={Uri.EscapeDataString(line.LineCode)}",
                canManageClosures ? "Kapanışlar" : "Duruşlar"));
        }

        if (openTasks > 0)
            alerts.Add(new("secondary", "Açık saha aksiyonları", $"Kapatılmamış {openTasks} görev / duruş kaydı var.", "/Portal/Tasks", "Görevler"));

        if (pendingLeaves > 0)
            alerts.Add(new("info", "Onay bekleyen izinler", $"{pendingLeaves} izin talebi onay bekliyor.", "/Portal/LeaveRequests", "İzin Talepleri"));

        if (deviations >= 2)
            alerts.Add(new("info", "PDKS sapmaları", $"{deviations} geç giriş / erken çıkış kaydı var.", "/Portal/LateArrivals", "PDKS"));

        return alerts;
    }

}

/// <summary>İzin durumları. Eski kayıtlarda "Beklemede" yazımı da bulunabildiği için ikisi de bekleyen sayılır.</summary>
public static class LeaveStatus
{
    public const string Pending = "Bekliyor";
    public const string Approved = "Onaylandı";
    public const string Rejected = "Reddedildi";

    private static readonly CultureInfo Tr = new("tr-TR");

    public static bool IsPending(string? status)
    {
        var s = (status ?? string.Empty).Trim().ToLower(Tr);
        return s == "bekliyor" || s == "beklemede";
    }
}
