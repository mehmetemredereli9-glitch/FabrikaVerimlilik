using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Denetim izi hash zinciri: kayıtlar uygulama dışından (doğrudan SQL ile) değiştirilir ya da silinirse
/// doğrulama ilk bozuk kaydı bulmalı.
/// </summary>
public class AuditChainTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Admin (T-001)", "Admin");
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private async Task WriteAsync(params string[] actions)
    {
        // Gerçek kullanımdaki gibi: her işlem kendi SaveChanges'i ile.
        foreach (var action in actions)
        {
            await using var db = _database.CreateContext();
            new AuditTrail(db).Add(Actor, "Test", action, $"{action} ayrıntısı");
            await db.SaveChangesAsync();
        }
    }

    private async Task<AuditChainReport> VerifyAsync()
    {
        await using var db = _database.CreateContext();
        return await AuditChain.VerifyAsync(db);
    }

    private async Task<List<AuditLogRecord>> ReadAllAsync()
    {
        await using var db = _database.CreateContext();
        return await db.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
    }

    [Fact]
    public async Task UntouchedLog_IsIntact_AndEachRecordLinksToPrevious()
    {
        await WriteAsync("A", "B", "C");

        var report = await VerifyAsync();
        var records = await ReadAllAsync();

        Assert.True(report.IsIntact);
        Assert.Equal(3, report.CheckedCount);
        Assert.All(records, r => Assert.Equal(64, r.ChainHash.Length)); // SHA-256, hex
        Assert.Equal(records.Count, records.Select(r => r.ChainHash).Distinct().Count());
    }

    [Fact]
    public async Task SeveralRecordsInOneSave_AreChainedInOrder()
    {
        await using (var db = _database.CreateContext())
        {
            var audit = new AuditTrail(db);
            audit.Add(Actor, "Test", "Bir", "1");
            audit.Add(Actor, "Test", "İki", "2");
            audit.Add(Actor, "Test", "Üç", "3");
            db.SaveChanges(); // senkron yol da zincirlemeli
        }

        Assert.True((await VerifyAsync()).IsIntact);
    }

    [Fact]
    public async Task BlankingAHashToHideAnEdit_IsDetected()
    {
        // Özeti boşaltılan kayıt "eski kayıt" sayılıp atlanmamalı: zincir başladıktan sonra boş özet = kırılma.
        await WriteAsync("A", "B", "C");
        var target = (await ReadAllAsync())[2];

        await using (var db = _database.CreateContext())
            await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Detail = 'değişti', ChainHash = '' WHERE Id = {0}", target.Id);

        var report = await VerifyAsync();
        Assert.False(report.IsIntact);
        Assert.Equal(target.Id, report.FirstBrokenId);
    }

    [Fact]
    public async Task EditingARecordDirectlyInDatabase_IsDetected()
    {
        await WriteAsync("A", "B", "C");
        var target = (await ReadAllAsync())[1];

        await using (var db = _database.CreateContext())
            await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Detail = 'izini sil' WHERE Id = {0}", target.Id);

        var report = await VerifyAsync();
        Assert.False(report.IsIntact);
        Assert.Equal(target.Id, report.FirstBrokenId);
    }

    [Fact]
    public async Task DeletingARecordFromTheMiddle_IsDetected()
    {
        await WriteAsync("A", "B", "C");
        var records = await ReadAllAsync();

        await using (var db = _database.CreateContext())
            await db.Database.ExecuteSqlRawAsync("DELETE FROM AuditLogs WHERE Id = {0}", records[1].Id);

        // Silinen kaydın ardındaki kayıt, artık var olmayan bir özete bağlı.
        Assert.Equal(records[2].Id, (await VerifyAsync()).FirstBrokenId);
    }

    [Fact]
    public async Task LegacyRecordsWithoutHash_AreReported_ButDoNotBreakTheChain()
    {
        await using (var db = _database.CreateContext())
        {
            // Zincir özelliğinden önce yazılmış eski kayıt: ChainHash boş (SQL ile, kaydetme kancası olmadan).
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail, ChainHash) VALUES ('2026-11-01 10:00:00', 'eski', '-', 'Test', 'Eski', '-', '')");
        }
        await WriteAsync("Yeni-1", "Yeni-2");

        var report = await VerifyAsync();
        Assert.True(report.IsIntact);
        Assert.Equal(1, report.UnchainedCount);
        Assert.Equal(2, report.CheckedCount);
    }
}
