using System.Security.Claims;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>Dashboard: gerçek kapanışlardan OEE, dönem filtresi ve rol bazlı veri görünürlüğü.</summary>
public class DashboardServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 8, 14, 0, 0);
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private static ClaimsPrincipal UserInRole(string role) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, authenticationType: "test"));

    /// <param name="closedAt">Fabrika saati: vardiya bu anı içeren vardiya sayılır.</param>
    private static ShiftClosureRecord Closure(string line, DateTime closedAt, int planned, int produced, int scrap, int downtime) => new()
    {
        ShiftCode = $"VRD-{Guid.NewGuid():N}"[..20],
        ShiftName = "Test",
        LineCode = line,
        ClosedAt = FactoryTime.ToUtc(closedAt),
        ShiftDate = ShiftCalendar.Containing(FactoryTime.ToUtc(closedAt)).Date,
        ShiftNo = ShiftCalendar.Containing(FactoryTime.ToUtc(closedAt)).ShiftNo,
        ClosedBy = "test",
        PlannedUnits = planned,
        ProducedUnits = produced,
        ScrapUnits = scrap,
        DowntimeMinutes = downtime,
        OeeScore = ShiftClosureService.CalculateOee(downtime, planned, produced, scrap).Oee,
        IsLocked = true,
        Notes = string.Empty
    };

    private async Task SeedAsync(params ShiftClosureRecord[] closures)
    {
        await using var db = _database.CreateContext();
        db.ShiftClosures.AddRange(closures);
        await db.SaveChangesAsync();
    }

    private async Task<DashboardViewModel> BuildAsync(string role, int? days = 7)
    {
        await using var db = _database.CreateContext();
        return await new DashboardService(db).BuildAsync(UserInRole(role), days, Now);
    }

    [Fact]
    public async Task OverallOee_IsComputedFromTotals_NotByAveragingPercentages()
    {
        // Büyük vardiya: kusursuz (%100). Küçük vardiya: yarım performans (%50).
        await SeedAsync(
            Closure("HAT-01", Now.AddHours(-2), planned: 900, produced: 900, scrap: 0, downtime: 0),
            Closure("HAT-01", Now.AddHours(-1), planned: 100, produced: 50, scrap: 0, downtime: 0));

        var model = await BuildAsync(AppRoles.Admin);

        // Yüzde ortalaması %75 derdi; doğru hesap (950 / 1000) %95'tir.
        Assert.Equal(95.0, model.Overall.Oee.Performance, precision: 1);
        Assert.Equal(95.0, model.Overall.Oee.Oee, precision: 1);
        Assert.Equal(2, model.Overall.ClosedShifts);
        Assert.Equal(960, model.Overall.PlannedMinutes);
    }

    [Fact]
    public async Task UnlockedClosuresUnderRevision_AreNotCounted()
    {
        var unlocked = Closure("HAT-01", Now.AddHours(-3), 480, 100, 50, 300);
        unlocked.IsLocked = false; // kilidi açılmış, düzeltiliyor
        await SeedAsync(Closure("HAT-01", Now.AddHours(-1), 480, 440, 6, 20), unlocked);

        var model = await BuildAsync(AppRoles.Admin);

        Assert.Equal(1, model.Overall.ClosedShifts);
        Assert.Equal(90.4, model.Overall.Oee.Oee, precision: 1);
    }

    [Fact]
    public async Task OnlyClosuresInsideThePeriod_AreCounted()
    {
        await SeedAsync(
            Closure("HAT-01", Now.AddDays(-1), 480, 440, 6, 20),   // 7 gün içinde
            Closure("HAT-01", Now.AddDays(-20), 480, 100, 50, 300)); // 7 günün dışında, 30 günün içinde

        Assert.Equal(1, (await BuildAsync(AppRoles.Admin, days: 7)).Overall.ClosedShifts);
        Assert.Equal(2, (await BuildAsync(AppRoles.Admin, days: 30)).Overall.ClosedShifts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    [InlineData(-1)]
    [InlineData(365)]
    public async Task InvalidPeriod_FallsBackToSevenDays(int? days)
    {
        Assert.Equal(7, (await BuildAsync(AppRoles.Admin, days)).PeriodDays);
    }

    [Fact]
    public async Task Lines_AndTrend_ComeFromRealClosures()
    {
        await SeedAsync(
            Closure("HAT-01", Now.AddHours(-1), 480, 440, 6, 20),
            Closure("HAT-02", Now.AddDays(-2), 480, 480, 0, 0));

        var model = await BuildAsync(AppRoles.Engineer);

        Assert.Equal(new[] { "HAT-01", "HAT-02" }, model.Lines.Select(l => l.LineCode));
        Assert.Equal(90.4, model.Lines[0].Totals.Oee.Oee, precision: 1);
        Assert.Equal(7, model.Trend.Count);                           // her gün bir nokta
        Assert.Equal(2, model.Trend.Count(t => t.Oee is not null));    // sadece 2 günde veri var
        Assert.Null(model.Trend.First().Oee);                          // veri olmayan gün boş kalır, 0 sayılmaz
    }

    [Fact]
    public async Task Worker_DoesNotReceiveAdminData()
    {
        var model = await BuildAsync(AppRoles.Worker);

        Assert.Null(model.RecentLogs);        // denetim izi
        Assert.Null(model.ActivePersonnel);   // personel
        Assert.Null(model.PendingLeaves);     // izin onayları
        Assert.Null(model.AttendanceDeviations);
    }

    [Fact]
    public async Task Engineer_SeesOperationsButNotPersonnelOrAudit()
    {
        var model = await BuildAsync(AppRoles.Engineer);

        Assert.NotNull(model.PendingLeaves);
        Assert.NotNull(model.AttendanceDeviations);
        Assert.Null(model.ActivePersonnel);
        Assert.Null(model.RecentLogs);
    }

    [Fact]
    public async Task Admin_SeesEverything()
    {
        var model = await BuildAsync(AppRoles.Admin);

        Assert.NotNull(model.RecentLogs);
        Assert.NotNull(model.ActivePersonnel);
    }

    [Fact]
    public async Task PendingLeaves_CountsBothSpellings()
    {
        await using (var db = _database.CreateContext())
        {
            db.LeaveRequestRecords.AddRange(
                new LeaveRequestRecord { Code = "IZN-1", EmployeeName = "A", LeaveType = "Yıllık", StartDate = new DateOnly(2026, 12, 1), EndDate = new DateOnly(2026, 12, 1), Days = 1, Reason = "", Status = "Bekliyor" },
                new LeaveRequestRecord { Code = "IZN-2", EmployeeName = "B", LeaveType = "Yıllık", StartDate = new DateOnly(2026, 12, 1), EndDate = new DateOnly(2026, 12, 1), Days = 1, Reason = "", Status = "Beklemede" }, // eski yazım
                new LeaveRequestRecord { Code = "IZN-3", EmployeeName = "C", LeaveType = "Yıllık", StartDate = new DateOnly(2026, 12, 1), EndDate = new DateOnly(2026, 12, 1), Days = 1, Reason = "", Status = "Onaylandı" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, (await BuildAsync(AppRoles.Admin)).PendingLeaves);
    }

    [Fact]
    public async Task DowntimePareto_CountsOnlyRecordsInsideThePeriod()
    {
        await using (var db = _database.CreateContext())
        {
            db.OperationTaskRecords.AddRange(
                new OperationTaskRecord { Code = "DUR-NEW", Category = "Duruş", Title = "Sensör arızası", LineCode = "HAT-01", ImpactMinutesOrQty = 40, CreatedAt = Now.AddDays(-2) },
                new OperationTaskRecord { Code = "DUR-OLD", Category = "Duruş", Title = "Eski rulman arızası", LineCode = "HAT-01", ImpactMinutesOrQty = 300, CreatedAt = Now.AddDays(-60) });
            await db.SaveChangesAsync();
        }

        var model = await BuildAsync(AppRoles.Admin, days: 7);

        Assert.Equal(new[] { "Sensör arızası" }, model.DowntimePareto.Select(p => p.Reason));
        Assert.Equal(40.0, model.AverageDowntimeEventMinutes);
    }

    [Fact]
    public void Pareto_IsSortedAndCumulativeReaches100()
    {
        var tasks = new[] { ("Rulman", 30), ("Sensör", 60), ("Malzeme", 10), ("Rulman", 20) }
            .Select(x => new OperationTaskRecord { Category = "Duruş", Title = x.Item1, ImpactMinutesOrQty = x.Item2 });

        var pareto = DashboardService.BuildPareto(tasks);

        Assert.Equal(new[] { "Sensör arızası", "Rulman arızası", "Malzeme bekleme" }, pareto.Select(p => p.Reason)); // 60, 50, 10
        Assert.Equal(50, pareto[1].Minutes);  // aynı neden birleştirildi
        Assert.Equal(100.0, pareto[^1].CumulativePercent);
    }

    [Fact]
    public void Pareto_GroupsSpellingVariantsAndContinuationsUnderOneReason()
    {
        var tasks = new[] { "Sensör arızası (makine)", "Sensör arızası (makine) - devam", "SENSOR ARIZASI", "sensör hatası" }
            .Select(t => new OperationTaskRecord { Category = "Duruş", Title = t, ImpactMinutesOrQty = 10 })
            .Append(new OperationTaskRecord { Category = "Duruş", Title = "hat 2'de yine durdu", ReasonCode = "SENSOR", ImpactMinutesOrQty = 5 });

        var item = Assert.Single(DashboardService.BuildPareto(tasks));

        Assert.Equal(("Sensör arızası", 45), (item.Reason, item.Minutes));
    }

    [Theory]
    [InlineData(AppRoles.Admin, "/Portal/ShiftClosures")]
    [InlineData(AppRoles.Engineer, "/Portal/ShiftClosures")]
    [InlineData(AppRoles.Worker, "/Portal/DowntimeAnalysis?line=HAT-01")]
    public async Task AlertButtons_OnlyLinkToPagesTheRoleCanOpen(string role, string expectedUrl)
    {
        // HAT-01 hedefin çok altında: hat uyarısı çıkar.
        await SeedAsync(Closure("HAT-01", Now.AddHours(-1), planned: 480, produced: 200, scrap: 20, downtime: 120));

        var model = await BuildAsync(role);

        var lineAlert = Assert.Single(model.Alerts, a => a.Title.StartsWith("HAT-01"));
        Assert.Equal(expectedUrl, lineAlert.ActionUrl);
        if (role == AppRoles.Worker)
            Assert.DoesNotContain(model.Alerts, a => a.ActionUrl.StartsWith("/Portal/ShiftClosures"));
    }

    [Fact]
    public async Task NoClosuresAlert_SendsWorkersToTasks_NotToTheClosureScreen()
    {
        var model = await BuildAsync(AppRoles.Worker);

        var alert = Assert.Single(model.Alerts, a => a.Title.StartsWith("Bu dönemde kapatılmış vardiya yok"));
        Assert.Equal("/Portal/Tasks", alert.ActionUrl);
    }
}

public class OeeCalculatorTests
{
    [Theory]
    [InlineData(84.7, "bg-success")]          // hedef %82: dashboard, rapor ve kapanış listesi aynı rengi verir
    [InlineData(75.0, "bg-warning text-dark")]
    [InlineData(60.0, "bg-danger")]
    public void BadgeColor_UsesOneTargetEverywhere(double oee, string expected)
    {
        Assert.Equal(expected, OeeTarget.BadgeClass(oee, OeeTarget.Default));
    }

    [Fact]
    public void LargePeriodTotals_DoNotOverflow()
    {
        // 30 günlük 3 hat toplamı: adet × dakika çarpımı int sınırını (2,1 milyar) aşar.
        var result = OeeCalculator.Calculate(126_720, 10_852, 116_160, 97_680, 1_486);

        Assert.Equal(92.0, result.Performance, precision: 1);
        Assert.Equal(82.8, result.Oee, precision: 1);
    }

    [Fact]
    public void DowntimeLongerThanShift_IsCapped()
    {
        Assert.Equal(0.0, OeeCalculator.Calculate(480, 9999, 100, 100, 0).Availability);
    }

    [Fact]
    public void NothingProduced_GivesZeroQualityWithoutDividingByZero()
    {
        var result = OeeCalculator.Calculate(480, 0, 100, 0, 0);
        Assert.Equal(0.0, result.Quality);
        Assert.Equal(0.0, result.Oee);
    }

    [Fact]
    public void ZeroPlannedTime_ReturnsZeros()
    {
        Assert.Equal(new OeeBreakdown(0, 0, 0, 0), OeeCalculator.Calculate(0, 0, 100, 100, 0));
    }
}
