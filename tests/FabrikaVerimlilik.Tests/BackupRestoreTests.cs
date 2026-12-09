using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Yedeğin yalnızca alınabildiğini değil, GERİ YÜKLENEBİLDİĞİNİ de gösterir: "Yedek Al" ile üretilen dosya
/// uygulamanın veritabanı olarak açılır; şema güncel, veri eksiksiz, bütünlük ve denetim zinciri sağlam olmalı.
/// </summary>
public sealed class BackupRestoreTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Yönetici (T-001)", "Admin");

    private readonly TestDatabase _database = new(createSchema: false);
    private readonly string _backupDir = Path.Combine(Path.GetTempPath(), $"fv-backup-{Guid.NewGuid():N}");

    public void Dispose()
    {
        _database.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_backupDir))
            Directory.Delete(_backupDir, recursive: true);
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

    [Fact]
    public async Task Backup_CanBeRestored_WithAllDataAndAnIntactAuditChain()
    {
        int users, closures, tasks;
        await using (var db = _database.CreateContext())
        {
            await DbInitializer.InitializeAsync(db, NullLogger.Instance, seedDemoOperations: true);
            new AuditTrail(db).Add(Actor, "Test", "Yedek Öncesi Kayıt", "zincire bağlı en az bir kayıt olsun");
            await db.SaveChangesAsync();
            users = await db.SystemUsers.CountAsync();
            closures = await db.ShiftClosures.CountAsync();
            tasks = await db.OperationTaskRecords.CountAsync();
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:BackupDirectory"] = _backupDir })
            .Build();
        await using (var db = _database.CreateContext())
        {
            var service = new EnterpriseGovernanceService(db, new AuditTrail(db), new FakeEnvironment(),
                NullLogger<EnterpriseGovernanceService>.Instance, config);
            var result = await service.CreateDatabaseBackupAsync(Actor);
            Assert.True(result.Success, result.Message);
        }

        // Geri yükleme: yedek dosyası uygulamanın veritabanı olarak açılır.
        var backupFile = Assert.Single(Directory.GetFiles(_backupDir, "*.db"));
        await using var restored = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={backupFile};Pooling=False").Options);

        Assert.Empty(await restored.Database.GetPendingMigrationsAsync());
        Assert.Equal("ok", (await restored.Database.SqlQueryRaw<string>("SELECT integrity_check AS \"Value\" FROM pragma_integrity_check").ToListAsync()).Single());
        Assert.Equal(users, await restored.SystemUsers.CountAsync());
        Assert.Equal(closures, await restored.ShiftClosures.CountAsync());
        Assert.Equal(tasks, await restored.OperationTaskRecords.CountAsync());
        Assert.True((await AuditChain.VerifyAsync(restored)).IsIntact);
    }
}
