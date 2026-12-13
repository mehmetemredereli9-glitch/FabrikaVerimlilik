using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>MTBF / MTTR, SPC ve fire formülleri için elle çözülmüş örnekler.</summary>
public class AnalyticsTests
{
    private static ShiftClosureRecord Closure(string line, int produced = 100, int scrap = 0) =>
        new() { LineCode = line, ProducedUnits = produced, ScrapUnits = scrap };

    [Fact]
    public void Reliability_WorkedExample()
    {
        // HAT-01: 3 vardiya = 1440 dk; 3 arıza, 20+30+40 = 90 dk → MTTR 30, MTBF (1440-90)/3 = 450.
        var closures = new[] { Closure("HAT-01"), Closure("HAT-01"), Closure("HAT-01"), Closure("HAT-02") };
        var result = Analytics.Reliability(closures, [("HAT-01", 20, false), ("HAT-01", 30, false), ("hat-01", 40, false), ("HAT-03", 15, false)]);

        var first = result.Single(r => r.LineCode == "HAT-01");
        Assert.Equal(30, first.Mttr);
        Assert.Equal(450, first.Mtbf);

        var noFailure = result.Single(r => r.LineCode == "HAT-02");
        Assert.Null(noFailure.Mtbf);
        Assert.Null(noFailure.Mttr);

        var noShift = result.Single(r => r.LineCode == "HAT-03"); // kapanışı olmayan hat: MTBF hesaplanamaz
        Assert.Equal(15, noShift.Mttr);
        Assert.Null(noShift.Mtbf);
    }

    [Fact]
    public void Spc_WorkedExample_UsesMovingRangeSigma()
    {
        // Ortalama 11,6; ardışık farklar 2,1,2,1 → MR̄ 1,5; σ = 1,5 / 1,128 = 1,3298.
        var chart = Spc.Individuals([("1", 10), ("2", 12), ("3", 11), ("4", 13), ("5", 12)])!;

        Assert.Equal(11.6, chart.Mean, 3);
        Assert.Equal(15.589, chart.Ucl, 3);
        Assert.Equal(7.611, chart.Lcl, 3);
        Assert.Equal(0, chart.OutCount);
    }

    [Fact]
    public void Spc_MarksPointsOutsideLimits_AndNeedsTwoPoints()
    {
        var series = Enumerable.Range(0, 20).Select(i => ($"{i}", i == 10 ? 40.0 : 90.0 + i % 2)).ToList();
        var chart = Spc.Individuals(series)!;

        Assert.Equal("10", Assert.Single(chart.Points, p => p.Rules.Contains(Spc.Rule1)).Label);
        Assert.True(chart.Ucl <= 100);
        Assert.Null(Spc.Individuals([("tek", 5)]));
    }

    [Fact]
    public void Scrap_GroupsAndRatesByKey()
    {
        var rows = Analytics.Scrap([Closure("HAT-01", 200, 4), Closure("HAT-01", 300, 6), Closure("HAT-02", 0, 0)], c => c.LineCode);

        Assert.Equal("HAT-01", rows[0].Key);
        Assert.Equal(2.0, rows[0].Rate);
        Assert.Equal(0, rows[1].Rate);
    }

    [Fact]
    public async Task Mtbf_CountsOnlyStopsOfClosedShifts_AndDeductsWaiting()
    {
        using var database = new TestDatabase();
        var day = new DateOnly(2026, 12, 9);
        await using (var db = database.CreateContext())
        {
            db.ShiftClosures.Add(new ShiftClosureRecord { ShiftCode = "VRD-20261209-1", LineCode = "HAT-01", ShiftDate = day, ShiftNo = 1, IsLocked = true, BreakMinutes = 30 });
            // 1. vardiya kapalı: 30 dk arıza + 50 dk malzeme bekleme. 2. vardiya henüz kapanmadı: 200 dk arıza.
            db.OperationTaskRecords.AddRange(
                Stop("DUR-1", "Sensör arızası", 30, ShiftCalendar.Of(day, 1).StartUtc.AddHours(1)),
                Stop("DUR-2", "Malzeme bekleme", 50, ShiftCalendar.Of(day, 1).StartUtc.AddHours(2)),
                Stop("DUR-3", "Sensör arızası", 200, ShiftCalendar.Of(day, 2).StartUtc.AddHours(1)));
            await db.SaveChangesAsync();
        }

        await using var read = database.CreateContext();
        var report = await new ShiftReportService(read).BuildAsync(ShiftReportFilter.Create(day, day, null, null, day));
        var line = Assert.Single((await Analytics.BuildAsync(read, report)).Reliability!);

        Assert.Equal(1, line.Failures);
        Assert.Equal(30, line.DowntimeMinutes);
        Assert.Equal(450 - 50 - 30, line.Mtbf); // (planlanan − bekleme − arıza) / 1
    }

    private static OperationTaskRecord Stop(string code, string title, int minutes, DateTime createdAt) =>
        new() { Code = code, Category = "Duruş", Title = title, LineCode = "HAT-01", ImpactMinutesOrQty = minutes, CreatedAt = createdAt };
}
