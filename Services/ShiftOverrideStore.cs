using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace FabrikaVerimlilik.Services
{
    public sealed class ShiftAssignmentOverride
    {
        public string ShiftCode { get; set; } = "V1"; // V1, V2, V3, HT, YI, RP
        public string ShiftWindow { get; set; } = "08:00-16:00";
        public double RegularHours { get; set; } = 7.5;
        public double OvertimeHours { get; set; } = 0.0;
        public bool IsOffOrLeave { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    public sealed class ShiftOverrideStore
    {
        private readonly string _dbPath;

        public ShiftOverrideStore(string contentRootPath)
        {
            _dbPath = Path.Combine(contentRootPath, "FabrikaVerimlilik.db");
        }

        public void EnsureTable()
        {
            if (!File.Exists(_dbPath)) return;
            using var conn = new SqliteConnection("Data Source=" + _dbPath);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ShiftAssignmentOverrides (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    WorkDate TEXT NOT NULL,
    EmployeeCode TEXT NOT NULL,
    ShiftCode TEXT NOT NULL,
    ShiftWindow TEXT NOT NULL,
    RegularHours REAL NOT NULL,
    OvertimeHours REAL NOT NULL,
    IsOffOrLeave INTEGER NOT NULL,
    Note TEXT NOT NULL,
    UpdatedBy TEXT NOT NULL,
    UpdatedAt TEXT NOT NULL,
    UNIQUE(WorkDate, EmployeeCode)
);
";
            cmd.ExecuteNonQuery();
        }

        public Dictionary<(DateTime Date, string EmployeeCode), ShiftAssignmentOverride> LoadAll()
        {
            EnsureTable();
            var dict = new Dictionary<(DateTime, string), ShiftAssignmentOverride>();
            if (!File.Exists(_dbPath)) return dict;

            using var conn = new SqliteConnection("Data Source=" + _dbPath);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT WorkDate, EmployeeCode, ShiftCode, ShiftWindow, RegularHours, OvertimeHours, IsOffOrLeave, Note FROM ShiftAssignmentOverrides;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!DateTime.TryParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    continue;

                var empCode = reader.GetString(1).Trim();
                dict[(dt.Date, empCode)] = new ShiftAssignmentOverride
                {
                    ShiftCode = reader.GetString(2),
                    ShiftWindow = reader.GetString(3),
                    RegularHours = Convert.ToDouble(reader.GetValue(4), CultureInfo.InvariantCulture),
                    OvertimeHours = Convert.ToDouble(reader.GetValue(5), CultureInfo.InvariantCulture),
                    IsOffOrLeave = !reader.IsDBNull(6) && reader.GetInt32(6) == 1,
                    Note = reader.IsDBNull(7) ? string.Empty : reader.GetString(7)
                };
            }
            return dict;
        }

        public void UpsertOverride(DateTime workDate, string employeeCode, string shiftCode, double overtimeHours, string note, string actor)
        {
            EnsureTable();
            if (!File.Exists(_dbPath)) return;

            var code = (shiftCode ?? "V1").Trim().ToUpperInvariant();
            string window;
            double regularHours;
            bool isOff;

            switch (code)
            {
                case "V2":
                    window = "16:00-24:00";
                    regularHours = 7.5;
                    isOff = false;
                    break;
                case "V3":
                    window = "00:00-08:00";
                    regularHours = 7.5;
                    isOff = false;
                    break;
                case "HT":
                    code = "HT";
                    window = "Hafta Tatili";
                    regularHours = 0.0;
                    isOff = true;
                    break;
                case "YI":
                case "İZİN":
                case "IZIN":
                    code = "Yİ";
                    window = "Yıllık İzin";
                    regularHours = 0.0;
                    isOff = true;
                    break;
                case "RP":
                case "RAPOR":
                    code = "RP";
                    window = "Sağlık Raporu";
                    regularHours = 0.0;
                    isOff = true;
                    break;
                default:
                    code = "V1";
                    window = "08:00-16:00";
                    regularHours = 7.5;
                    isOff = false;
                    break;
            }

            double ot = isOff ? 0.0 : Math.Max(0.0, Math.Round(overtimeHours, 1));
            string cleanNote = string.IsNullOrWhiteSpace(note) ? window : note.Trim();
            string dateStr = workDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string nowStr = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            string user = string.IsNullOrWhiteSpace(actor) ? "Selin Doğan (SF-301)" : actor.Trim();

            using var conn = new SqliteConnection("Data Source=" + _dbPath);
            conn.Open();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
INSERT INTO ShiftAssignmentOverrides (WorkDate, EmployeeCode, ShiftCode, ShiftWindow, RegularHours, OvertimeHours, IsOffOrLeave, Note, UpdatedBy, UpdatedAt)
VALUES (@workDate, @empCode, @shiftCode, @window, @regHours, @otHours, @isOff, @note, @user, @now)
ON CONFLICT(WorkDate, EmployeeCode) DO UPDATE SET
    ShiftCode = excluded.ShiftCode,
    ShiftWindow = excluded.ShiftWindow,
    RegularHours = excluded.RegularHours,
    OvertimeHours = excluded.OvertimeHours,
    IsOffOrLeave = excluded.IsOffOrLeave,
    Note = excluded.Note,
    UpdatedBy = excluded.UpdatedBy,
    UpdatedAt = excluded.UpdatedAt;
";
                cmd.Parameters.AddWithValue("@workDate", dateStr);
                cmd.Parameters.AddWithValue("@empCode", employeeCode.Trim());
                cmd.Parameters.AddWithValue("@shiftCode", code);
                cmd.Parameters.AddWithValue("@window", window);
                cmd.Parameters.AddWithValue("@regHours", regularHours);
                cmd.Parameters.AddWithValue("@otHours", ot);
                cmd.Parameters.AddWithValue("@isOff", isOff ? 1 : 0);
                cmd.Parameters.AddWithValue("@note", cleanNote);
                cmd.Parameters.AddWithValue("@user", user);
                cmd.Parameters.AddWithValue("@now", nowStr);
                cmd.ExecuteNonQuery();
            }

            try
            {
                using var logCmd = conn.CreateCommand();
                logCmd.CommandText = @"
INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail)
VALUES (@createdAt, @userName, @role, @module, @action, @detail);
";
                logCmd.Parameters.AddWithValue("@createdAt", nowStr);
                logCmd.Parameters.AddWithValue("@userName", user);
                logCmd.Parameters.AddWithValue("@role", "Vardiya & İK Planlama");
                logCmd.Parameters.AddWithValue("@module", "Çalışma Planları");
                logCmd.Parameters.AddWithValue("@action", "Günlük Vardiya / İzin Güncellendi");
                logCmd.Parameters.AddWithValue("@detail", $"{workDate:dd.MM.yyyy} | {employeeCode.Trim()} -> {code} ({window}), Mesai: +{ot:0.0}s | Not: {cleanNote}");
                logCmd.ExecuteNonQuery();
            }
            catch
            {
                // Denetim logu yazilamazsa islem basarisiz sayilmaz
            }
        }
    }
}