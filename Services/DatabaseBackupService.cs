using System.Text.Json;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services.Backup;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FabrikaVerimlilik.Services;

/// <summary>Son otomatik geri yükleme testi; yedek klasöründeki durum dosyasında saklanır.</summary>
public sealed record RestoreTestResult(DateTime RunUtc, bool Success, string FileName, string Detail, double Seconds);

public sealed record BackupStatus(RestoreTestResult? LastTest = null, RestoreTestResult? LastSuccessfulTest = null,
    string? Warning = null);

/// <summary>Kurumsal Kontrol Merkezi'ndeki yedek kartı.</summary>
public sealed record BackupOverview(bool AutomaticEnabled, bool CanBackup, DateTime? LastBackupUtc,
    DateTime? LastAutomaticUtc, bool RpoBreached, BackupStatus Status)
{
    /// <summary>RTO ancak başarılı bir geri yükleme testiyle "ölçülmüş" sayılır; insan adımları buna dahil değildir.</summary>
    public bool? RtoMet => Status.LastSuccessfulTest is { } test ? test.Seconds <= BackupOptions.RtoMinutes * 60 : null;
}

/// <summary>Veritabanı yedeği: elle (Kurumsal Kontrol Merkezi), otomatik (BackupWorker) ve geri yükleme testi.</summary>
public sealed class DatabaseBackupService
{
    private const string StatusFile = "backup-status.json";
    private static readonly AuditActor SystemActor = new("Sistem (yedekleme)", "Sistem");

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

    // Docker'da kalıcı bir volume'a yönlendirilebilir (Storage:BackupDirectory); varsayılan uygulama klasörü.
    private string BackupDirectory => _configuration["Storage:BackupDirectory"] is { Length: > 0 } configured
        ? configured
        : Path.Combine(_env.ContentRootPath, "Backups");

    /// <summary>SQLite her zaman; PostgreSQL yalnızca pg_dump kuruluysa yedeklenebilir.</summary>
    public bool CanBackup => _db.Database.IsSqlite() || PostgresTools.Find("pg_dump") is not null;

    public async Task<EnterpriseResult> CreateDatabaseBackupAsync(AuditActor actor)
    {
        if (!CanBackup)
            return EnterpriseResult.Fail(PostgresTools.Missing);

        try
        {
            var (path, warning) = await CreateFileAsync(automatic: false, CancellationToken.None);
            var fileName = Path.GetFileName(path);
            var sizeKb = new FileInfo(path).Length / 1024;
            AddAudit(actor, "Veritabanı Yedeği Alındı", $"{fileName} ({sizeKb} KB){(warning is null ? "" : " — " + warning)}");
            await _db.SaveChangesAsync();

            return EnterpriseResult.Ok($"Veritabanı yedeği alındı: Backups/{fileName} ({sizeKb} KB){(warning is null ? "" : ". " + warning)}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Veritabanı yedeği alınamadı.");
            return EnterpriseResult.Fail("Veritabanı yedeği alınamadı. Ayrıntılar uygulama loglarında.");
        }
    }

    /// <summary>Otomatik yedek + tutma politikası. Başarısızlık denetim izine yazılır ve yukarı fırlatılır.</summary>
    public async Task<string> CreateAutomaticBackupAsync(CancellationToken ct = default)
    {
        try
        {
            var options = BackupOptions.From(_configuration);
            var (path, warning) = await CreateFileAsync(automatic: true, ct);
            BackupFiles.Prune(BackupDirectory, options.RetentionHourly, options.RetentionDaily);
            if (warning is null && ReadStatus().Warning is null)
                return path;

            // Uzak kopya uyarısı: yalnızca durum değiştiğinde denetim izine yazılır (15 dakikada bir tekrar etmez).
            var status = ReadStatus();
            if (warning != status.Warning)
            {
                AddAudit(SystemActor, warning is null ? "Uzak Yedek Kopyası Düzeldi" : "Uzak Yedek Kopyası Başarısız",
                    warning ?? Path.GetFileName(path));
                await _db.SaveChangesAsync(ct);
                WriteStatus(status with { Warning = warning });
            }
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AddAudit(SystemActor, "Otomatik Yedek Başarısız", ex.GetType().Name);
            await _db.SaveChangesAsync(ct);
            throw;
        }
    }

