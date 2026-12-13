using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>Haftalık vardiya çizelgesi: gerçek kadro, elle değişiklik, onaylı izin ve doğrulama.</summary>
public class WeeklyScheduleServiceTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Admin (T-001)", "Fabrika Müdürü / Admin");

    // Önümüzdeki bir pazartesi: değişiklik tarih aralığı kuralına (geçmiş 31 gün / gelecek 1 yıl) uyar.
    private static readonly DateTime Monday = EnterpriseWeeklyScheduleService.GetMonday(DateTime.Today.AddDays(14));
    private static readonly DateOnly MondayDate = DateOnly.FromDateTime(Monday);

    private readonly TestDatabase _database = new();

    public WeeklyScheduleServiceTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "Hat 1", IsActive = true });
        db.ShiftTeams.Add(new ShiftTeam { Code = "EKP-B", Name = "B Ekibi (Akşam Kaynak)", LineAssigned = "HAT-02" });
        db.EmployeeRecords.AddRange(
            new EmployeeRecord { Code = "OP-101", FullName = "Mehmet Kaya", Role = "Operatör", TeamName = "A Ekibi", IsActive = true },
            new EmployeeRecord { Code = "OP-104", FullName = "Onur Kılıç", Role = "Operatör", TeamName = "B Ekibi", IsActive = true },
            new EmployeeRecord { Code = "OP-199", FullName = "Ayrılan Personel", Role = "Operatör", TeamName = "A Ekibi", IsActive = false });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private T Run<T>(Func<EnterpriseWeeklyScheduleService, Task<T>> action)
    {
        using var db = _database.CreateContext();
        return action(new EnterpriseWeeklyScheduleService(db, new AuditTrail(db))).GetAwaiter().GetResult();
    }

    // Async iş bitmeden context'in dispose edilmemesi için ayrı, await eden yardımcı.
    private async Task<ScheduleChangeResult> SaveAsync(DateOnly day, string code, string shift, double overtime = 0)
    {
        await using var db = _database.CreateContext();
        return await new EnterpriseWeeklyScheduleService(db, new AuditTrail(db))
            .SaveOverrideAsync(day, code, shift, overtime, null, Actor);
    }

    [Fact]
    public void Roster_ComesFromActiveEmployees_WithLineFromTeam()
    {
        var board = Run(s => s.BuildBoardAsync(Monday));

        // Eski sürüm sahte bir kadro gösteriyordu; artık yalnızca gerçek ve aktif personel.
        Assert.Equal(new[] { "OP-101", "OP-104" }, board.Rows.Select(r => r.EmployeeCode));
        Assert.All(board.Rows, r => Assert.Equal(7, r.Days.Count));

        // "B Ekibi" personeli, "B Ekibi (Akşam Kaynak)" ekibinin hattına (HAT-02) düşer; ekibi bulunamayan ilk aktif hatta.
        Assert.Equal("HAT-02", board.Rows.Single(r => r.EmployeeCode == "OP-104").PrimaryLine);
        Assert.Equal("HAT-01", board.Rows.Single(r => r.EmployeeCode == "OP-101").PrimaryLine);
    }

    [Fact]
    public void Board_IsDeterministic_ForSameWeek()
    {
        var first = Run(s => s.BuildBoardAsync(Monday));
        var second = Run(s => s.BuildBoardAsync(Monday.AddDays(3))); // haftanın başka günü → aynı hafta

        Assert.Equal(first.WeekStartMonday, second.WeekStartMonday);
        Assert.Equal(first.Rows.SelectMany(r => r.Days.Select(d => d.ShiftCode)), second.Rows.SelectMany(r => r.Days.Select(d => d.ShiftCode)));
    }

    [Fact]
    public void SuggestedRotation_AlwaysLeavesElevenHoursRest()
    {
        // Eski rotasyon V2 (16-24) gününün ardından V3 (00-08) önerebiliyordu: 16 saat kesintisiz çalışma.
        // Hafta geçişleri de dahil: 12 haftalık plan kişi başına tek bir zaman çizelgesi olarak kontrol edilir.
        var start = new Dictionary<string, int> { ["V1"] = 8, ["V2"] = 16, ["V3"] = 0 };
        var weeks = Enumerable.Range(0, 12).Select(w => Run(s => s.BuildBoardAsync(Monday.AddDays(7 * w)))).ToList();

        foreach (var code in weeks[0].Rows.Select(r => r.EmployeeCode))
        {
            var work = weeks.SelectMany(w => w.Rows.Single(r => r.EmployeeCode == code).Days).Where(d => !d.IsRestDay).ToList();
            Assert.True(work.Count > 50); // 84 günün yaklaşık 63'ü çalışma
            for (var i = 1; i < work.Count; i++)
            {
                var previousEnd = work[i - 1].Date.AddHours(start[work[i - 1].ShiftCode] + 8 + work[i - 1].OvertimeHours);
                var nextStart = work[i].Date.AddHours(start[work[i].ShiftCode]);
                Assert.True(nextStart - previousEnd >= EnterpriseWeeklyScheduleService.MinimumRest,
                    $"{code}: {work[i - 1].Date:dd.MM} {work[i - 1].ShiftCode} → {work[i].Date:dd.MM} {work[i].ShiftCode}");
            }
        }
    }

    [Fact]
    public void PersonsPlan_DoesNotDependOnScreenFilter()
    {
        // Eski sürümde plan, kişinin filtrelenmiş listedeki sırasına göre değişiyordu.
        var all = Run(s => s.BuildBoardAsync(Monday)).Rows.Single(r => r.EmployeeCode == "OP-104");
        var filtered = Run(s => s.BuildBoardAsync(Monday, null, "HAT-02", null, null)).Rows.Single(r => r.EmployeeCode == "OP-104");

        Assert.Equal(all.Days.Select(d => d.ShiftCode), filtered.Days.Select(d => d.ShiftCode));
    }

    [Fact]
    public async Task ManualChange_OverridesRotation_AndIsAudited()
    {
        var result = await SaveAsync(MondayDate.AddDays(2), "op-101", "v3", overtime: 1.4);

        Assert.True(result.Success, result.Message);
        var slot = Run(s => s.BuildBoardAsync(Monday)).Rows.Single(r => r.EmployeeCode == "OP-101").Days[2];
        Assert.Equal("V3", slot.ShiftCode);
        Assert.Equal(1.5, slot.OvertimeHours); // yarım saate yuvarlanır

        await using var db = _database.CreateContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == "Günlük Vardiya / İzin Güncellendi").ToListAsync());
    }

    [Fact]
    public async Task SavingSameDayTwice_UpdatesInsteadOfDuplicating()
    {
        await SaveAsync(MondayDate, "OP-104", "V1");
        await SaveAsync(MondayDate, "OP-104", "HT", overtime: 3);

        await using var db = _database.CreateContext();
        var record = await db.ShiftAssignmentOverrides.SingleAsync();
        Assert.Equal("HT", record.ShiftCode);
        Assert.Equal(0, record.OvertimeHours); // tatil gününe fazla mesai yazılmaz
    }

    [Fact]
    public async Task ApprovedLeave_AppearsOnBoard_PendingDoesNot()
    {
        await using (var db = _database.CreateContext())
        {
            db.LeaveRequestRecords.AddRange(
                new LeaveRequestRecord { Code = "OP-101", EmployeeName = "Mehmet Kaya", LeaveType = "Yıllık İzin", StartDate = MondayDate, EndDate = MondayDate.AddDays(1), Days = 2, Status = LeaveStatus.Approved },
                new LeaveRequestRecord { Code = "OP-104", EmployeeName = "Onur Kılıç", LeaveType = "Rapor / Sağlık", StartDate = MondayDate, EndDate = MondayDate, Days = 1, Status = LeaveStatus.Pending });
            await db.SaveChangesAsync();
        }

        var board = Run(s => s.BuildBoardAsync(Monday));
        var mehmet = board.Rows.Single(r => r.EmployeeCode == "OP-101");
        var onur = board.Rows.Single(r => r.EmployeeCode == "OP-104");

        Assert.Equal("Yİ", mehmet.Days[0].ShiftCode);
        Assert.True(mehmet.Days[1].IsRestDay);
        Assert.NotEqual("RP", onur.Days[0].ShiftCode); // onay bekleyen izin plana yansımaz
    }

    [Theory]
    [InlineData("OP-999", "V1", 0, "aktif personel bulunamadı")]
    [InlineData("OP-199", "V1", 0, "aktif personel bulunamadı")] // pasif personel
    [InlineData("OP-101", "V9", 0, "Geçersiz vardiya kodu")]
    [InlineData("OP-101", "V1", 7, "Fazla mesai 0 ile 6 saat")]
    public async Task InvalidChanges_AreRejected(string code, string shift, double overtime, string expected)
    {
        var result = await SaveAsync(MondayDate, code, shift, overtime);

        Assert.False(result.Success);
        Assert.Contains(expected, result.Message);
    }

    [Fact]
    public async Task ChangeFarInThePast_IsRejected()
    {
        var result = await SaveAsync(DateOnly.FromDateTime(DateTime.Today).AddDays(-40), "OP-101", "V1");

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("yi", "Yİ")]
    [InlineData("İzin", "Yİ")]
    [InlineData("rapor", "RP")]
    [InlineData(" v2 ", "V2")]
    [InlineData("X", null)]
    public void ShiftCode_IsNormalized(string input, string? expected)
    {
        Assert.Equal(expected, EnterpriseWeeklyScheduleService.NormalizeShiftCode(input));
    }

    [Fact]
    public void Csv_ContainsRealStaff_AndTotals()
    {
        var csv = Run(s => s.BuildCleanEnterpriseCsvAsync(Monday, null, null, null, null, Actor));
        var lines = csv.TrimEnd().Split(Environment.NewLine);

        Assert.Equal(5, lines.Length); // dönem + başlık + 2 personel + toplam
        Assert.Contains("Mehmet Kaya", lines[2] + lines[3]);
        Assert.StartsWith("TOPLAM;2 Personel", lines[4]);
    }
}
