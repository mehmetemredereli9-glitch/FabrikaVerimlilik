using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Veritabanı yedeği: Kurumsal Kontrol Merkezi ve mükerrer kapanış temizliği kullanır.</summary>
public sealed class DatabaseBackupService
{
    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<DatabaseBackupService> _logger;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;

    public DatabaseBackupService(AppDbContext db, AuditTrail audit, IWebHostEnvironment env,
        ILogger<DatabaseBackupService> logger, IConfiguration configuration, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _env = env;
        _logger = logger;
        _configuration = configuration;
        _clock = clock ?? TimeProvider.System;
    }


    /// <summary>
    /// SQLite'ın "VACUUM INTO" komutuyla tutarlı bir anlık kopya alır. Veritabanı WAL modunda
    /// çalıştığı için son yazılan veriler .db-wal dosyasında durabilir; dosyayı File.Copy ile
    /// kopyalamak bu verileri kaçırırdı. VACUUM INTO ise WAL'daki veriler dahil tam kopya üretir.
    /// </summary>
    public async Task<EnterpriseResult> CreateDatabaseBackupAsync(AuditActor actor)
    {
        if (!_db.Database.IsSqlite())
            return EnterpriseResult.Fail("Dosya tabanlı yedek yalnızca SQLite içindir. PostgreSQL yedeği pg_dump ile alınır (README → PostgreSQL).");

        try
        {
            // Docker'da kalıcı bir volume'a yönlendirilebilir (Storage:BackupDirectory); varsayılan uygulama klasörü.
            var backupDir = _configuration["Storage:BackupDirectory"] is { Length: > 0 } configured
                ? configured
                : Path.Combine(_env.ContentRootPath, "Backups");
            Directory.CreateDirectory(backupDir);

            var fileName = $"FabrikaVerimlilik_{_clock.FactoryNow():yyyyMMdd_HHmmss}.db";
            var targetPath = Path.Combine(backupDir, fileName);

            // Dosya yolu SQL parametresi olarak gönderilir ({0} => @p0), metne gömülmez.
            await _db.Database.ExecuteSqlRawAsync("VACUUM INTO {0}", targetPath);

            var sizeKb = new FileInfo(targetPath).Length / 1024;
            AddAudit(actor, "Veritabanı Yedeği Alındı", $"{fileName} ({sizeKb} KB)");
            await _db.SaveChangesAsync();

            return EnterpriseResult.Ok($"Veritabanı yedeği alındı: Backups/{fileName} ({sizeKb} KB)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Veritabanı yedeği alınamadı.");
            return EnterpriseResult.Fail("Veritabanı yedeği alınamadı. Ayrıntılar uygulama loglarında.");
        }
    }

    private void AddAudit(AuditActor actor, string action, string detail) =>
        _audit.Add(actor, EnterpriseGovernanceService.AuditModule, action, detail);
}
