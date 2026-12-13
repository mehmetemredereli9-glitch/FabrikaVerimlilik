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
                "INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail, ChainHash, UserKey) VALUES ('2026-11-01 10:00:00', 'eski', '-', 'Test', 'Eski', '-', '', 'eski')");
        }
        await WriteAsync("Yeni-1", "Yeni-2");

        var report = await VerifyAsync();
        Assert.True(report.IsIntact);
        Assert.Equal(1, report.UnchainedCount);
        Assert.Equal(2, report.CheckedCount);
    }

    // ------------------------------------------------------------------
    // Çapa: zincirin kendi başına yakalayamadığı kuyruktan silme ve zinciri yeniden yazma
    // ------------------------------------------------------------------

    private async Task<AuditAnchor> AnchorAsync()
    {
        await using var db = _database.CreateContext();
        return (await AuditChain.LatestAnchorAsync(db))!;
    }

    private async Task<AuditAnchorCheck> CheckAsync(string hash)
    {
        await using var db = _database.CreateContext();
        return await AuditChain.CheckAnchorAsync(db, hash);
    }

    [Fact]
    public async Task Anchor_IsTheLastLink_AndStaysFoundAsTheLogGrows()
    {
        await WriteAsync("A", "B");
        var anchor = await AnchorAsync();
        Assert.Equal((await ReadAllAsync()).Last().ChainHash, anchor.Hash);

        await WriteAsync("C", "D");

        var check = await CheckAsync(anchor.Hash[..16].ToLowerInvariant()); // kısaltılmış, küçük harf çıktı da kabul
        Assert.True(check.Found);
        Assert.Equal(anchor.Id, check.AnchorId);
        Assert.Equal(2, check.RecordsAfter);
    }

    [Fact]
    public async Task DeletingTheTail_PassesTheChainCheck_ButNotTheAnchorCheck()
    {
        await WriteAsync("A", "B", "C");
        var anchor = await AnchorAsync();

        await using (var db = _database.CreateContext())
            await db.Database.ExecuteSqlRawAsync("DELETE FROM AuditLogs WHERE Id = {0}", anchor.Id);

        Assert.True((await VerifyAsync()).IsIntact);           // zincir tek başına fark etmez...
        Assert.False((await CheckAsync(anchor.Hash)).Found);   // ...dışarıda saklanan çapa eder
    }

    [Fact]
    public async Task RewritingTheWholeChain_IsCaughtByTheAnchor()
    {
        await WriteAsync("A", "B", "C");
        var anchor = await AnchorAsync();

        // Saldırgan bir kaydı değiştirip tüm özetleri baştan hesaplıyor: zincir yine "sağlam" görünür.
        await using (var db = _database.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Detail = 'değiştirildi', ChainHash = ''");
            await AuditChain.RebuildIfUnchainedAsync(db, "saldırı");
        }

        Assert.True((await VerifyAsync()).IsIntact);
        Assert.False((await CheckAsync(anchor.Hash)).Found);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABC123")] // 12 karakterden kısa: rastgele eşleşmeye açık, reddedilir
    public async Task TooShortAnchor_IsNotAccepted(string hash)
    {
        await WriteAsync("A");
        Assert.False((await CheckAsync(hash)).Found);
    }
}
