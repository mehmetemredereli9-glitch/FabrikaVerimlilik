using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FabrikaVerimlilik.Services
{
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

    public sealed class EnterpriseWeeklyScheduleService
    {
        private readonly string _dbPath;
        private static readonly string[] DayNames = { "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz" };
        private static readonly (string Code, string Window)[] ShiftDefs =
        {
            ("V1", "08:00-16:00"),
            ("V2", "16:00-24:00"),
            ("V3", "00:00-08:00")
        };

        public EnterpriseWeeklyScheduleService(string contentRootPath)
        {
            _dbPath = Path.Combine(contentRootPath, "FabrikaVerimlilik.db");
        }

        public static DateTime GetMonday(DateTime? date)
        {
            var d = (date ?? DateTime.Today).Date;
            int offset = ((int)d.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            return d.AddDays(-offset);
        }

        public EnterpriseScheduleBoardViewModel BuildBoard(
            DateTime? weekStart,
            string? team = null,
            string? line = null,
            string? shiftCode = null,
            string? status = null)
        {
            var monday = GetMonday(weekStart);
            var sunday = monday.AddDays(6);

            var selectedTeam = string.IsNullOrWhiteSpace(team) ? "TÜMÜ" : team.Trim();
            var selectedLine = string.IsNullOrWhiteSpace(line) ? "TÜMÜ" : line.Trim();
            var selectedShift = string.IsNullOrWhiteSpace(shiftCode) ? "TÜMÜ" : shiftCode.Trim();
            var approvalStatus = string.IsNullOrWhiteSpace(status) ? "Onaylı" : status.Trim();

            var roster = LoadRoster();

            if (!string.Equals(selectedTeam, "TÜMÜ", StringComparison.OrdinalIgnoreCase))
                roster = roster.Where(x => string.Equals(x.Team, selectedTeam, StringComparison.OrdinalIgnoreCase)).ToList();

            if (!string.Equals(selectedLine, "TÜMÜ", StringComparison.OrdinalIgnoreCase))
                roster = roster.Where(x => string.Equals(x.Line, selectedLine, StringComparison.OrdinalIgnoreCase)).ToList();

            int weekSeed = Math.Abs((monday - new DateTime(2026, 1, 5)).Days / 7);
            var rows = new List<EnterpriseScheduleRow>();

            for (int i = 0; i < roster.Count; i++)
            {
                var person = roster[i];
                int restDayIdx = (i + weekSeed) % 7;
                int shiftOffset = (i + weekSeed) % ShiftDefs.Length;

                var row = new EnterpriseScheduleRow
                {
                    EmployeeCode = person.Code,
                    EmployeeName = person.Name,
                    PositionTitle = person.Role,
                    TeamCode = person.Team,
                    PrimaryLine = person.Line,
                    ScheduleStatus = approvalStatus
                };

                var overrideStore = new ShiftOverrideStore(Path.GetDirectoryName(_dbPath) ?? Directory.GetCurrentDirectory());
            var overrides = overrideStore.LoadAll();

            for (int d = 0; d < 7; d++)
            {
                    var currentDate = monday.AddDays(d);
                if (overrides.TryGetValue((currentDate.Date, person.Code.Trim()), out var ov))
                {
                    row.Days.Add(new EnterpriseShiftSlot
                    {
                        Date = currentDate,
                        DayShort = DayNames[d],
                        ShiftCode = ov.ShiftCode,
                        ShiftWindow = ov.ShiftWindow,
                        DisplayText = ov.IsOffOrLeave
                            ? $"{ov.ShiftCode} ({ov.ShiftWindow})"
                            : (ov.OvertimeHours > 0 ? $"{ov.ShiftCode} {ov.ShiftWindow} (+{ov.OvertimeHours:0.0}s FM)" : $"{ov.ShiftCode} {ov.ShiftWindow}"),
                        LineCode = person.Line,
                        RegularHours = ov.RegularHours,
                        OvertimeHours = ov.OvertimeHours,
                        IsRestDay = ov.IsOffOrLeave
                    });

                    if (!ov.IsOffOrLeave)
                    {
                        row.ActiveDays++;
                        row.RegularHoursTotal += ov.RegularHours;
                        row.OvertimeHoursTotal += ov.OvertimeHours;
                    }
                    continue;
                }

                bool isRest = d == restDayIdx;

                    if (isRest)
                    {
                        row.Days.Add(new EnterpriseShiftSlot
                        {
                            Date = currentDate,
                            DayShort = DayNames[d],
                            ShiftCode = "HT",
                            ShiftWindow = "Hafta Tatili",
                            DisplayText = "HT (Tatil)",
                            LineCode = person.Line,
                            RegularHours = 0,
                            OvertimeHours = 0,
                            IsRestDay = true
                        });
                        continue;
                    }

                    // 2 gunde bir vardiya rotasyonu (V1 -> V2 -> V3)
                    var def = ShiftDefs[(shiftOffset + (d / 2)) % ShiftDefs.Length];
                    double regHours = 7.5;
                    // Hafta sonu (Cmt/Paz) calismalari veya 40 saat uzeri planli mesai
                    double otHours = (d >= 5 || row.RegularHoursTotal >= 37.5) ? 1.0 : 0.0;

                    row.Days.Add(new EnterpriseShiftSlot
                    {
                        Date = currentDate,
                        DayShort = DayNames[d],
                        ShiftCode = def.Code,
                        ShiftWindow = def.Window,
                        DisplayText = otHours > 0 ? $"{def.Code} {def.Window} (+{otHours:0.0}s FM)" : $"{def.Code} {def.Window}",
                        LineCode = person.Line,
                        RegularHours = regHours,
                        OvertimeHours = otHours,
                        IsRestDay = false
                    });

                    row.ActiveDays++;
                    row.RegularHoursTotal += regHours;
                    row.OvertimeHoursTotal += otHours;
                }

                row.RegularHoursTotal = Math.Round(row.RegularHoursTotal, 1);
                row.OvertimeHoursTotal = Math.Round(row.OvertimeHoursTotal, 1);
                row.GrossPlannedHours = Math.Round(row.RegularHoursTotal + row.OvertimeHoursTotal, 1);

                if (!string.Equals(selectedShift, "TÜMÜ", StringComparison.OrdinalIgnoreCase))
                {
                    bool hasShift = row.Days.Any(s => string.Equals(s.ShiftCode, selectedShift, StringComparison.OrdinalIgnoreCase));
                    if (!hasShift) continue;
                }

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

        public string BuildCleanEnterpriseCsv(
            DateTime? weekStart,
            string? team = null,
            string? line = null,
            string? shiftCode = null,
            string? status = null,
            string? actor = null)
        {
            var board = BuildBoard(weekStart, team, line, shiftCode, status);
            var sb = new StringBuilder();

            // Her alan kendi sutununda: Excel'de metin tasmalari olmadan temiz tablo
            sb.AppendLine($"Dönem;{board.WeekStartMonday:dd.MM.yyyy} - {board.WeekEndSunday:dd.MM.yyyy};Ekip;{board.SelectedTeam};Hat;{board.SelectedLine};Vardiya;{board.SelectedShiftCode};Durum;{board.ApprovalStatus}");
            sb.AppendLine("Sicil;Ad Soyad;Görev / Unvan;Ekip;Hat;Durum;Pzt;Sal;Çar;Per;Cum;Cmt;Paz;Çalışma Günü;Normal Saat;Fazla Mesai (sa);Toplam Planlı (sa)");

            foreach (var r in board.Rows)
            {
                var dayCells = r.Days.Select(d => d.DisplayText);
                sb.AppendLine(
                    $"{r.EmployeeCode};{r.EmployeeName};{r.PositionTitle};{r.TeamCode};{r.PrimaryLine};{r.ScheduleStatus};" +
                    $"{string.Join(";", dayCells)};" +
                    $"{r.ActiveDays};{r.RegularHoursTotal.ToString("0.0", CultureInfo.InvariantCulture)};" +
                    $"{r.OvertimeHoursTotal.ToString("0.0", CultureInfo.InvariantCulture)};{r.GrossPlannedHours.ToString("0.0", CultureInfo.InvariantCulture)}"
                );
            }

            sb.AppendLine(
                $"TOPLAM;{board.Headcount} Personel;;;;;" +
                $";;;;;;;" +
                $"{board.TotalShiftSlots};{board.TotalRegularHours.ToString("0.0", CultureInfo.InvariantCulture)};" +
                $"{board.TotalOvertimeHours.ToString("0.0", CultureInfo.InvariantCulture)};{board.TotalGrossHours.ToString("0.0", CultureInfo.InvariantCulture)}"
            );

            TryLogAudit(
                string.IsNullOrWhiteSpace(actor) ? "Selin Doğan (SF-301)" : actor,
                "Çalışma Planları",
                "Kurumsal Haftalık Vardiya Çizelgesi Dışa Aktarıldı",
                $"Dönem: {board.WeekStartMonday:dd.MM.yyyy}-{board.WeekEndSunday:dd.MM.yyyy} | Ekip: {board.SelectedTeam} | Hat: {board.SelectedLine} | Personel: {board.Headcount} | Normal: {board.TotalRegularHours:0.0}s | FM: {board.TotalOvertimeHours:0.0}s");

            return sb.ToString();
        }

        private List<(string Code, string Name, string Role, string Team, string Line)> LoadRoster()
        {
            var items = new List<(string Code, string Name, string Role, string Team, string Line)>();

            if (File.Exists(_dbPath))
            {
                try
                {
                    using var conn = new SqliteConnection("Data Source=" + _dbPath);
                    conn.Open();
                    using var tblCmd = conn.CreateCommand();
                    tblCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='EmployeeRecords';";
                    if (tblCmd.ExecuteScalar() != null)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "SELECT EmployeeCode, FullName, RoleTitle, ShiftTeam, AssignedLine FROM EmployeeRecords ORDER BY Id ASC;";
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            items.Add((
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
                    // Varsayilan kurumsal kadro kullanilir
                }
            }

            if (items.Count == 0)
            {
                items.AddRange(new[]
                {
                    ("OP-101", "Mehmet Kaya", "Kıdemli Montaj Operatörü", "A Ekibi", "HAT-01"),
                    ("OP-102", "Emre Demir", "CNC & Hat Operatörü", "A Ekibi", "HAT-01"),
                    ("SUB-04", "Arda Şahin", "Hat Operatörü", "A Ekibi", "HAT-02"),
                    ("MH-202", "Zeynep Koç", "Vardiya Üretim Mühendisi", "B Ekibi", "HAT-01"),
                    ("MH-205", "Caner Yılmaz", "Süreç & Duruş Mühendisi", "B Ekibi", "HAT-02"),
                    ("SF-301", "Selin Doğan", "Fabrika Müdürü / İK", "C Ekibi", "HAT-01")
                });
            }

            return items;
        }

        private void TryLogAudit(string userName, string module, string action, string detail)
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
                // Log yazim hatasi indirme akisini engellemez
            }
        }
    }
}