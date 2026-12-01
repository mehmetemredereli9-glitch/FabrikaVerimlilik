using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FabrikaVerimlilik.Services
{
    public sealed class AuditChainVerificationResult
    {
        public int TotalRecords { get; set; }
        public int VerifiedRecords { get; set; }
        public bool IsIntact { get; set; }
        public string SummaryMessage { get; set; } = string.Empty;
    }

    public sealed class EnterpriseReliabilityService
    {
        private readonly string _dbPath;
        private readonly string _backupDir;

        public EnterpriseReliabilityService(string contentRootPath)
        {
            _dbPath = Path.Combine(contentRootPath, "FabrikaVerimlilik.db");
            _backupDir = Path.Combine(contentRootPath, "Backups");
        }

        private SqliteConnection OpenHardenedConnection()
        {
            Directory.CreateDirectory(_backupDir);
            var conn = new SqliteConnection("Data Source=" + _dbPath);
            conn.Open();

            using var pragma = conn.CreateCommand();
            pragma.CommandText = @"
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 5000;
PRAGMA foreign_keys = ON;
";
            pragma.ExecuteNonQuery();
            return conn;
        }

        public void HardenDatabaseAndEnsureIntegrityChain()
        {
            if (!File.Exists(_dbPath)) return;

            using var conn = OpenHardenedConnection();

            if (TableExists(conn, "AuditLogs"))
            {
                if (!ColumnExists(conn, "AuditLogs", "ChainHash"))
                {
                    using var addHash = conn.CreateCommand();
                    addHash.CommandText = "ALTER TABLE AuditLogs ADD COLUMN ChainHash TEXT NOT NULL DEFAULT '';";
                    addHash.ExecuteNonQuery();
                }

                RecomputeAllAuditHashes(conn);
            }
        }

        public AuditChainVerificationResult VerifyAuditChain()
        {
            var result = new AuditChainVerificationResult { IsIntact = true };
            if (!File.Exists(_dbPath))
            {
                result.SummaryMessage = "Veritabanı dosyası bulunamadı.";
                return result;
            }

            using var conn = OpenHardenedConnection();
            if (!TableExists(conn, "AuditLogs") || !ColumnExists(conn, "AuditLogs", "ChainHash"))
            {
                result.SummaryMessage = "Denetim zinciri sütunu henüz oluşturulmamış.";
                return result;
            }

            string prevHash = "GENESIS";
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, CreatedAt, UserName, Role, Module, Action, Detail, ChainHash FROM AuditLogs ORDER BY Id ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.TotalRecords++;
                var id = reader.GetInt32(0);
                var createdAt = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var userName = reader.IsDBNull(2) ? "" : reader.GetString(2);
                var role = reader.IsDBNull(3) ? "" : reader.GetString(3);
                var module = reader.IsDBNull(4) ? "" : reader.GetString(4);
                var action = reader.IsDBNull(5) ? "" : reader.GetString(5);
                var detail = reader.IsDBNull(6) ? "" : reader.GetString(6);
                var storedHash = reader.IsDBNull(7) ? "" : reader.GetString(7);

                var expectedHash = ComputeHash(prevHash, id, createdAt, userName, role, module, action, detail);
                if (!string.Equals(storedHash, expectedHash, StringComparison.Ordinal))
                {
                    result.IsIntact = false;
                }
                else
                {
                    result.VerifiedRecords++;
                }

                prevHash = string.IsNullOrWhiteSpace(storedHash) ? expectedHash : storedHash;
            }

            result.SummaryMessage = result.IsIntact
                ? $"Denetim zinciri sağlam: {result.VerifiedRecords}/{result.TotalRecords} kayıt SHA-256 ile doğrulandı."
                : $"Uyarı: {result.TotalRecords - result.VerifiedRecords} kayıtta bütünlük farkı tespit edildi.";

            return result;
        }

        public string CreateSafeBackupWithVerification(string actor)
        {
            if (!File.Exists(_dbPath))
                throw new FileNotFoundException("Veritabanı dosyası bulunamadı.", _dbPath);

            Directory.CreateDirectory(_backupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var backupFile = $"FabrikaVerimlilik_10X_{stamp}.db";
            var backupFullPath = Path.Combine(_backupDir, backupFile);

            using (var srcConn = OpenHardenedConnection())
            {
                using var dstConn = new SqliteConnection("Data Source=" + backupFullPath);
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);
            }

            using var conn = OpenHardenedConnection();
            AppendChainedAuditLog(
                conn,
                string.IsNullOrWhiteSpace(actor) ? "Selin Doğan (SF-301)" : actor.Trim(),
                "Sistem Güvenliği",
                "Çevrimiçi Tutarlı SQLite Yedeği Alındı",
                $"WAL tutarlı yedek oluşturuldu: Backups/{backupFile}");

            return backupFile;
        }

        public void AppendChainedAuditLog(SqliteConnection conn, string userName, string module, string action, string detail)
        {
            if (!TableExists(conn, "AuditLogs")) return;
            if (!ColumnExists(conn, "AuditLogs", "ChainHash"))
            {
                using var addCol = conn.CreateCommand();
                addCol.CommandText = "ALTER TABLE AuditLogs ADD COLUMN ChainHash TEXT NOT NULL DEFAULT '';";
                addCol.ExecuteNonQuery();
            }

            string prevHash = "GENESIS";
            using (var lastCmd = conn.CreateCommand())
            {
                lastCmd.CommandText = "SELECT ChainHash FROM AuditLogs ORDER BY Id DESC LIMIT 1;";
                var lastObj = lastCmd.ExecuteScalar();
                if (lastObj != null && lastObj != DBNull.Value)
                {
                    var s = Convert.ToString(lastObj, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(s)) prevHash = s;
                }
            }

            var createdAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            var role = "Kurumsal Yetkili";

            long newId;
            using (var ins = conn.CreateCommand())
            {
                ins.CommandText = @"
INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail, ChainHash)
VALUES (@createdAt, @userName, @role, @module, @action, @detail, '');
SELECT last_insert_rowid();
";
                ins.Parameters.AddWithValue("@createdAt", createdAt);
                ins.Parameters.AddWithValue("@userName", userName);
                ins.Parameters.AddWithValue("@role", role);
                ins.Parameters.AddWithValue("@module", module);
                ins.Parameters.AddWithValue("@action", action);
                ins.Parameters.AddWithValue("@detail", detail);
                newId = Convert.ToInt64(ins.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
            }

            var hash = ComputeHash(prevHash, (int)newId, createdAt, userName, role, module, action, detail);
            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE AuditLogs SET ChainHash = @h WHERE Id = @id;";
            upd.Parameters.AddWithValue("@h", hash);
            upd.Parameters.AddWithValue("@id", newId);
            upd.ExecuteNonQuery();
        }

        private static void RecomputeAllAuditHashes(SqliteConnection conn)
        {
            var rows = new List<(int Id, string CreatedAt, string UserName, string Role, string Module, string Action, string Detail)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, CreatedAt, UserName, Role, Module, Action, Detail FROM AuditLogs ORDER BY Id ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((
                        reader.GetInt32(0),
                        reader.IsDBNull(1) ? "" : reader.GetString(1),
                        reader.IsDBNull(2) ? "" : reader.GetString(2),
                        reader.IsDBNull(3) ? "" : reader.GetString(3),
                        reader.IsDBNull(4) ? "" : reader.GetString(4),
                        reader.IsDBNull(5) ? "" : reader.GetString(5),
                        reader.IsDBNull(6) ? "" : reader.GetString(6)
                    ));
                }
            }

            string prevHash = "GENESIS";
            foreach (var r in rows)
            {
                var h = ComputeHash(prevHash, r.Id, r.CreatedAt, r.UserName, r.Role, r.Module, r.Action, r.Detail);
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE AuditLogs SET ChainHash = @h WHERE Id = @id;";
                upd.Parameters.AddWithValue("@h", h);
                upd.Parameters.AddWithValue("@id", r.Id);
                upd.ExecuteNonQuery();
                prevHash = h;
            }
        }

        private static string ComputeHash(string prevHash, int id, string createdAt, string userName, string role, string module, string action, string detail)
        {
            var raw = $"{prevHash}|{id}|{createdAt}|{userName}|{role}|{module}|{action}|{detail}";
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(bytes);
        }

        private static bool TableExists(SqliteConnection conn, string tableName)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name;";
            cmd.Parameters.AddWithValue("@name", tableName);
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture) > 0;
        }

        private static bool ColumnExists(SqliteConnection conn, string tableName, string columnName)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info({tableName});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(1) && string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}