    /// <summary>
    /// Yedeği önce geçici adla üretir ve doğrular, (ayarlıysa) şifreler, sonra asıl adına taşıyıp SHA-256 yazar.
    /// SQLite: "VACUUM INTO" WAL'daki son yazılanlar dahil tutarlı bir kopya verir (dosya kopyalamak kaçırırdı).
    /// </summary>
    private async Task<(string Path, string? Warning)> CreateFileAsync(bool automatic, CancellationToken ct)
    {
        var options = BackupOptions.From(_configuration);
        var directory = BackupDirectory;
        Directory.CreateDirectory(directory);

        var sqlite = _db.Database.IsSqlite();
        var encrypt = !string.IsNullOrEmpty(options.EncryptionKey);
        var name = BackupFiles.Name(_clock.UtcNowDateTime(), automatic, sqlite ? ".db" : ".dump")
                   + (encrypt ? BackupFiles.EncryptedSuffix : "");
        var target = Path.Combine(directory, name);
        var plain = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var sealedFile = plain + BackupFiles.EncryptedSuffix;

        try
        {
            string? rows = null;
            if (sqlite)
            {
                // Dosya yolu SQL parametresi olarak gönderilir ({0} => @p0), metne gömülmez.
                await _db.Database.ExecuteSqlRawAsync("VACUUM INTO {0}", [plain], ct);
                rows = JsonSerializer.Serialize(await InspectSqliteAsync(plain, ct));
            }
            else
            {
                var pgDump = PostgresTools.Find("pg_dump") ?? throw new InvalidOperationException(PostgresTools.Missing);
                rows = JsonSerializer.Serialize(
                    await PostgresTools.DumpWithRowCountsAsync(pgDump, PostgresConnection, plain, ct));
            }

            if (encrypt)
                BackupFiles.Encrypt(plain, sealedFile, options.EncryptionKey!);
            File.Move(encrypt ? sealedFile : plain, target);
            await File.WriteAllTextAsync(target + BackupFiles.RowsSuffix, rows, ct);
            BackupFiles.WriteHash(target);
        }
        finally
        {
            File.Delete(plain);
            File.Delete(sealedFile);
        }

        return (target, CopyToRemote(target, options));
    }

    private string PostgresConnection => _configuration.GetConnectionString("Postgres")!;

