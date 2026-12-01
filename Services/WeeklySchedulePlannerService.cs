using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FabrikaVerimlilik.Services
{
    public sealed class WeeklyShiftDaySlot
    {
        public DateTime Date { get; set; }
        public string DayLabel { get; set; } = string.Empty; // Pzt, Sal, Çar, Per, Cum, Cmt, Paz
        public string ShiftCode { get; set; } = "08:00-16:00"; // V1 (08-16), V2 (16-24), V3 (00-08), İZİN
        public string LineCode { get; set; } = "HAT-01";
        public double PlannedHours { get; set; }
        public bool IsOffOrLeave { get; set; }
    }

    public sealed class WeeklyEmployeeScheduleRow
    {
        public string EmployeeCode { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public string RoleTitle { get; set; } = string.Empty;
        public string TeamName { get; set; } = "A Ekibi";
        public string DefaultLine { get; set; } = "HAT-01";
        public List<WeeklyShiftDaySlot> Days { get; set; } = new();
        public double TotalPlannedHours { get; set; }
        public double OvertimeHours { get; set; }
        public int WorkingDaysCount { get; set; }
    }

    public sealed class WeeklyScheduleBoardViewModel
    {
        public DateTime WeekStartMonday { get; set; }
        public DateTime WeekEndSunday { get; set; }
        public string SelectedTeam { get; set; } = "TÜMÜ";
        public string SelectedLine { get; set; } = "TÜMÜ";
        public List<WeeklyEmployeeScheduleRow> Rows { get; set; } = new();
        public int TotalPersonnelCount { get; set; }
        public int TotalShiftAssignments { get; set; }
        public double TotalPlannedHoursAll { get; set; }
        public double TotalOvertimeHoursAll { get; set; }
    }

    public sealed class WeeklySchedulePlannerService
    {
        private readonly string _dbPath;
        private static readonly string[] DayShortNames = { "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz" };
        private static readonly string[] ShiftCycle = { "08:00-16:00 (V1)", "16:00-24:00 (V2)", "00:00-08:00 (V3)" };

        public WeeklySchedulePlannerService(string contentRootPath)
        {
            _dbPath = Path.Combine(contentRootPath, "FabrikaVerimlilik.db");
        }

        public static DateTime NormalizeToMonday(DateTime? inputDate)
        {
            var d = (inputDate ?? DateTime.Today).Date;
            int diff = ((int)d.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            return d.AddDays(-diff);
        }

        public WeeklyScheduleBoardViewModel BuildWeeklyBoard(DateTime? weekStart, string? teamFilter = null, string? lineFilter = null)
        {
            var monday = NormalizeToMonday(weekStart);
            var sunday = monday.AddDays(6);

            var employees = LoadEmployeesOrDefault();
            var team = string.IsNullOrWhiteSpace(teamFilter) ? "TÜMÜ" : teamFilter.Trim();
            var line = string.IsNullOrWhiteSpace(lineFilter) ? "TÜMÜ" : lineFilter.Trim();

            if (!string.Equals(team, "TÜMÜ", StringComparison.OrdinalIgnoreCase))
                employees = employees.Where(e => string.Equals(e.TeamName, team, StringComparison.OrdinalIgnoreCase)).ToList();

            if (!string.Equals(line, "TÜMÜ", StringComparison.OrdinalIgnoreCase))
                employees = employees.Where(e => string.Equals(e.DefaultLine, line, StringComparison.OrdinalIgnoreCase)).ToList();

            var rows = new List<WeeklyEmployeeScheduleRow>();
            int weekIndex = (monday - new DateTime(2026, 1, 5)).Days / 7;

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                var row = new WeeklyEmployeeScheduleRow
                {
                    EmployeeCode = emp.Code,
                    EmployeeName = emp.Name,
                    RoleTitle = emp.Role,
                    TeamName = emp.TeamName,
                    DefaultLine = emp.DefaultLine
                };

                // Haftalik 7 gun (Pzt-Paz) rotasyon matrisi: 6 gun calisma (7.5 saat/gun), 1 gun hafta tatili
                int offDayIndex = (i + Math.Abs(weekIndex)) % 7;
                int baseShiftIndex = (i + Math.Abs(weekIndex)) % ShiftCycle.Length;

                for (int d = 0; d < 7; d++)
                {
                    var currentDate = monday.AddDays(d);
                    bool isOff = d == offDayIndex;
                    string shiftLabel = isOff ? "HAFTA TATİLİ" : ShiftCycle[(baseShiftIndex + (d / 2)) % ShiftCycle.Length];
                    double hours = isOff ? 0.0 : 7.5;

                    row.Days.Add(new WeeklyShiftDaySlot
                    {
                        Date = currentDate,
                        DayLabel = DayShortNames[d],
                        ShiftCode = shiftLabel,
                        LineCode = emp.DefaultLine,
                        PlannedHours = hours,
                        IsOffOrLeave = isOff
                    });

                    if (!isOff)
                    {
                        row.WorkingDaysCount++;
                        row.TotalPlannedHours += hours;
                    }
                }

                // Standart 40 saat uzeri planli mesai hesaplama
                row.OvertimeHours = Math.Round(Math.Max(0.0, row.TotalPlannedHours - 40.0), 1);
                rows.Add(row);
            }

            return new WeeklyScheduleBoardViewModel
            {
                WeekStartMonday = monday,
                WeekEndSunday = sunday,
                SelectedTeam = team,
                SelectedLine = line,
                Rows = rows,
                TotalPersonnelCount = rows.Count,
                TotalShiftAssignments = rows.Sum(r => r.WorkingDaysCount),
                TotalPlannedHoursAll = Math.Round(rows.Sum(r => r.TotalPlannedHours), 1),
                TotalOvertimeHoursAll = Math.Round(rows.Sum(r => r.OvertimeHours), 1)
            };
        }

        public string BuildWeeklyCsv(DateTime? weekStart, string? teamFilter = null, string? lineFilter = null, string? actor = null)
        {
            var board = BuildWeeklyBoard(weekStart, teamFilter, lineFilter);
            var sb = new StringBuilder();
            sb.AppendLine($"Haftalık Çalışma Çizelgesi;{board.WeekStartMonday:dd.MM.yyyy} - {board.WeekEndSunday:dd.MM.yyyy};Ekip:{board.SelectedTeam};Hat:{board.SelectedLine}");
            sb.AppendLine("Sicil;Ad Soyad;Görev;Ekip;Hat;Pzt;Sal;Çar;Per;Cum;Cmt;Paz;Çalışma Günü;Planlanan Saat;Fazla Mesai (sa)");

            foreach (var r in board.Rows)
            {
                var dayCells = r.Days.Select(d => d.IsOffOrLeave ? "TATİL" : $"{d.ShiftCode} ({d.PlannedHours.ToString("0.0", CultureInfo.InvariantCulture)}s)");
                sb.AppendLine($"{r.EmployeeCode};{r.EmployeeName};{r.RoleTitle};{r.TeamName};{r.DefaultLine};{string.Join(";", dayCells)};{r.WorkingDaysCount};{r.TotalPlannedHours.ToString("0.0", CultureInfo.InvariantCulture)};{r.OvertimeHours.ToString("0.0", CultureInfo.InvariantCulture)}");
            }

            sb.AppendLine($"TOPLAM;Personel:{board.TotalPersonnelCount};Vardiya Ataması:{board.TotalShiftAssignments};;;;;;;;{board.TotalPlannedHoursAll.ToString("0.0", CultureInfo.InvariantCulture)};{board.TotalOvertimeHoursAll.ToString("0.0", CultureInfo.InvariantCulture)}");

            TryWriteAuditLog(
                string.IsNullOrWhiteSpace(actor) ? "Selin Doğan (SF-301)" : actor,
                "Çalışma Planları",
                "Haftalık Vardiya Çizelgesi İndirildi",
                $"Dönem: {board.WeekStartMonday:dd.MM.yyyy} - {board.WeekEndSunday:dd.MM.yyyy} | Aktif Personel: {board.TotalPersonnelCount} | Vardiya Ataması: {board.TotalShiftAssignments} | Toplam Saat: {board.TotalPlannedHoursAll:0.0}s");

            return sb.ToString();
        }

        private List<(string Code, string Name, string Role, string TeamName, string DefaultLine)> LoadEmployeesOrDefault()
        {
            var list = new List<(string Code, string Name, string Role, string TeamName, string DefaultLine)>();

            if (File.Exists(_dbPath))
            {
                try
                {
                    using var conn = new SqliteConnection("Data Source=" + _dbPath);
                    conn.Open();
                    using var check = conn.CreateCommand();
                    check.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='EmployeeRecords';";
                    var exists = check.ExecuteScalar() != null;
                    if (exists)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "SELECT EmployeeCode, FullName, RoleTitle, ShiftTeam, AssignedLine FROM EmployeeRecords ORDER BY Id ASC;";
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            list.Add((
                                reader.IsDBNull(0) ? "PR-00" : reader.GetString(0),
                                reader.IsDBNull(1) ? "Personel" : reader.GetString(1),
                                reader.IsDBNull(2) ? "Operatör" : reader.GetString(2),
                                reader.IsDBNull(3) ? "A Ekibi" : reader.GetString(3),
                                reader.IsDBNull(4) ? "HAT-01" : reader.GetString(4)
                            ));
                        }
                    }
                }
                catch
                {
                    // Geri donus olarak asagidaki kurumsal varsayilan kadro kullanilir
                }
            }

            if (list.Count == 0)
            {
                list.AddRange(new[]
                {
                    ("OP-101", "Mehmet Kaya", "Montaj Operatörü", "A Ekibi", "HAT-01"),
                    ("OP-102", "Emre Demir", "CNC / Hat Operatörü", "A Ekibi", "HAT-01"),
                    ("SUB-04", "Arda Şahin", "Hat Operatörü", "A Ekibi", "HAT-02"),
                    ("MH-202", "Zeynep Koç", "Vardiya Mühendisi", "B Ekibi", "HAT-01"),
                    ("MH-205", "Caner Yılmaz", "Üretim Süreç Mühendisi", "B Ekibi", "HAT-02"),
                    ("SF-301", "Selin Doğan", "Fabrika Müdürü / İK", "C Ekibi", "HAT-01")
                });
            }

            return list;
        }

        private void TryWriteAuditLog(string userName, string module, string action, string detail)
        {
            if (!File.Exists(_dbPath)) return;
            try
            {
                using var conn = new SqliteConnection("Data Source=" + _dbPath);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail)
VALUES (@createdAt, @userName, @role, @module, @action, @detail);
";
                cmd.Parameters.AddWithValue("@createdAt", DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@userName", userName);
                cmd.Parameters.AddWithValue("@role", "Fabrika Müdürü / İK");
                cmd.Parameters.AddWithValue("@module", module);
                cmd.Parameters.AddWithValue("@action", action);
                cmd.Parameters.AddWithValue("@detail", detail);
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Audit log yazimi ana indirme akisini bloklamaz
            }
        }
    }
}