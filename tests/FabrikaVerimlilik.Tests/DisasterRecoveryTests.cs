using System.Security.Cryptography;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Services.Backup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

public sealed class DisasterRecoveryTests : IDisposable
{
    private const string Key = "test-yedek-anahtari";
    private readonly string _dir = Directory.CreateTempSubdirectory("fv-dr-").FullName;
    private readonly TestDatabase _database = new(createSchema: false);

    public void Dispose()
    {
        _database.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "FabrikaVerimlilik";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Testing";
    }

    private DatabaseBackupService Service(AppDbContext db, params (string Key, string Value)[] settings)
    {
        var values = settings.ToDictionary(s => s.Key, s => (string?)s.Value);
        values["Storage:BackupDirectory"] = Path.Combine(_dir, "yedek");
        return new DatabaseBackupService(db, new AuditTrail(db), new FakeEnvironment(),
            NullLogger<DatabaseBackupService>.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    [Fact]
    public void Retention_KeepsNewestOfLastHoursAndDays_AndNeverTouchesManualBackups()
    {
        var start = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
        // 4 gün boyunca 15 dakikada bir otomatik yedek + bir eski elle yedek.
        var files = Enumerable.Range(0, 4 * 96)
            .Select(i => new BackupFiles.BackupFile($"oto{i}", start.AddMinutes(-15 * i), Automatic: true))
            .Append(new BackupFiles.BackupFile("elle", start.AddDays(-30), Automatic: false))
            .ToList();

        var expired = BackupFiles.Expired(files, hourly: 3, daily: 3);
        var kept = files.Except(expired).Where(f => f.Automatic).Select(f => f.CreatedUtc).ToList();

        Assert.DoesNotContain(expired, f => !f.Automatic);
        Assert.Contains(start, kept);
        Assert.Contains(start.AddMinutes(-15), kept);   // 11:00 saatinin en yenisi (11:45)
        Assert.DoesNotContain(start.AddMinutes(-30), kept);
        Assert.Equal(3, kept.Select(t => t.ToFactoryLocal().Date).Distinct().Count());
        Assert.Equal(5, kept.Count); // 3 saatlik (ilki bugünün günlüğü) + önceki 2 gün
    }

    [Fact]
    public void Encryption_RoundTrips_AndRejectsWrongKeyOrTruncation()
    {
        var source = Path.Combine(_dir, "kaynak");
        var encrypted = Path.Combine(_dir, "sifreli");
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17); // birden çok parça
        File.WriteAllBytes(source, data);

        BackupFiles.Encrypt(source, encrypted, Key);
        BackupFiles.Decrypt(encrypted, Path.Combine(_dir, "acik"), Key);

        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_dir, "acik")));
        Assert.ThrowsAny<CryptographicException>(() => BackupFiles.Decrypt(encrypted, Path.Combine(_dir, "yanlis"), "baska"));

        using (var stream = File.OpenWrite(encrypted))
            stream.SetLength(20 + 5 + 16 + (1 << 20)); // yalnızca ilk parça kaldı
        Assert.ThrowsAny<IOException>(() => BackupFiles.Decrypt(encrypted, Path.Combine(_dir, "kesik"), Key));
    }

    [Fact]
    public void Sha256_AcceptsIntactBackup_AndRejectsCorruptedOrUnhashed()
    {
        var backup = Path.Combine(_dir, "a.db");
        File.WriteAllText(backup, "veri");
        Assert.Throws<InvalidDataException>(() => BackupFiles.Open(backup, Path.Combine(_dir, "hedef0"), null));

        BackupFiles.WriteHash(backup);
        BackupFiles.Open(backup, Path.Combine(_dir, "hedef1"), null);

        File.AppendAllText(backup, "bozuldu");
        Assert.Throws<InvalidDataException>(() => BackupFiles.Open(backup, Path.Combine(_dir, "hedef2"), null));
        Assert.False(File.Exists(Path.Combine(_dir, "hedef2")));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(14, false)]
    [InlineData(15, false)]
    [InlineData(16, true)]
    public void RpoStatus_IsBreachedOnlyWhenNewestBackupIsOlderThan15Minutes(int? ageMinutes, bool breached)
    {
        var now = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(breached, BackupFiles.RpoBreached(ageMinutes is { } age ? now.AddMinutes(-age) : null, now));
    }

    [Fact]
    public async Task RestoreTest_PassesForEncryptedBackup_WithRemoteCopy_AndFailsForCorruptedOne()
    {
        var remote = Path.Combine(_dir, "uzak");
        await using var db = _database.CreateContext();
        await DbInitializer.InitializeAsync(db, NullLogger.Instance, seedDemoOperations: true);
        var service = Service(db, ("Backup:EncryptionKey", Key), ("Backup:RemoteDirectory", remote));

        var backup = await service.CreateAutomaticBackupAsync();
        Assert.EndsWith(".db.enc", backup);
        BackupFiles.VerifyHash(Path.Combine(remote, Path.GetFileName(backup)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(backup)!, "*.tmp*"));

        var passed = await service.RunRestoreTestAsync();
        Assert.True(passed!.Success, passed.Detail);
        Assert.False(service.GetOverview().RpoBreached);
        Assert.True(service.GetOverview().RtoMet);

        File.AppendAllText(backup, "bozuldu");
        var failed = await service.RunRestoreTestAsync();
        Assert.False(failed!.Success);
        Assert.Contains("SHA-256", failed.Detail);
        var status = service.GetOverview().Status;
        Assert.False(status.LastTest!.Success);
        Assert.Equal(passed.RunUtc, status.LastSuccessfulTest!.RunUtc);
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action.StartsWith("Geri Yükleme Testi")));
    }

    [Theory]
    [InlineData("true", "false", true)]
    [InlineData("true", "true", false)] // herkese açık demo
    [InlineData("false", "false", false)]
    public void AutomaticBackup_IsOffByDefaultAndInPublicDemo(string enabled, string demo, bool expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Backup:Enabled"] = enabled,
            ["Demo:QuickLogin"] = demo
        }).Build();
        Assert.Equal(expected, BackupOptions.AutomaticEnabled(configuration));
    }
}
