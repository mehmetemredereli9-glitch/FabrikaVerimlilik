using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// "ConsolidateSchema" migration'ından ÖNCE oluşturulmuş veritabanlarını yeni düzene taşıyan
/// tek seferlik köprü.
///
/// Sorun: Eski sürümde bazı tablolar (AuditLogs, SystemUsers, ShiftClosures...) migration ile
/// değil, uygulama açılışında elle yazılmış SQL ile yaratılıyordu. ConsolidateSchema bu tabloları
/// migration'a aldı. Eski bir veritabanında migration doğrudan çalışırsa "tablo zaten var" hatası
/// verir.
///
/// Çözüm (baseline): Eski veritabanı tanınır, eksik tablo/kolonlar tamamlanır, bozuk tarih
/// biçimleri düzeltilir ve ConsolidateSchema "uygulandı" olarak işaretlenir. Sonraki tüm şema
/// değişiklikleri normal migration'larla yapılır.
///
/// Yeni kurulumlarda (boş veritabanı) bu sınıf hiçbir şey yapmaz.
/// </summary>
public static class LegacyDatabaseUpgrader
{
    private const string BaselineMigrationSuffix = "_ConsolidateSchema";

    public static void UpgradeIfNeeded(AppDbContext db, ILogger logger)
    {
        if (!db.Database.IsSqlite())
            return; // köprü yalnızca eski SQLite dosyaları içindir

        var allMigrations = db.Database.GetMigrations().ToList();
        var baseline = allMigrations.FirstOrDefault(m => m.EndsWith(BaselineMigrationSuffix, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                "ConsolidateSchema migration'ı bulunamadı. Proje klasöründe şu komutu çalıştırın: " +
                "dotnet ef migrations add ConsolidateSchema");

        // Eski sürümde AuditLogs her zaman migration dışında yaratılırdı. Tablo yoksa ya yepyeni
        // bir veritabanıdır ya da hiç kullanılmamıştır: köprüye gerek yok, migration'lar halleder.
        if (!TableExists(db, "AuditLogs"))
            return;

        var applied = db.Database.GetAppliedMigrations().ToList();
        if (applied.Contains(baseline))
            return; // zaten yeni düzende

        logger.LogWarning("Migration öncesi oluşturulmuş veritabanı bulundu; tek seferlik geçiş yapılıyor.");

        var baselineIndex = allMigrations.IndexOf(baseline);

        // 1) Migration geçmişi olan bir veritabanında, baseline'dan önceki eksik migration'lar
        //    normal şekilde uygulanır (atlanmaz).
        if (applied.Count > 0 && baselineIndex > 0)
        {
            var previous = allMigrations[baselineIndex - 1];
            if (!applied.Contains(previous))
                db.GetService<IMigrator>().Migrate(previous);
        }

        using var transaction = db.Database.BeginTransaction();

        // 2) Migration dışında yaratılmış tablolar eksikse tamamlanır.
        foreach (var sql in LegacyTables)
            db.Database.ExecuteSqlRaw(sql);

        // 3) Sonradan eklenen kolonlar eksikse eklenir.
        foreach (var (table, column, alterSql) in LegacyColumns)
        {
            if (!ColumnExists(db, table, column))
                db.Database.ExecuteSqlRaw(alterSql);
        }

        // 4) "01.12.2026 22:49:09" biçimindeki tarihler EF'in okuyabildiği "2026-12-01 22:49:09" biçimine çevrilir.
        var fixedAudit = db.Database.ExecuteSqlRaw(NormalizeDateSql("AuditLogs", "CreatedAt"));
        var fixedOverrides = db.Database.ExecuteSqlRaw(NormalizeDateSql("ShiftAssignmentOverrides", "UpdatedAt"));
        logger.LogInformation("Tarih biçimi düzeltildi: AuditLogs {Audit} kayıt, ShiftAssignmentOverrides {Overrides} kayıt.",
            fixedAudit, fixedOverrides);

        // 5) Baseline ve öncesindeki migration'lar "uygulandı" olarak işaretlenir.
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS ""__EFMigrationsHistory"" (
                ""MigrationId"" TEXT NOT NULL CONSTRAINT ""PK___EFMigrationsHistory"" PRIMARY KEY,
                ""ProductVersion"" TEXT NOT NULL
            );");

        var productVersion = ProductInfo.GetVersion();
        var nowApplied = db.Database.GetAppliedMigrations().ToHashSet();
        foreach (var migration in allMigrations.Take(baselineIndex + 1).Where(m => !nowApplied.Contains(m)))
        {
            db.Database.ExecuteSql(
                $"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({migration}, {productVersion})");
        }

        transaction.Commit();

        // 6) Mükerrer kapanış yoksa benzersiz index oluşturulur (varsa Vardiya Kapanış ekranından temizlenebilir).
        DatabaseMaintenance.EnsureShiftClosureUniqueIndexAsync(db).GetAwaiter().GetResult(); // açılış adımı senkron

        logger.LogInformation("Veritabanı geçişi tamamlandı; {Migration} uygulandı olarak işaretlendi.", baseline);
    }

    // ----------------------------------------------------------------------------------
    // Eski sürümün elle yarattığı tablolar (yalnızca yoksa yaratılır)
    // ----------------------------------------------------------------------------------

    private static readonly string[] LegacyTables =
    {
        @"CREATE TABLE IF NOT EXISTS AuditLogs (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            CreatedAt TEXT NOT NULL,
            UserName TEXT NOT NULL,
            Role TEXT NOT NULL,
            Module TEXT NOT NULL,
            Action TEXT NOT NULL,
            Detail TEXT NOT NULL,
            ChainHash TEXT NOT NULL DEFAULT ''
        );",
        @"CREATE TABLE IF NOT EXISTS ShiftClosures (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            ShiftCode TEXT NOT NULL,
            ShiftName TEXT NOT NULL,
            LineCode TEXT NOT NULL,
            ClosedAt TEXT NOT NULL,
            ClosedBy TEXT NOT NULL,
            PlannedUnits INTEGER NOT NULL,
            ProducedUnits INTEGER NOT NULL,
            ScrapUnits INTEGER NOT NULL,
            DowntimeMinutes INTEGER NOT NULL,
            OeeScore REAL NOT NULL,
            IsLocked INTEGER NOT NULL,
            Notes TEXT NOT NULL
        );",
        @"CREATE TABLE IF NOT EXISTS SystemUsers (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            UserName TEXT NOT NULL UNIQUE,
            FullName TEXT NOT NULL,
            RoleCode TEXT NOT NULL,
            RoleLabel TEXT NOT NULL,
            PasswordHash TEXT NOT NULL,
            IsActive INTEGER NOT NULL DEFAULT 1,
            FailedLoginCount INTEGER NOT NULL DEFAULT 0,
            LockoutEndUtc TEXT NULL,
            MustChangePassword INTEGER NOT NULL DEFAULT 1,
            PasswordChangedAtUtc TEXT NULL
        );",
        @"CREATE TABLE IF NOT EXISTS ActionItems (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Code TEXT NOT NULL,
            LineCode TEXT NOT NULL,
            ShiftCode TEXT NOT NULL,
            RootCauseCategory TEXT NOT NULL,
            Title TEXT NOT NULL,
            AssigneeName TEXT NOT NULL,
            AssigneeRole TEXT NOT NULL,
            DueDate TEXT NOT NULL,
            Status TEXT NOT NULL,
            EstimatedCostTry REAL NOT NULL,
            CreatedAt TEXT NOT NULL,
            CreatedBy TEXT NOT NULL DEFAULT '',
            ClosedAt TEXT NULL,
            ClosedBy TEXT NULL
        );",
        @"CREATE TABLE IF NOT EXISTS ShiftHandovers (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            OutgoingShiftCode TEXT NOT NULL,
            IncomingShiftCode TEXT NOT NULL,
            LineCode TEXT NOT NULL,
            HandoverBy TEXT NOT NULL,
            AcknowledgedBy TEXT NOT NULL,
            IsAcknowledged INTEGER NOT NULL,
            AcknowledgedAt TEXT NULL,
            OpenIssuesSummary TEXT NOT NULL,
            StockAndSafetyNotes TEXT NOT NULL,
            CreatedAt TEXT NOT NULL
        );",
        @"CREATE TABLE IF NOT EXISTS ThresholdRules (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            MetricName TEXT NOT NULL UNIQUE,
            ThresholdValue REAL NOT NULL,
            HourlyDowntimeCostTry REAL NOT NULL,
            UnitScrapCostTry REAL NOT NULL,
            IsActive INTEGER NOT NULL,
            UpdatedAt TEXT NOT NULL
        );",
        @"CREATE TABLE IF NOT EXISTS ShiftAssignmentOverrides (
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
        );"
    };

    // ----------------------------------------------------------------------------------
    // Eski sürümde sonradan eklenen kolonlar (tablo, kolon, eklenecekse çalışacak SQL).
    // SQL metinleri sabittir, dışarıdan girdi almaz.
    // ----------------------------------------------------------------------------------

    private static readonly (string Table, string Column, string Sql)[] LegacyColumns =
    {
        ("AuditLogs", "ChainHash", "ALTER TABLE AuditLogs ADD COLUMN ChainHash TEXT NOT NULL DEFAULT '';"),
        ("SystemUsers", "FailedLoginCount", "ALTER TABLE SystemUsers ADD COLUMN FailedLoginCount INTEGER NOT NULL DEFAULT 0;"),
        ("SystemUsers", "LockoutEndUtc", "ALTER TABLE SystemUsers ADD COLUMN LockoutEndUtc TEXT NULL;"),
        ("SystemUsers", "MustChangePassword", "ALTER TABLE SystemUsers ADD COLUMN MustChangePassword INTEGER NOT NULL DEFAULT 1;"),
        ("SystemUsers", "PasswordChangedAtUtc", "ALTER TABLE SystemUsers ADD COLUMN PasswordChangedAtUtc TEXT NULL;"),
        ("ActionItems", "CreatedBy", "ALTER TABLE ActionItems ADD COLUMN CreatedBy TEXT NOT NULL DEFAULT '';"),
        ("ActionItems", "ClosedAt", "ALTER TABLE ActionItems ADD COLUMN ClosedAt TEXT NULL;"),
        ("ActionItems", "ClosedBy", "ALTER TABLE ActionItems ADD COLUMN ClosedBy TEXT NULL;")
    };

    /// <summary>"gg.aa.yyyy ss:dd:ss" → "yyyy-aa-gg ss:dd:ss". Tablo ve kolon adları yukarıdaki sabitlerden gelir.</summary>
    private static string NormalizeDateSql(string table, string column) => table switch
    {
        "AuditLogs" =>
            "UPDATE AuditLogs SET CreatedAt = substr(CreatedAt, 7, 4) || '-' || substr(CreatedAt, 4, 2) || '-' || substr(CreatedAt, 1, 2) || substr(CreatedAt, 11) " +
            "WHERE CreatedAt LIKE '__.__.____%';",
        "ShiftAssignmentOverrides" =>
            "UPDATE ShiftAssignmentOverrides SET UpdatedAt = substr(UpdatedAt, 7, 4) || '-' || substr(UpdatedAt, 4, 2) || '-' || substr(UpdatedAt, 1, 2) || substr(UpdatedAt, 11) " +
            "WHERE UpdatedAt LIKE '__.__.____%';",
        _ => throw new ArgumentOutOfRangeException(nameof(table), $"{table}.{column} için tarih düzeltmesi tanımlı değil.")
    };

    private static bool TableExists(AppDbContext db, string table) =>
        db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = {table}")
            .AsEnumerable().Single() > 0;

    private static bool ColumnExists(AppDbContext db, string table, string column) =>
        db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM pragma_table_info({table}) WHERE name = {column}")
            .AsEnumerable().Single() > 0;
}