    private string? CopyToRemote(string backup, BackupOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RemoteDirectory))
            return null;
        try
        {
            Directory.CreateDirectory(options.RemoteDirectory);
            foreach (var suffix in new[] { "", BackupFiles.RowsSuffix, BackupFiles.HashSuffix })
            {
                if (File.Exists(backup + suffix))
                    File.Copy(backup + suffix, Path.Combine(options.RemoteDirectory, Path.GetFileName(backup) + suffix), overwrite: true);
            }
            BackupFiles.VerifyHash(Path.Combine(options.RemoteDirectory, Path.GetFileName(backup)));
            BackupFiles.Prune(options.RemoteDirectory, options.RetentionHourly, options.RetentionDaily);
            return null;
        }
        catch (Exception ex)
        {
            // Yerel yedek geçerlidir; uzak hedef erişilemezse yedekleme durmaz, uyarı gösterilir.
            _logger.LogError(ex, "Yedek uzak klasöre kopyalanamadı.");
            return "Uzak kopya alınamadı (ayrıntı uygulama loglarında).";
        }
    }

    /// <summary>Bütünlük kontrolü ve tablo başına satır sayısı; sorun varsa fırlatır.</summary>
    private static async Task<SortedDictionary<string, long>> InspectSqliteAsync(string path, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();

        command.CommandText = "PRAGMA integrity_check";
        if (await command.ExecuteScalarAsync(ct) as string is var integrity && integrity != "ok")
            throw new InvalidDataException($"PRAGMA integrity_check başarısız: {integrity}");

        var tables = new List<string>();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                tables.Add(reader.GetString(0));
        }

        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            command.CommandText = $"SELECT COUNT(*) FROM \"{table.Replace("\"", "\"\"")}\"";
            rows[table] = (long)(await command.ExecuteScalarAsync(ct))!;
        }
        return rows;
    }

    /// <summary>
    /// En yeni yedeği geçici bir yere açar ve doğrular: SHA-256, şifre çözme, integrity_check ve satır sayıları
    /// (yedek alınırken sayılanlarla aynı olmalı). Sonuç denetim izine ve durum dosyasına yazılır.
    /// Yedek yoksa null döner.
    /// </summary>
    public async Task<RestoreTestResult?> RunRestoreTestAsync(CancellationToken ct = default)
    {
        var latest = BackupFiles.List(BackupDirectory).FirstOrDefault();
        if (latest is null)
            return null;

        var name = Path.GetFileName(latest.Path);
        var started = _clock.GetTimestamp();
        var work = Directory.CreateTempSubdirectory("fv-restore-").FullName;
        bool success;
        string detail;
        try
        {
            var restored = Path.Combine(work, "restore");
            BackupFiles.Open(latest.Path, restored, BackupOptions.From(_configuration).EncryptionKey);
            SortedDictionary<string, long> rows;
            var check = "integrity_check ok";
            if (name.Contains(".dump", StringComparison.Ordinal))
            {
                var pgRestore = PostgresTools.Find("pg_restore")
                    ?? throw new InvalidOperationException("pg_restore PATH'te yok, geri yükleme denenemedi.");
                rows = await PostgresTools.RestoreToTemporaryAsync(pgRestore, PostgresConnection, restored, ct);
                check = "geçici veritabanına pg_restore ok";
            }
            else
            {
                rows = await InspectSqliteAsync(restored, ct);
            }
            var expected = JsonSerializer.Deserialize<SortedDictionary<string, long>>(
                await File.ReadAllTextAsync(latest.Path + BackupFiles.RowsSuffix, ct))!;
            var different = expected.Where(e => !rows.TryGetValue(e.Key, out var count) || count != e.Value)
                .Select(e => e.Key).ToList();
            if (different.Count > 0)
                throw new InvalidDataException($"Satır sayısı tutmuyor: {string.Join(", ", different)}");
            if (rows.FirstOrDefault(r => r.Key.EndsWith("SystemUsers", StringComparison.Ordinal)).Value == 0)
                throw new InvalidDataException("Geri yüklenen veritabanında hiç kullanıcı yok.");
            (success, detail) = (true, $"{check}, {rows.Count} tablo, {rows.Values.Sum()} satır.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Geri yükleme testi başarısız: {File}", name);
            (success, detail) = (false, ex.Message);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }

        var result = new RestoreTestResult(_clock.UtcNowDateTime(), success, name, detail,
            _clock.GetElapsedTime(started).TotalSeconds);
        AddAudit(SystemActor, success ? "Geri Yükleme Testi Başarılı" : "Geri Yükleme Testi Başarısız", $"{name}: {detail}");
        await _db.SaveChangesAsync(ct);
        var status = ReadStatus();
        WriteStatus(status with { LastTest = result, LastSuccessfulTest = success ? result : status.LastSuccessfulTest });
        return result;
    }

    public BackupOverview GetOverview()
    {
        var files = BackupFiles.List(BackupDirectory);
        var last = files.FirstOrDefault()?.CreatedUtc;
        return new BackupOverview(BackupOptions.AutomaticEnabled(_configuration), CanBackup, last,
            files.FirstOrDefault(f => f.Automatic)?.CreatedUtc,
            BackupFiles.RpoBreached(last, _clock.UtcNowDateTime()), ReadStatus());
    }

    private BackupStatus ReadStatus()
    {
        var path = Path.Combine(BackupDirectory, StatusFile);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<BackupStatus>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning(ex, "Yedek durum dosyası okunamadı.");
            return new();
        }
    }

    private void WriteStatus(BackupStatus status)
    {
        Directory.CreateDirectory(BackupDirectory);
        var path = Path.Combine(BackupDirectory, StatusFile);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(status));
        File.Move(path + ".new", path, overwrite: true);
    }

    private void AddAudit(AuditActor actor, string action, string detail) =>
        _audit.Add(actor, EnterpriseGovernanceService.AuditModule, action, detail);
}
