using System.Globalization;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

public sealed class EnterpriseShiftSlot
{
    public DateTime Date { get; set; }
    public string DayShort { get; set; } = string.Empty;
    public string ShiftCode { get; set; } = "V1"; // V1, V2, V3, HT
    public string ShiftWindow { get; set; } = "08:00-16:00";
    public string DisplayText { get; set; } = string.Empty;
    public string LineCode { get; set; } = "HAT-01";
    public double RegularHours { get; set; }
    public double OvertimeHours { get; set; }
    public bool IsRestDay { get; set; }
}

public sealed class EnterpriseScheduleRow
{
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string PositionTitle { get; set; } = string.Empty;
    public string TeamCode { get; set; } = "A Ekibi";
    public string PrimaryLine { get; set; } = "HAT-01";
    public string ScheduleStatus { get; set; } = "Onaylı";
    public List<EnterpriseShiftSlot> Days { get; set; } = new();
    public int ActiveDays { get; set; }
    public double RegularHoursTotal { get; set; }
    public double OvertimeHoursTotal { get; set; }
    public double GrossPlannedHours { get; set; }
}

public sealed class EnterpriseLineBalanceSummary
{
    public string LineCode { get; set; } = string.Empty;
    public int AssignedHeadcount { get; set; }
    public double TotalWeeklyHours { get; set; }
    public double TotalOvertimeHours { get; set; }
}

public sealed class EnterpriseScheduleBoardViewModel
{
    public DateTime WeekStartMonday { get; set; }
    public DateTime WeekEndSunday { get; set; }
    public string SelectedTeam { get; set; } = "TÜMÜ";
    public string SelectedLine { get; set; } = "TÜMÜ";
    public string SelectedShiftCode { get; set; } = "TÜMÜ";
    public string ApprovalStatus { get; set; } = "Onaylı";
    public List<EnterpriseScheduleRow> Rows { get; set; } = new();
    public List<EnterpriseLineBalanceSummary> LineBalances { get; set; } = new();
    public int Headcount { get; set; }
    public int TotalShiftSlots { get; set; }
    public double TotalRegularHours { get; set; }
    public double TotalOvertimeHours { get; set; }
    public double TotalGrossHours { get; set; }
}

/// <summary>Çizelgede elle yapılan değişikliğin sonucu.</summary>
public sealed record ScheduleChangeResult(bool Success, string Message);

/// <summary>
/// Haftalık vardiya çizelgesi. Kadro personel kartlarından (EmployeeRecords), hat bilgisi ekip
/// kaydından (ShiftTeams), elle yapılan değişiklikler ShiftAssignmentOverrides tablosundan,
/// onaylı izinler LeaveRequestRecords'tan gelir.
///
/// Eski sürüm veritabanı dosyasına kendi SQL bağlantısını açıyordu (EF dışında, sabit dosya yolu ile)
/// ve olmayan sütunları sorguladığı için hatayı sessizce yutup koda gömülü sahte bir kadro gösteriyordu.
/// </summary>
public sealed class EnterpriseWeeklyScheduleService
{
    public const string All = "TÜMÜ";
    private const string AuditModule = "Çalışma Planları";
    public const double MaxDailyOvertimeHours = 6.0;

    private static readonly string[] DayNames = { "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz" };
    private static readonly CultureInfo Tr = new("tr-TR");

