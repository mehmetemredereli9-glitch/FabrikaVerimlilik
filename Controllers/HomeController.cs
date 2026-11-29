using System.Collections.Concurrent;
using System.Globalization;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

public class HomeController : Controller
{
    private readonly AppDbContext _db;
    private static readonly CultureInfo TrCulture = new("tr-TR");

    public HomeController(AppDbContext db)
    {
        _db = db;
    }

    private static string Norm(string? s) => (s ?? string.Empty).Trim().ToLower(TrCulture);

    public IActionResult Index()
    {
        var tasks = _db.OperationTaskRecords.ToList();
        var attendance = _db.AttendanceRecords.ToList();
        var personnel = _db.EmployeeRecords.ToList();
        var leaves = _db.LeaveRequestRecords.ToList();
        var payrolls = _db.PayrollSummaries.ToList();
        var stations = _db.LineStations.ToList();
        var logs = _db.AuditLogs.OrderByDescending(x => x.Id).Take(6).ToList();

        // Vardiya bazli planli sure: 480 dk (8 saatlik vardiya)
        const double plannedMinutes = 480.0;
        var downtimeMinutes = tasks
            .Where(x => Norm(x.Category) == "duru\u015f")
            .Sum(x => Math.Max(0, x.ImpactMinutesOrQty));

        var scrapUnits = tasks
            .Where(x => Norm(x.Category) == "fire")
            .Sum(x => Math.Max(0, x.ImpactMinutesOrQty));

        var totalCapacity = stations.Where(x => x.IsActive).Sum(x => x.CapacityPerHour);
        if (totalCapacity <= 0) totalCapacity = 195;

        // 8 saatlik vardiya hedef uretimi
        var targetUnits = totalCapacity * 8.0;
        var actualUnits = Math.Max(0.0, targetUnits - scrapUnits * 4.0);

        var availability = Math.Clamp(((plannedMinutes - downtimeMinutes) / plannedMinutes) * 100.0, 0.0, 100.0);
        var performance = Math.Clamp((actualUnits / Math.Max(1.0, targetUnits)) * 100.0, 0.0, 100.0);
        var quality = Math.Clamp(((actualUnits - scrapUnits) / Math.Max(1.0, actualUnits)) * 100.0, 0.0, 100.0);
        var oee = Math.Round((availability / 100.0) * (performance / 100.0) * (quality / 100.0) * 100.0, 1);

        var lineCodes = new[] { "HAT-01", "HAT-02", "HAT-03" }
            .Concat(stations.Select(x => x.LineName.Split(' ').FirstOrDefault() ?? ""))
            .Where(x => x.StartsWith("HAT-", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x)
            .ToList();

        var lineMetrics = lineCodes.Select(line =>
        {
            var lnNorm = Norm(line);
            var lineDown = tasks.Where(t => Norm(t.LineCode) == lnNorm && Norm(t.Category) == "duru\u015f").Sum(t => Math.Max(0, t.ImpactMinutesOrQty));
            var lineScrap = tasks.Where(t => Norm(t.LineCode) == lnNorm && Norm(t.Category) == "fire").Sum(t => Math.Max(0, t.ImpactMinutesOrQty));
            var lineAvail = Math.Clamp(((480.0 - lineDown) / 480.0) * 100.0, 0.0, 100.0);
            var lineQual = Math.Clamp(((1000.0 - lineScrap * 8.0) / 1000.0) * 100.0, 0.0, 100.0);
            var linePerf = Math.Clamp(94.5 - (lineDown * 0.25), 40.0, 100.0);
            var lineOee = Math.Round((lineAvail / 100.0) * (linePerf / 100.0) * (lineQual / 100.0) * 100.0, 1);

            return new LineOeeItem
            {
                LineCode = line,
                DowntimeMinutes = lineDown,
                ScrapUnits = lineScrap,
                Availability = Math.Round(lineAvail, 1),
                Performance = Math.Round(linePerf, 1),
                Quality = Math.Round(lineQual, 1),
                OeeScore = lineOee
            };
        }).ToList();

        ViewBag.OeeScore = oee;
        ViewBag.Availability = Math.Round(availability, 1);
        ViewBag.Performance = Math.Round(performance, 1);
        ViewBag.Quality = Math.Round(quality, 1);
        ViewBag.DowntimeMinutes = downtimeMinutes;
        ViewBag.ScrapUnits = scrapUnits;

        ViewBag.ActivePersonnel = personnel.Count(x => x.IsActive);
        ViewBag.TotalPersonnel = personnel.Count;
        ViewBag.OnTimeCount = attendance.Count(x => Norm(x.Status) == "zaman\u0131nda");
        ViewBag.LateCount = attendance.Count(x => Norm(x.Status) == "ge\u00e7 kalma" || Norm(x.Status) == "erken \u00e7\u0131k\u0131\u015f");
        ViewBag.OpenTasks = tasks.Count(x => Norm(x.Category) == "g\u00f6rev" && Norm(x.Status) != "kapand\u0131");
        ViewBag.PendingLeaves = leaves.Count(x => Norm(x.Status) == "bekliyor");
        ViewBag.PendingPayrolls = payrolls.Count(x => Norm(x.Status) == "bekliyor");
        ViewBag.LineMetrics = lineMetrics;

        var downtimeEvents = tasks.Where(x => Norm(x.Category) == "duru\u015f").ToList();
        var stopCount = Math.Max(1, downtimeEvents.Count);
        var mtbf = Math.Round(Math.Max(0.0, plannedMinutes - downtimeMinutes) / stopCount, 1);
        var mttr = Math.Round(downtimeMinutes / (double)stopCount, 1);

        ViewBag.MtbfMinutes = mtbf;
        ViewBag.MttrMinutes = mttr;
        ViewBag.ClosedShiftsCount = _db.ShiftClosures.Count();

        var operationalAlerts = new List<(string Severity, string Title, string Detail, string ActionUrl, string ActionText)>();
        if (downtimeMinutes >= 60)
        {
            operationalAlerts.Add(("danger", "Kritik Duruş Eşiği Aşıldı", $"Toplam hat duruşu {downtimeMinutes} dk seviyesine ulaştı (Hedef sınır: 60 dk).", "/Portal/DowntimeAnalysis", "Duruşları İncele"));
        }
        else if (downtimeMinutes >= 30)
        {
            operationalAlerts.Add(("warning", "Duruş Süresi Takip Uyarısı", $"Toplam hat duruşu {downtimeMinutes} dk. Vardiya sonu OEE hedefi izlenmeli.", "/Portal/DowntimeAnalysis", "Detaya Git"));
        }

        if (scrapUnits >= 10)
        {
            operationalAlerts.Add(("warning", "Fire / Kalite Kayıp Uyarısı", $"Toplam {scrapUnits} adet fire kaydı bulunuyor; kök neden analizi önerilir.", "/Portal/DowntimeAnalysis", "Fire Kayıtları"));
        }

        var lateOrEarlyCount = attendance.Count(x => Norm(x.Status).Contains("ge\u00e7") || Norm(x.Status).Contains("erken"));
        if (lateOrEarlyCount >= 2)
        {
            operationalAlerts.Add(("info", "PDKS Devamlılık Sapması", $"{lateOrEarlyCount} personelde geç giriş veya erken çıkış sapması tespit edildi.", "/Portal/LateArrivals", "PDKS Sapmaları"));
        }

        var openTaskCount = tasks.Count(x => Norm(x.Status) != "kapand\u0131");
        if (openTaskCount > 0)
        {
            operationalAlerts.Add(("secondary", "Açık Saha Aksiyonları", $"Kapatılmamış {openTaskCount} adet operasyon/duruş aksiyonu bulunuyor.", "/Portal/Tasks", "Görevler"));
        }

        ViewBag.OperationalAlerts = operationalAlerts;

        var priorityActions = tasks
            .Select(t =>
            {
                var stNorm = Norm(t.Status);
                var statusWeight = stNorm.Contains("a\u00e7\u0131k") || stNorm.Contains("acik") ? 3 : (stNorm.Contains("incelen") ? 2 : 1);
                var impact = Math.Max(1, t.ImpactMinutesOrQty);
                var score = impact * statusWeight;
                return new
                {
                    t.Code,
                    t.Category,
                    t.Title,
                    t.LineCode,
                    t.ImpactMinutesOrQty,
                    t.Status,
                    Score = score
                };
            })
            .OrderByDescending(x => x.Score)
            .Take(5)
            .ToList();

        ViewBag.PriorityActions = priorityActions;
        ViewBag.RecentLogs = logs;

        return View();
    }
}

public class LineOeeItem
{
    public string LineCode { get; set; } = string.Empty;
    public int DowntimeMinutes { get; set; }
    public int ScrapUnits { get; set; }
    public double Availability { get; set; }
    public double Performance { get; set; }
    public double Quality { get; set; }
    public double OeeScore { get; set; }
}