    /// <summary>Planlanabilir vardiya / gün tipleri: kod → (pencere, normal saat, çalışılmayan gün mü).</summary>
    private static readonly Dictionary<string, (string Window, double RegularHours, bool IsOff)> ShiftTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["V1"] = ("08:00-16:00", 7.5, false),
        ["V2"] = ("16:00-24:00", 7.5, false),
        ["V3"] = ("00:00-08:00", 7.5, false),
        ["HT"] = ("Hafta Tatili", 0, true),
        ["Yİ"] = ("Yıllık İzin", 0, true),
        ["RP"] = ("Sağlık Raporu", 0, true)
    };

    /// <summary>
    /// 8 günlük döngü: 2 gece → 2 sabah → 2 akşam → 2 izin. Yön bilerek "gece → sabah → akşam" seçildi:
    /// her geçişte en az 24 saat ara kalır; akşamdan (biter 24:00) sonra iki gün izin gelir, ardından gece başlar.
    /// Haftada ortalama 5,25 iş günü × 7,5 saat ≈ 39 saat.
    /// </summary>
    private static readonly string[] Cycle = { "V3", "V3", "V1", "V1", "V2", "V2", "HT", "HT" };
    private static readonly DateTime CycleEpoch = new(2026, 1, 5);

    /// <summary>Çalışma vardiyalarının başlangıç saati (her biri 8 saat: 7,5 saat iş + mola).</summary>
    private static readonly Dictionary<string, int> ShiftStartHour = new() { ["V1"] = 8, ["V2"] = 16, ["V3"] = 0 };

    /// <summary>İki vardiya arasında en az dinlenme (4857 sayılı İş Kanunu uygulaması: 11 saat).</summary>
    public static readonly TimeSpan MinimumRest = TimeSpan.FromHours(11);

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;

    public EnterpriseWeeklyScheduleService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }

    public static IReadOnlyCollection<string> ShiftCodes => ShiftTypes.Keys;

    public static DateTime GetMonday(DateTime? date)
    {
        var d = (date ?? FactoryTime.Now).Date;
        int offset = ((int)d.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return d.AddDays(-offset);
    }

    public async Task<EnterpriseScheduleBoardViewModel> BuildBoardAsync(
        DateTime? weekStart, string? team = null, string? line = null, string? shiftCode = null, string? status = null,
        CancellationToken cancellationToken = default)
    {
        var monday = GetMonday(weekStart);
        var sunday = monday.AddDays(6);
        var firstDay = DateOnly.FromDateTime(monday);
        var lastDay = DateOnly.FromDateTime(sunday);

        var selectedTeam = Clean(team);
        var selectedLine = Clean(line);
        var selectedShift = Clean(shiftCode);
        var approvalStatus = string.IsNullOrWhiteSpace(status) ? "Onaylı" : status.Trim();

        var roster = await LoadRosterAsync(cancellationToken);
        if (selectedTeam != All)
            roster = roster.Where(x => string.Equals(x.Team, selectedTeam, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selectedLine != All)
            roster = roster.Where(x => string.Equals(x.Line, selectedLine, StringComparison.OrdinalIgnoreCase)).ToList();

        // Haftanın tüm değişiklikleri ve onaylı izinleri TEK sorguda (eskiden her personel için ayrı bağlantı açılıyordu).
        var overrides = (await _db.ShiftAssignmentOverrides.AsNoTracking()
            .Where(o => o.WorkDate >= firstDay && o.WorkDate <= lastDay)
            .ToListAsync(cancellationToken))
            .GroupBy(o => (o.WorkDate, o.EmployeeCode.Trim().ToUpperInvariant()))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.UpdatedAt).First());

        var leaves = await _db.LeaveRequestRecords.AsNoTracking()
            .Where(l => l.Status == LeaveStatus.Approved && l.StartDate <= lastDay && l.EndDate >= firstDay)
            .ToListAsync(cancellationToken);

        // Otomatik rotasyon önerisi: yalnızca tarihe ve personelin sicil koduna bağlıdır. Ekrandaki filtre,
        // listedeki sıra ya da yeni işe giren biri başkasının planını değiştirmez; haftalar kesintisiz devam eder.
        var rows = new List<EnterpriseScheduleRow>();

        foreach (var person in roster)
        {
            var codeKey = person.Code.Trim().ToUpperInvariant();

            var row = new EnterpriseScheduleRow
            {
                EmployeeCode = person.Code,
                EmployeeName = person.Name,
                PositionTitle = person.Role,
                TeamCode = person.Team,
                PrimaryLine = person.Line,
                ScheduleStatus = approvalStatus
            };

            // Hafta geçişinde de dinlenme kuralı geçerli olsun diye önceki günün (pazar) önerisi başlangıç noktasıdır.
            DateTime? previousShiftEnd = null;
            var previousDay = monday.AddDays(-1);
            var previousCode = CycleCode(previousDay, codeKey);
            if (ShiftStartHour.TryGetValue(previousCode, out var previousStart))
                previousShiftEnd = previousDay.AddHours(previousStart + 8);

            for (int d = 0; d < 7; d++)
            {
                var date = monday.AddDays(d);
                var day = DateOnly.FromDateTime(date);
                var suggested = CycleCode(date, codeKey);
                EnterpriseShiftSlot slot;

                if (overrides.TryGetValue((day, codeKey), out var ov))
                {
                    // 1) Elle yapılan değişiklik her şeyden önce gelir.
                    slot = Slot(date, d, ov.ShiftCode, ov.ShiftWindow, person.Line, ov.RegularHours, ov.OvertimeHours, ov.IsOffOrLeave);
                }
                else if (leaves.FirstOrDefault(l => string.Equals(l.Code.Trim(), person.Code.Trim(), StringComparison.OrdinalIgnoreCase)
                                                    && l.StartDate <= day && l.EndDate >= day) is { } leave)
                {
                    // 2) Onaylı izin: kişi o gün planlanmaz.
                    var code = leave.LeaveType.Contains("Rapor", StringComparison.OrdinalIgnoreCase) ? "RP" : "Yİ";
                    slot = Slot(date, d, code, leave.LeaveType, person.Line, 0, 0, isOff: true);
                }
                else if (suggested == "HT")
                {
                    slot = Slot(date, d, "HT", ShiftTypes["HT"].Window, person.Line, 0, 0, isOff: true);
                }
                else
                {
                    // 3) Rotasyon önerisi. Fazla mesai otomatik yazılmaz; yalnızca elle girilir.
                    // Elle yapılan bir değişiklik (ör. önceki gün akşam vardiyası) 11 saati ihlal ettirirse o gün dinlenme önerilir.
                    if (previousShiftEnd is { } end && date.AddHours(ShiftStartHour[suggested]) - end < MinimumRest)
                        slot = Slot(date, d, "HT", "Dinlenme (11 saat kuralı)", person.Line, 0, 0, isOff: true);
                    else
                        slot = Slot(date, d, suggested, ShiftTypes[suggested].Window, person.Line, ShiftTypes[suggested].RegularHours, 0, isOff: false);
                }

                if (!slot.IsRestDay && ShiftStartHour.TryGetValue(slot.ShiftCode, out var startHour))
                    previousShiftEnd = date.AddHours(startHour + 8 + slot.OvertimeHours);

                row.Days.Add(slot);
                if (!slot.IsRestDay)
                {
                    row.ActiveDays++;
                    row.RegularHoursTotal += slot.RegularHours;
                    row.OvertimeHoursTotal += slot.OvertimeHours;
                }
            }

            row.RegularHoursTotal = Math.Round(row.RegularHoursTotal, 1);
            row.OvertimeHoursTotal = Math.Round(row.OvertimeHoursTotal, 1);
            row.GrossPlannedHours = Math.Round(row.RegularHoursTotal + row.OvertimeHoursTotal, 1);

            if (selectedShift != All && !row.Days.Any(s => string.Equals(s.ShiftCode, selectedShift, StringComparison.OrdinalIgnoreCase)))
                continue;

            rows.Add(row);
        }

        var balances = rows
            .GroupBy(r => r.PrimaryLine)
            .OrderBy(g => g.Key)
            .Select(g => new EnterpriseLineBalanceSummary
            {
                LineCode = g.Key,
                AssignedHeadcount = g.Count(),
                TotalWeeklyHours = Math.Round(g.Sum(x => x.GrossPlannedHours), 1),
                TotalOvertimeHours = Math.Round(g.Sum(x => x.OvertimeHoursTotal), 1)
            })
            .ToList();

        return new EnterpriseScheduleBoardViewModel
        {
            WeekStartMonday = monday,
            WeekEndSunday = sunday,
            SelectedTeam = selectedTeam,
            SelectedLine = selectedLine,
            SelectedShiftCode = selectedShift,
            ApprovalStatus = approvalStatus,
            Rows = rows,
            LineBalances = balances,
            Headcount = rows.Count,
            TotalShiftSlots = rows.Sum(r => r.ActiveDays),
            TotalRegularHours = Math.Round(rows.Sum(r => r.RegularHoursTotal), 1),
            TotalOvertimeHours = Math.Round(rows.Sum(r => r.OvertimeHoursTotal), 1),
            TotalGrossHours = Math.Round(rows.Sum(r => r.GrossPlannedHours), 1)
        };
    }

    /// <summary>Bir personelin bir günkü vardiyasını elle belirler (aynı gün için varsa günceller).</summary>
    public async Task<ScheduleChangeResult> SaveOverrideAsync(DateOnly workDate, string? employeeCode, string? shiftCode,
        double overtimeHours, string? note, AuditActor actor, CancellationToken cancellationToken = default)
    {
        var code = (employeeCode ?? string.Empty).Trim().ToUpperInvariant();
        var employee = await _db.EmployeeRecords.AsNoTracking().FirstOrDefaultAsync(e => e.Code.ToUpper() == code && e.IsActive, cancellationToken);
        if (employee is null)
            return new(false, $"'{code}' sicilli aktif personel bulunamadı.");

        var today = _clock.FactoryToday();
        if (workDate < today.AddDays(-31) || workDate > today.AddDays(366))
            return new(false, "Vardiya değişikliği geçmiş 31 gün ile önümüzdeki 1 yıl arasındaki bir tarih için yapılabilir.");

        var normalizedShift = NormalizeShiftCode(shiftCode);
        if (normalizedShift is null)
            return new(false, $"Geçersiz vardiya kodu. Seçilebilecekler: {string.Join(", ", ShiftTypes.Keys)}.");

        if (double.IsNaN(overtimeHours) || overtimeHours < 0 || overtimeHours > MaxDailyOvertimeHours)
            return new(false, $"Fazla mesai 0 ile {MaxDailyOvertimeHours:0} saat arasında olmalıdır.");

        var (window, regular, isOff) = ShiftTypes[normalizedShift];
        var overtime = isOff ? 0 : Math.Round(overtimeHours * 2, MidpointRounding.AwayFromZero) / 2; // yarım saat adımı
        var cleanNote = string.IsNullOrWhiteSpace(note) ? window : note.Trim();
        if (cleanNote.Length > 200)
            cleanNote = cleanNote[..200];

        var record = await _db.ShiftAssignmentOverrides
            .FirstOrDefaultAsync(o => o.WorkDate == workDate && o.EmployeeCode == employee.Code);
        if (record is null)
        {
            record = new ShiftAssignmentOverrideRecord { WorkDate = workDate, EmployeeCode = employee.Code };
            _db.ShiftAssignmentOverrides.Add(record);
        }

        record.ShiftCode = normalizedShift;
        record.ShiftWindow = window;
        record.RegularHours = regular;
        record.OvertimeHours = overtime;
        record.IsOffOrLeave = isOff;
        record.Note = cleanNote;
        record.UpdatedBy = actor.DisplayName;
        record.UpdatedAt = _clock.UtcNowDateTime();

        _audit.Add(actor, AuditModule, "Günlük Vardiya / İzin Güncellendi",
            $"{workDate:dd.MM.yyyy} | {employee.Code} - {employee.FullName} → {normalizedShift} ({window}), FM: +{overtime.ToString("0.0", Tr)}s | Not: {cleanNote}");
        await _db.SaveChangesAsync(cancellationToken);

        return new(true, $"{workDate:dd.MM.yyyy} tarihi için {employee.FullName} → {normalizedShift} ({window}) kaydedildi.");
    }

    /// <summary>Döngüdeki öneri: (gün numarası + sicile bağlı sabit kayma) mod 8.</summary>
    private static string CycleCode(DateTime date, string employeeCode)
    {
        var offset = 0;
        foreach (var ch in employeeCode)
            offset = (offset * 31 + ch) % Cycle.Length; // string.GetHashCode her çalıştırmada değişir; bu sabit
        var dayNumber = (int)(date.Date - CycleEpoch).TotalDays;
        return Cycle[((dayNumber + offset) % Cycle.Length + Cycle.Length) % Cycle.Length];
    }

    public async Task<string> BuildCleanEnterpriseCsvAsync(DateTime? weekStart, string? team, string? line, string? shiftCode, string? status, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        var board = await BuildBoardAsync(weekStart, team, line, shiftCode, status, cancellationToken);
        var sb = new StringBuilder();
        static string H(double v) => v.ToString("0.0", Tr);

        sb.AppendLine($"Dönem;{board.WeekStartMonday:dd.MM.yyyy} - {board.WeekEndSunday:dd.MM.yyyy};Ekip;{CsvText.Cell(board.SelectedTeam)};Hat;{CsvText.Cell(board.SelectedLine)};Vardiya;{CsvText.Cell(board.SelectedShiftCode)};Durum;{CsvText.Cell(board.ApprovalStatus)}");
        sb.AppendLine("Sicil;Ad Soyad;Görev / Unvan;Ekip;Hat;Durum;Pzt;Sal;Çar;Per;Cum;Cmt;Paz;Çalışma Günü;Normal Saat;Fazla Mesai (sa);Toplam Planlı (sa)");

        foreach (var r in board.Rows)
        {
            sb.AppendLine(string.Join(';',
                new[] { r.EmployeeCode, r.EmployeeName, r.PositionTitle, r.TeamCode, r.PrimaryLine, r.ScheduleStatus }
                    .Concat(r.Days.Select(d => d.DisplayText)).Select(CsvText.Cell)
                    .Concat(new[] { r.ActiveDays.ToString(), H(r.RegularHoursTotal), H(r.OvertimeHoursTotal), H(r.GrossPlannedHours) })));
        }

        sb.AppendLine($"TOPLAM;{board.Headcount} Personel;;;;;;;;;;;;{board.TotalShiftSlots};{H(board.TotalRegularHours)};{H(board.TotalOvertimeHours)};{H(board.TotalGrossHours)}");

        _audit.Add(actor, AuditModule, "Haftalık Vardiya Çizelgesi CSV İndirildi",
            $"Dönem: {board.WeekStartMonday:dd.MM.yyyy}-{board.WeekEndSunday:dd.MM.yyyy} | Ekip: {board.SelectedTeam} | Hat: {board.SelectedLine} | Personel: {board.Headcount}");
        await _db.SaveChangesAsync(cancellationToken);

        return sb.ToString();
    }

    /// <summary>"yi", "izin", "rapor" gibi yazımları standart koda çevirir; bilinmeyen kod null.</summary>
    public static string? NormalizeShiftCode(string? shiftCode)
    {
        // Vardiya kodları Türkçe harf içerir (Yİ): burada tr-TR büyütme doğru olandır ("izin" → "İZİN").
        var c = (shiftCode ?? string.Empty).Trim().ToUpper(Tr);
        c = c switch
        {
            "YI" or "Yİ" or "İZİN" or "IZIN" or "İZIN" => "Yİ",
            "RAPOR" => "RP",
            _ => c
        };
        return ShiftTypes.ContainsKey(c) ? ShiftTypes.Keys.First(k => string.Equals(k, c, StringComparison.OrdinalIgnoreCase)) : null;
    }

    private async Task<List<(string Code, string Name, string Role, string Team, string Line)>> LoadRosterAsync(CancellationToken cancellationToken)
    {
        var employees = await _db.EmployeeRecords.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.Id).ToListAsync(cancellationToken);
        var teams = await _db.ShiftTeams.AsNoTracking().ToListAsync(cancellationToken);
        var defaultLine = (await ProductionLineCatalog.ActiveCodesAsync(_db, cancellationToken)).FirstOrDefault() ?? ProductionLineCatalog.FallbackLineCode;

        return employees.Select(e =>
        {
            // Personel kartında hat yok; ekibin atandığı hat kullanılır ("A Ekibi" ↔ "A Ekibi (Gündüz Montaj)").
            var team = teams.FirstOrDefault(t => string.Equals(t.Name, e.TeamName, StringComparison.OrdinalIgnoreCase))
                    ?? teams.FirstOrDefault(t => !string.IsNullOrWhiteSpace(e.TeamName) && t.Name.StartsWith(e.TeamName, StringComparison.OrdinalIgnoreCase));
            var line = team is not null && !string.IsNullOrWhiteSpace(team.LineAssigned) && !team.LineAssigned.Contains("Tüm", StringComparison.OrdinalIgnoreCase)
                ? ProductionLineCatalog.Normalize(team.LineAssigned)
                : defaultLine;
            return (e.Code, e.FullName, string.IsNullOrWhiteSpace(e.Role) ? "Personel" : e.Role,
                    string.IsNullOrWhiteSpace(e.TeamName) ? "-" : e.TeamName, line);
        }).ToList();
    }

    private static EnterpriseShiftSlot Slot(DateTime date, int dayIndex, string code, string window, string line,
        double regular, double overtime, bool isOff) => new()
    {
        Date = date,
        DayShort = DayNames[dayIndex],
        ShiftCode = code,
        ShiftWindow = window,
        DisplayText = isOff ? $"{code} ({window})"
                    : overtime > 0 ? $"{code} {window} (+{overtime.ToString("0.0", Tr)}s FM)"
                    : $"{code} {window}",
        LineCode = line,
        RegularHours = regular,
        OvertimeHours = overtime,
        IsRestDay = isOff
    };

    private static string Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("Tümü", StringComparison.OrdinalIgnoreCase)
            ? All : value.Trim();
}
