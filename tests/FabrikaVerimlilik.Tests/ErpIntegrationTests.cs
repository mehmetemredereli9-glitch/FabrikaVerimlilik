using System.Net;
using System.Text.Json;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// ERP entegrasyonu kuralları: kapanış ile aynı işlemde kuyruğa yazılan üretim teyidi (outbox), iş emrine bağlama ve
/// ilerleme, ERP'den gelen iş emrinin sürüm kuralları, gönderimde yeniden deneme / sıralama / başarısız mesaj,
/// HTTP sözleşmesi (başlıklar, yanıt kodları), sağlık kontrolü ve canlı bildirimler. ERP'nin kendisi yerine sahte
/// istemci kullanılır; HTTP uçları Integration/WorkOrderApiTests'te.
/// </summary>
public class ErpIntegrationTests : IDisposable
{
    private static readonly AuditActor Engineer = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private static readonly DateOnly Day = new(2026, 12, 8);

    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero));
    private readonly ErpOptions _options = new() { Enabled = true, PlantCode = "FV-TEST", BatchSize = 50 };

    public ErpIntegrationTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.AddRange(
            new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true },
            new ProductionLine { Code = "HAT-02", Name = "HAT-02", IsActive = true });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private AppDbContext Context(bool outbox = true) => _database.CreateContext(
        new ErpOutboxInterceptor(Options.Create(new ErpOptions { Enabled = outbox, PlantCode = _options.PlantCode }), _clock));

    private async Task<ShiftClosureResult> CloseAsync(int shiftNo = 1, int produced = 440, int scrap = 5, bool outbox = true, string line = "HAT-02")
    {
        await using var db = Context(outbox);
        var revision = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.LineCode == line && c.ShiftDate == Day && c.ShiftNo == shiftNo)
            .Select(c => (int?)c.Revision).FirstOrDefaultAsync();
        return await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
            .CloseShiftAsync(new CloseShiftRequest(null, null, line, 480, produced, scrap, 30, null, Day, shiftNo, revision), Engineer);
    }

    private async Task<List<ErpOutboxMessage>> OutboxAsync()
    {
        await using var db = _database.CreateContext();
        return await db.ErpOutbox.OrderBy(m => m.Id).ToListAsync();
    }

    private static JsonElement Payload(ErpOutboxMessage m) => JsonDocument.Parse(m.Payload).RootElement;

    private async Task AddOrderAsync(string no, string line, int quantity, DateOnly due, string status = WorkOrderStatus.Released)
    {
        await using var db = _database.CreateContext();
        db.WorkOrders.Add(new WorkOrder
        {
            OrderNo = no, ProductCode = "PRD-1", ProductName = "Ürün", LineCode = line, Quantity = quantity, DueDate = due,
            Status = status, Revision = 1
        });
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Outbox (MES → ERP)

    [Fact]
    public async Task Closing_QueuesAProductionConfirmation_InTheSameSave()
    {
        Assert.True((await CloseAsync(produced: 440, scrap: 5)).Success);

        var message = Assert.Single(await OutboxAsync());
        Assert.Equal(ErpOutboxStatus.Pending, message.Status);
        Assert.Equal(ErpMessageTypes.ProductionConfirmation, message.Type);
        Assert.Equal("HAT-02/VRD-20261208-1:1", message.IdempotencyKey);
        Assert.Equal(1, message.Sequence);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, message.NextAttemptAt); // hemen gönderilebilir

        var payload = Payload(message);
        Assert.Equal(435, payload.GetProperty("goodQuantity").GetInt32()); // 440 üretim - 5 fire
        Assert.Equal(5, payload.GetProperty("scrapQuantity").GetInt32());
        Assert.Equal("FV-TEST", payload.GetProperty("plantCode").GetString());
        Assert.False(payload.GetProperty("isCorrection").GetBoolean());
        Assert.Equal(message.MessageId, payload.GetProperty("messageId").GetGuid());
    }

    [Fact]
    public async Task OutboxDisabled_WritesNothing()
    {
        Assert.True((await CloseAsync(outbox: false)).Success);

        Assert.Empty(await OutboxAsync());
    }

    [Fact]
    public async Task RejectedClosure_QueuesNoMessage()
    {
        Assert.True((await CloseAsync()).Success);
        var again = await CloseAsync(); // aynı vardiya ikinci kez: reddedilir

        Assert.False(again.Success);
        Assert.Single(await OutboxAsync());
    }

    [Fact]
    public async Task UnlockAndRevise_QueuesACorrection_NotTheUnlockItself()
    {
        var closed = await CloseAsync(produced: 440);
        await using (var db = Context())
        {
            var unlock = await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync(closed.ClosureId!.Value, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer);
            Assert.True(unlock.Success, unlock.Message);
        }
        Assert.Single(await OutboxAsync()); // kilit açmak tek başına ERP'ye gitmez

        Assert.True((await CloseAsync(produced: 400)).Success); // revizyon

        var messages = await OutboxAsync();
        Assert.Equal(2, messages.Count);
        Assert.Equal("HAT-02/VRD-20261208-1:2", messages[1].IdempotencyKey);
        var correction = Payload(messages[1]);
        Assert.True(correction.GetProperty("isCorrection").GetBoolean());
        Assert.Equal(395, correction.GetProperty("goodQuantity").GetInt32());
    }

    [Fact]
    public async Task DeletingAConfirmedClosure_QueuesACancellation()
    {
        var closed = await CloseAsync();
        await using (var db = Context())
        {
            var closure = await db.ShiftClosures.SingleAsync(c => c.Id == closed.ClosureId);
            closure.IsLocked = false;
            await db.SaveChangesAsync();
            db.ShiftClosures.Remove(closure);
            await db.SaveChangesAsync();
        }

        var messages = await OutboxAsync();
        Assert.Equal(2, messages.Count);
        Assert.Equal(ErpMessageTypes.ProductionConfirmationCancelled, messages[1].Type);
        Assert.Equal(2, messages[1].Sequence);
    }

    [Fact]
    public async Task DeletingAClosureErpNeverSaw_QueuesNothing()
    {
        var closed = await CloseAsync(outbox: false);
        await using (var db = Context())
        {
            var closure = await db.ShiftClosures.SingleAsync(c => c.Id == closed.ClosureId);
            db.ShiftClosures.Remove(closure);
            await db.SaveChangesAsync();
        }

        Assert.Empty(await OutboxAsync());
    }

    // ------------------------------------------------------------------ İş emri bağlama ve ilerleme

    [Fact]
    public async Task Closure_IsLinkedToTheLinesNextOpenWorkOrder()
    {
        await AddOrderAsync("WO-LATER", "HAT-02", 1000, Day.AddDays(5));
        await AddOrderAsync("WO-FIRST", "HAT-02", 1000, Day.AddDays(1));                         // teslimi en yakın
        await AddOrderAsync("WO-OTHER-LINE", "HAT-01", 1000, Day);                               // başka hat
        await AddOrderAsync("WO-CANCELLED", "HAT-02", 1000, Day.AddDays(-1), WorkOrderStatus.Cancelled); // iptal

        Assert.True((await CloseAsync()).Success);

        await using var db = _database.CreateContext();
        Assert.Equal("WO-FIRST", (await db.ShiftClosures.SingleAsync()).WorkOrderNo);
        Assert.Equal("WO-FIRST", Payload(Assert.Single(await OutboxAsync())).GetProperty("workOrderNo").GetString());
    }

    [Fact]
    public async Task Progress_CountsLockedClosures_CompletesTheOrder_AndMovesToTheNext()
    {
        await AddOrderAsync("WO-A", "HAT-02", 800, Day.AddDays(1));
        await AddOrderAsync("WO-B", "HAT-02", 5000, Day.AddDays(2));

        var first = await CloseAsync(shiftNo: 1, produced: 440, scrap: 5);   // 435 iyi
        var progressA = await ProgressAsync("WO-A");
        Assert.Equal(435, progressA.GoodQuantity);
        Assert.Equal(WorkOrderStatus.InProgress, progressA.Status);
        Assert.Equal(365, progressA.Remaining);

        await CloseAsync(shiftNo: 2, produced: 440, scrap: 5);                // 870 ≥ 800
        Assert.Equal(WorkOrderStatus.Completed, (await ProgressAsync("WO-A")).Status);

        await CloseAsync(shiftNo: 3, produced: 300, scrap: 0);                // tamamlanan atlanır
        Assert.Equal(300, (await ProgressAsync("WO-B")).GoodQuantity);

        // Kilidi açılan kapanış ilerlemeye sayılmaz (revizyon bekliyor).
        await using (var db = Context())
            Assert.True((await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync(first.ClosureId!.Value, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer)).Success);
        var reopened = await ProgressAsync("WO-A");
        Assert.Equal(435, reopened.GoodQuantity);
        Assert.Equal(WorkOrderStatus.InProgress, reopened.Status);
    }

    private async Task<WorkOrderProgress> ProgressAsync(string orderNo)
    {
        await using var db = _database.CreateContext();
        return (await new WorkOrderService(db, new AuditTrail(db, _clock), _clock).FindAsync(orderNo))!;
    }

    // ------------------------------------------------------------------ ERP → MES iş emri kuralları

    private async Task<WorkOrderUpsertResult> UpsertAsync(string no, int quantity = 1000, int revision = 1, string line = "HAT-02",
        bool cancelled = false, DateOnly? due = null, string product = "PRD-A100")
    {
        await using var db = Context();
        return await new WorkOrderService(db, new AuditTrail(db, _clock), _clock)
            .UpsertFromErpAsync(no, new WorkOrderUpsert(product, "Ön panel braketi", line, quantity, due ?? Day.AddDays(3), revision, cancelled));
    }

    [Fact]
    public async Task ErpOrder_IsCreated_AndAudited()
    {
        var result = await UpsertAsync("wo-2026-0001"); // numara büyük harfe çevrilir

        Assert.Equal(WorkOrderUpsertOutcome.Created, result.Outcome);
        await using var db = _database.CreateContext();
        var order = await db.WorkOrders.SingleAsync();
        Assert.Equal("WO-2026-0001", order.OrderNo);
        Assert.Equal(WorkOrderStatus.Released, order.Status);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "İş Emri Alındı" && a.UserName == WorkOrderService.ErpActor.DisplayName));
    }

    [Fact]
    public async Task SameRevisionAgain_ChangesNothing()
    {
        await UpsertAsync("WO-1");
        int auditCount;
        await using (var db = _database.CreateContext())
            auditCount = await db.AuditLogs.CountAsync();

        var again = await UpsertAsync("WO-1"); // ağ tekrarı

        Assert.Equal(WorkOrderUpsertOutcome.Unchanged, again.Outcome);
        await using var check = _database.CreateContext();
        Assert.Equal(auditCount, await check.AuditLogs.CountAsync());
        Assert.Single(await check.WorkOrders.ToListAsync());
    }

    [Fact]
    public async Task NewerRevision_Updates_OlderRevision_IsRejected()
    {
        await UpsertAsync("WO-1", quantity: 1000, revision: 1);

        Assert.Equal(WorkOrderUpsertOutcome.Updated, (await UpsertAsync("WO-1", quantity: 1200, revision: 2)).Outcome);
        Assert.Equal(WorkOrderUpsertOutcome.Stale, (await UpsertAsync("WO-1", quantity: 900, revision: 1)).Outcome);
        Assert.Equal(WorkOrderUpsertOutcome.Conflict, (await UpsertAsync("WO-1", quantity: 1300, revision: 2)).Outcome); // aynı sürüm, farklı içerik

        await using var db = _database.CreateContext();
        var order = await db.WorkOrders.SingleAsync();
        Assert.Equal(1200, order.Quantity);
        Assert.Equal(2, order.Revision);
    }

    [Theory]
    [InlineData("x", 1000, "HAT-02", "orderNo")]
    [InlineData("WO-1", 0, "HAT-02", "quantity")]
    [InlineData("WO-1", 1000, "HAT-99", "lineCode")]
    public async Task InvalidOrders_AreRejected_WithTheField(string no, int quantity, string line, string field)
    {
        var result = await UpsertAsync(no, quantity: quantity, line: line);

        Assert.Equal(WorkOrderUpsertOutcome.Invalid, result.Outcome);
        Assert.Contains(field, result.Errors!.Keys);
        await using var db = _database.CreateContext();
        Assert.Empty(await db.WorkOrders.ToListAsync());
    }

    [Fact]
    public async Task StartedOrder_CannotBeCancelled_OrMovedToAnotherLine()
    {
        await UpsertAsync("WO-1", revision: 1);
        Assert.True((await CloseAsync()).Success); // üretim başladı

        Assert.Equal(WorkOrderUpsertOutcome.Conflict, (await UpsertAsync("WO-1", revision: 2, cancelled: true)).Outcome);
        Assert.Equal(WorkOrderUpsertOutcome.Conflict, (await UpsertAsync("WO-1", revision: 2, line: "HAT-01")).Outcome);

        // Kapanışın kilidi revizyon için açılsa da üretim başlamıştır: iptal yine reddedilir.
        await using (var db = Context())
            Assert.True((await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync((await db.ShiftClosures.SingleAsync()).Id, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer)).Success);
        Assert.Equal(WorkOrderUpsertOutcome.Conflict, (await UpsertAsync("WO-1", revision: 2, cancelled: true)).Outcome);

        await UpsertAsync("WO-2", revision: 1, line: "HAT-01");
        Assert.Equal(WorkOrderUpsertOutcome.Updated, (await UpsertAsync("WO-2", revision: 2, line: "HAT-01", cancelled: true)).Outcome);
        Assert.Equal(WorkOrderStatus.Cancelled, (await ProgressAsync("WO-2")).Status);
    }

    // ------------------------------------------------------------------ Gönderim (kuyruk işleyici)

    private async Task<ErpDispatchSummary> ProcessAsync(FakeErp erp)
    {
        await using var db = _database.CreateContext();
        return await new ErpOutboxProcessor(db, erp, new AuditTrail(db, _clock), _clock, Options.Create(_options),
            NullLogger<ErpOutboxProcessor>.Instance).ProcessDueAsync();
    }

    private async Task<ErpOutboxMessage> MessageAsync(int index = 0) => (await OutboxAsync())[index];

    [Theory]
    [InlineData(ErpSendOutcome.Delivered)]
    [InlineData(ErpSendOutcome.Duplicate)] // ERP "zaten aldım" dedi: başarı
    public async Task DeliveredOrDuplicate_MarksSent(ErpSendOutcome outcome)
    {
        await CloseAsync();

        var summary = await ProcessAsync(new FakeErp(outcome));

        Assert.Equal(1, summary.Sent);
        var message = await MessageAsync();
        Assert.Equal(ErpOutboxStatus.Sent, message.Status);
        Assert.Equal(1, message.Attempts);
        Assert.NotNull(message.SentAt);
    }

    [Fact]
    public async Task TransientFailure_RetriesWithGrowingDelay()
    {
        await CloseAsync();
        var erp = new FakeErp(ErpSendOutcome.Transient, "HTTP 503 Service Unavailable");

        await ProcessAsync(erp);
        var first = await MessageAsync();
        Assert.Equal(ErpOutboxStatus.Pending, first.Status);
        Assert.Equal(1, first.Attempts);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddSeconds(10), first.NextAttemptAt);
        Assert.Equal("HTTP 503 Service Unavailable", first.LastError);

        Assert.Equal(0, (await ProcessAsync(erp)).Total); // henüz zamanı gelmedi
        _clock.Advance(TimeSpan.FromSeconds(10));
        await ProcessAsync(erp);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddSeconds(20), (await MessageAsync()).NextAttemptAt);

        erp.Outcome = ErpSendOutcome.Delivered; // ERP geri geldi
        _clock.Advance(TimeSpan.FromSeconds(20));
        await ProcessAsync(erp);
        Assert.Equal(ErpOutboxStatus.Sent, (await MessageAsync()).Status);
        Assert.Equal(3, erp.Sent.Count);
        Assert.All(erp.Sent, m => Assert.Equal("HAT-02/VRD-20261208-1:1", m.IdempotencyKey)); // her denemede aynı anahtar
    }

    [Fact]
    public async Task RejectedByErp_FailsImmediately_AndIsAudited()
    {
        await CloseAsync();

        var summary = await ProcessAsync(new FakeErp(ErpSendOutcome.Rejected, "HTTP 422: Malzeme yok"));

        Assert.Equal(1, summary.Failed);
        var message = await MessageAsync();
        Assert.Equal(ErpOutboxStatus.Failed, message.Status);
        Assert.Equal("HTTP 422: Malzeme yok", message.LastError);
        await using var db = _database.CreateContext();
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "ERP Bildirimi Reddedildi"));
    }

    [Fact]
    public async Task TooManyAttempts_EndsAsFailed()
    {
        await CloseAsync();
        await using (var db = _database.CreateContext())
        {
            (await db.ErpOutbox.SingleAsync()).Attempts = ErpRetryPolicy.MaxAttempts - 1;
            await db.SaveChangesAsync();
        }

        await ProcessAsync(new FakeErp(ErpSendOutcome.Transient));

        var message = await MessageAsync();
        Assert.Equal(ErpOutboxStatus.Failed, message.Status);
        Assert.Equal(ErpRetryPolicy.MaxAttempts, message.Attempts);
    }

    [Fact]
    public async Task MessagesOfTheSameShift_GoInOrder()
    {
        // Teyit (1) gitmeden düzeltme (2) gitmemeli.
        var closed = await CloseAsync();
        await using (var db = Context())
            await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync(closed.ClosureId!.Value, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer);
        await CloseAsync(produced: 400);
        await CloseAsync(shiftNo: 2); // başka vardiya: etkilenmemeli

        var erp = new FakeErp(ErpSendOutcome.Transient) { DeliverKeys = { "HAT-02/VRD-20261208-2:1" } };
        var summary = await ProcessAsync(erp);

        Assert.Equal(1, summary.Blocked);  // düzeltme, teyidi bekliyor
        Assert.Equal(1, summary.Sent);     // diğer vardiya gitti
        Assert.Equal(new[] { "HAT-02/VRD-20261208-1:1", "HAT-02/VRD-20261208-2:1" }, erp.Sent.Select(m => m.IdempotencyKey));

        erp.Outcome = ErpSendOutcome.Delivered;
        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProcessAsync(erp); // teyit gider
        await ProcessAsync(erp); // sonraki turda düzeltme
        Assert.All(await OutboxAsync(), m => Assert.Equal(ErpOutboxStatus.Sent, m.Status));
        Assert.Equal("HAT-02/VRD-20261208-1:2", erp.Sent.Last().IdempotencyKey); // teyitten sonra düzeltme
    }

    private async Task ReviseAsync(int closureId, int produced)
    {
        await using (var db = Context())
            Assert.True((await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync(closureId, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer)).Success);
        Assert.True((await CloseAsync(produced: produced)).Success);
    }

    [Fact]
    public async Task FlakyErp_NeverDeliversANewerCorrectionBeforeAnOlderOne()
    {
        // ERP kapalıyken vardiya iki kez düzeltildi: 1 (teyit), 2 ve 3 (düzeltmeler) kuyrukta.
        var closed = await CloseAsync(produced: 440);
        await ReviseAsync(closed.ClosureId!.Value, 420);
        await ReviseAsync(closed.ClosureId!.Value, 400);

        // ERP geri geldi ama kararsız: 1 gider, 2 geçici hata alır. 3, 2'den önce GİTMEMELİ
        // (gitseydi 2 sonradan gelip ERP'deki en yeni değeri eskisiyle ezerdi).
        var erp = new FakeErp(ErpSendOutcome.Transient) { DeliverKeys = { "HAT-02/VRD-20261208-1:1", "HAT-02/VRD-20261208-1:3" } };
        for (var turn = 0; turn < 3; turn++)
            await ProcessAsync(erp);

        Assert.DoesNotContain(erp.Sent, m => m.IdempotencyKey == "HAT-02/VRD-20261208-1:3");
        Assert.Equal(ErpOutboxStatus.Pending, (await MessageAsync(2)).Status);

        erp.Outcome = ErpSendOutcome.Delivered;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await ProcessAsync(erp);
        await ProcessAsync(erp);
        Assert.Equal(new[] { "HAT-02/VRD-20261208-1:1", "HAT-02/VRD-20261208-1:2", "HAT-02/VRD-20261208-1:3" },
            erp.Sent.Where(m => m.IdempotencyKey.StartsWith("HAT-02/VRD-20261208-1:")).Select(m => m.IdempotencyKey).Distinct());
    }

    [Fact]
    public async Task WaitingCorrections_DoNotStarveOtherShifts()
    {
        // Bir vardiyanın teyidi takıldı, arkasında düzeltmeler bekliyor; tur başına 1 mesaj. Diğer vardiya yine de gitmeli.
        var closed = await CloseAsync(shiftNo: 1);
        await ReviseAsync(closed.ClosureId!.Value, 420);
        await ReviseAsync(closed.ClosureId!.Value, 400);
        await ProcessAsync(new FakeErp(ErpSendOutcome.Rejected, "HTTP 422")); // 1 başarısız → 2 ve 3 bekler
        await CloseAsync(shiftNo: 2);

        _options.BatchSize = 1;
        var erp = new FakeErp(ErpSendOutcome.Delivered);
        var summary = await ProcessAsync(erp);

        Assert.Equal("HAT-02/VRD-20261208-2:1", Assert.Single(erp.Sent).IdempotencyKey);
        Assert.Equal(2, summary.Blocked);
    }

    [Fact]
    public async Task DiscardingAFailedMessage_ReleasesTheShiftsNextMessages()
    {
        var closed = await CloseAsync(produced: 440);
        await ProcessAsync(new FakeErp(ErpSendOutcome.Rejected, "HTTP 422: iş emri ERP'de yok"));
        await ReviseAsync(closed.ClosureId!.Value, 400); // düzeltme, başarısız teyidin arkasında bekler
        var failedId = (await MessageAsync()).Id;

        await using (var db = _database.CreateContext())
        {
            var processor = new ErpOutboxProcessor(db, new FakeErp(ErpSendOutcome.Delivered), new AuditTrail(db, _clock), _clock,
                Options.Create(_options), NullLogger<ErpOutboxProcessor>.Instance);
            Assert.False((await processor.DiscardAsync(failedId, "kısa", Engineer)).Success); // gerekçe şart
            Assert.True((await processor.DiscardAsync(failedId, "Teyit ERP'ye elle girildi (MM-1234)", Engineer)).Success);
        }

        var erp = new FakeErp(ErpSendOutcome.Delivered);
        await ProcessAsync(erp);

        Assert.Equal("HAT-02/VRD-20261208-1:2", Assert.Single(erp.Sent).IdempotencyKey);
        Assert.Equal(ErpOutboxStatus.Discarded, (await MessageAsync()).Status);
        await using var check = _database.CreateContext();
        Assert.True(await check.AuditLogs.AnyAsync(a => a.Action == "ERP Bildiriminden Vazgeçildi" && a.Detail.Contains("MM-1234")));
    }

    [Fact]
    public async Task ConcurrentOrderVersions_OlderOneCannotOverwriteTheNewer()
    {
        await UpsertAsync("WO-RACE", quantity: 1000, revision: 1);

        // Sürüm 2 kaydedilirken sürüm 3 başka bir istekle araya girmiş olsun (doğrudan yazılır: araya giren işlem
        // denetim kaydı da yazsaydı, bu işlemin tuttuğu denetim zinciri kilidini bekleyip testi kilitlerdi).
        await using var slow = _database.CreateContext(new BeforeSave(() =>
        {
            using var other = _database.CreateContext();
            var order = other.WorkOrders.Single(w => w.OrderNo == "WO-RACE");
            order.Revision = 3;
            order.Quantity = 1300;
            other.SaveChanges();
        }));
        var result = await new WorkOrderService(slow, new AuditTrail(slow, _clock), _clock)
            .UpsertFromErpAsync("WO-RACE", new WorkOrderUpsert("PRD-A100", "Ön panel braketi", "HAT-02", 1200, Day.AddDays(3), 2));

        Assert.Equal(WorkOrderUpsertOutcome.Conflict, result.Outcome);
        var order = (await ProgressAsync("WO-RACE")).Order;
        Assert.Equal(3, order.Revision);
        Assert.Equal(1300, order.Quantity);
    }

    [Fact]
    public async Task ConcurrentRevisions_CannotReuseASequenceNumber()
    {
        var closed = await CloseAsync(produced: 440);
        await using (var db = Context())
            await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
                .SetLockAsync(closed.ClosureId!.Value, false, "Sayaç yanlış okunmuş, düzeltilecek", Engineer);

        int read;
        await using (var db = _database.CreateContext())
            read = (await db.ShiftClosures.AsNoTracking().SingleAsync()).Revision;

        // Kaydetme anında başka bir işlem aynı vardiyanın 2. mesajını yazmış olsun.
        await using var racing = _database.CreateContext(
            new ErpOutboxInterceptor(Options.Create(_options), _clock),
            new BeforeSave(() =>
            {
                using var other = _database.CreateContext();
                other.ErpOutbox.Add(new ErpOutboxMessage
                {
                    MessageId = Guid.NewGuid(), IdempotencyKey = "HAT-02/VRD-20261208-1:2", AggregateKey = "HAT-02/VRD-20261208-1",
                    Sequence = 2, Type = ErpMessageTypes.ProductionConfirmation, Payload = "{}"
                });
                other.SaveChanges();
            }));
        var result = await new ShiftClosureService(racing, new AuditTrail(racing, _clock), _clock)
            .CloseShiftAsync(new CloseShiftRequest(null, null, "HAT-02", 480, 400, 5, 30, null, Day, 1, read), Engineer);

        Assert.False(result.Success);
        Assert.True(result.IsConflict);
        Assert.Contains("ERP teyidinin sırası", result.Message);
    }

    [Fact]
    public async Task DemoSeed_SendsNoHistoricalDataToErp()
    {
        // Geçmiş 30 günün örnek kapanışları "yeni olay" değildir: ERP'ye teyit olarak gitmez.
        using var fresh = new TestDatabase(createSchema: false);
        await using (var db = fresh.CreateContext(new ErpOutboxInterceptor(Options.Create(_options), _clock)))
            await DbInitializer.InitializeAsync(db, NullLogger.Instance, seedDemoOperations: true);

        await using var check = fresh.CreateContext();
        Assert.True(await check.ShiftClosures.CountAsync() > 100);
        Assert.Empty(await check.ErpOutbox.ToListAsync());

        // Kurulum bitti: bundan sonraki kapanışlar yine kuyruğa girer.
        await using var after = fresh.CreateContext(new ErpOutboxInterceptor(Options.Create(_options), _clock));
        Assert.False(after.SuppressIntegrationEvents);
    }

    [Fact]
    public async Task FailedMessage_CanBeRetriedByAnAdmin()
    {
        await CloseAsync();
        await ProcessAsync(new FakeErp(ErpSendOutcome.Rejected, "HTTP 422"));
        var id = (await MessageAsync()).Id;

        await using (var db = _database.CreateContext())
        {
            var processor = new ErpOutboxProcessor(db, new FakeErp(ErpSendOutcome.Delivered), new AuditTrail(db, _clock), _clock,
                Options.Create(_options), NullLogger<ErpOutboxProcessor>.Instance);
            Assert.True((await processor.RetryAsync(id, Engineer)).Success);
            Assert.False((await processor.RetryAsync(id, Engineer)).Success); // artık başarısız değil
        }

        var message = await MessageAsync();
        Assert.Equal(ErpOutboxStatus.Pending, message.Status);
        Assert.Equal(0, message.Attempts);
        await ProcessAsync(new FakeErp(ErpSendOutcome.Delivered));
        Assert.Equal(ErpOutboxStatus.Sent, (await MessageAsync()).Status);
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 40)]
    [InlineData(9, 2560)]
    [InlineData(10, 3600)] // en çok 1 saat
    [InlineData(12, 3600)]
    public void RetryDelays_GrowAndAreCapped(int attempt, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), ErpRetryPolicy.DelayAfter(attempt));

    // ------------------------------------------------------------------ HTTP sözleşmesi

    /// <summary>Yedekten dönüş: sıra yeniden 1'den başlar; anahtar yalnızca değerler aynıysa aynı kalmalı.</summary>
    [Fact]
    public async Task ReenteredClosure_GetsANewWireKeyOnlyWhenValuesDiffer()
    {
        async Task<string> WireKeyAsync(int good)
        {
            var handler = new StubHandler();
            var client = new ErpHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://erp.test") }, Options.Create(new ErpOptions()));
            var payload = System.Text.Json.JsonSerializer.Serialize(new { messageId = Guid.NewGuid(), goodQuantity = good });
            await client.SendAsync(new ErpOutgoingMessage(Guid.NewGuid(), "HAT-02/VRD-1:1", "t", payload), default);
            return handler.Request!.Headers.GetValues("Idempotency-Key").Single();
        }

        var sent = await WireKeyAsync(400);
        Assert.Equal(sent, await WireKeyAsync(400));    // aynı değerler: ERP tekrarı tanır
        Assert.NotEqual(sent, await WireKeyAsync(390)); // farklı değerler: ERP "zaten aldım" diyemez
    }

    [Fact]
    public async Task HttpClient_SendsTheContractHeaders()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var client = new ErpHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://erp.test") },
            Options.Create(new ErpOptions { OutboundApiKey = "gizli-anahtar" }));
        var id = Guid.NewGuid();

        var result = await client.SendAsync(new ErpOutgoingMessage(id, "HAT-02/VRD-1:1", ErpMessageTypes.ProductionConfirmation, "{\"a\":1}"), default);

        Assert.Equal(ErpSendOutcome.Delivered, result.Outcome);
        var request = handler.Request!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://erp.test/api/production-confirmations", request.RequestUri!.ToString());
        Assert.StartsWith("HAT-02/VRD-1:1:", request.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal(id.ToString(), request.Headers.GetValues("X-Message-Id").Single());
        Assert.Equal("Bearer gizli-anahtar", request.Headers.Authorization!.ToString());
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("{\"a\":1}", handler.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, ErpSendOutcome.Delivered)]
    [InlineData(HttpStatusCode.Created, ErpSendOutcome.Delivered)]
    [InlineData(HttpStatusCode.Accepted, ErpSendOutcome.Delivered)]
    [InlineData(HttpStatusCode.BadRequest, ErpSendOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, ErpSendOutcome.Rejected)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ErpSendOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, ErpSendOutcome.Transient)]       // anahtar düzelince geçer
    [InlineData(HttpStatusCode.TooManyRequests, ErpSendOutcome.Transient)]
    [InlineData(HttpStatusCode.InternalServerError, ErpSendOutcome.Transient)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ErpSendOutcome.Transient)]
    public async Task HttpClient_MapsStatusCodes(HttpStatusCode status, ErpSendOutcome expected)
    {
        var client = new ErpHttpClient(new HttpClient(new StubHandler(status)) { BaseAddress = new Uri("http://erp.test") },
            Options.Create(new ErpOptions()));

        var result = await client.SendAsync(new ErpOutgoingMessage(Guid.NewGuid(), "k:1", "t", "{}"), default);

        Assert.Equal(expected, result.Outcome);
    }

    [Theory]
    [InlineData("{\"title\":\"Bu teyit zaten alındı\",\"idempotencyKey\":\"k:1\"}", ErpSendOutcome.Duplicate)] // aynı anahtar: başarı
    [InlineData("{\"title\":\"İş emri ERP'de kapalı\"}", ErpSendOutcome.Rejected)]                             // iş kuralı çatışması
    public async Task HttpClient_Conflict_IsSuccessOnlyForTheSameKey(string body, ErpSendOutcome expected)
    {
        var client = new ErpHttpClient(new HttpClient(new StubHandler(HttpStatusCode.Conflict, body: body)) { BaseAddress = new Uri("http://erp.test") },
            Options.Create(new ErpOptions()));

        var result = await client.SendAsync(new ErpOutgoingMessage(Guid.NewGuid(), "k:1", "t", "{}"), default);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task HttpClient_KeepsOnlyTheErpsErrorTitle()
    {
        var client = new ErpHttpClient(new HttpClient(new StubHandler(HttpStatusCode.UnprocessableEntity)) { BaseAddress = new Uri("http://erp.test") },
            Options.Create(new ErpOptions()));

        var result = await client.SendAsync(new ErpOutgoingMessage(Guid.NewGuid(), "k:1", "t", "{}"), default);

        Assert.Equal("HTTP 422 Unprocessable Entity: x", result.Detail); // gövde {"title":"x"}: JSON'un tamamı değil
    }

    [Fact]
    public async Task HttpClient_UnreachableErp_IsTransient()
    {
        var client = new ErpHttpClient(new HttpClient(new StubHandler(fail: true)) { BaseAddress = new Uri("http://erp.test") },
            Options.Create(new ErpOptions()));

        var result = await client.SendAsync(new ErpOutgoingMessage(Guid.NewGuid(), "k:1", "t", "{}"), default);

        Assert.Equal(ErpSendOutcome.Transient, result.Outcome);
        Assert.Contains("bağlantı reddedildi", result.Detail);
    }

    // ------------------------------------------------------------------ Sağlık ve canlı bildirim

    [Fact]
    public async Task HealthCheck_DegradesOnFailedOrStaleMessages()
    {
        async Task<HealthStatus> Check(bool enabled = true)
        {
            await using var db = _database.CreateContext();
            return (await new ErpHealthCheck(db, Options.Create(new ErpOptions { Enabled = enabled }), _clock)
                .CheckHealthAsync(new HealthCheckContext())).Status;
        }

        Assert.Equal(HealthStatus.Healthy, await Check(enabled: false));
        await CloseAsync();
        Assert.Equal(HealthStatus.Healthy, await Check());              // yeni bekleyen mesaj: normal

        _clock.Advance(ErpHealthCheck.MaxPendingAge + TimeSpan.FromMinutes(1));
        Assert.Equal(HealthStatus.Degraded, await Check());             // kuyruk gecikiyor

        await ProcessAsync(new FakeErp(ErpSendOutcome.Rejected, "HTTP 422"));
        Assert.Equal(HealthStatus.Degraded, await Check());             // başarısız mesaj
    }

    [Fact]
    public async Task NewOrder_AndFailedMessage_AreAnnouncedLive()
    {
        var publisher = new RecordingPublisher();
        await using (var db = _database.CreateContext(new LiveUpdateInterceptor(publisher, NullLogger<LiveUpdateInterceptor>.Instance)))
        {
            await new WorkOrderService(db, new AuditTrail(db, _clock), _clock)
                .UpsertFromErpAsync("WO-LIVE", new WorkOrderUpsert("PRD-1", "Ürün", "HAT-01", 1500, Day.AddDays(2), 1));
        }
        var created = Assert.Single(publisher.Updates);
        Assert.Equal("Yeni iş emri: WO-LIVE", created.Title);
        Assert.Equal(LiveAudience.Everyone, created.Audience);

        await CloseAsync();
        publisher.Updates.Clear();
        await using (var db = _database.CreateContext(new LiveUpdateInterceptor(publisher, NullLogger<LiveUpdateInterceptor>.Instance)))
        {
            await new ErpOutboxProcessor(db, new FakeErp(ErpSendOutcome.Rejected, "HTTP 422"), new AuditTrail(db, _clock), _clock,
                Options.Create(_options), NullLogger<ErpOutboxProcessor>.Instance).ProcessDueAsync();
        }
        var failed = Assert.Single(publisher.Updates);
        Assert.Equal("ERP bildirimi başarısız", failed.Title);
        Assert.Equal(LiveAudience.Managers, failed.Audience);
    }

    // ------------------------------------------------------------------ Sahteler

    private sealed class FakeErp(ErpSendOutcome outcome, string? detail = null) : IErpClient
    {
        public ErpSendOutcome Outcome { get; set; } = outcome;
        public HashSet<string> DeliverKeys { get; } = new();
        public List<ErpOutgoingMessage> Sent { get; } = new();

        public Task<ErpSendResult> SendAsync(ErpOutgoingMessage message, CancellationToken cancellationToken)
        {
            Sent.Add(message);
            var result = DeliverKeys.Contains(message.IdempotencyKey) ? ErpSendOutcome.Delivered : Outcome;
            return Task.FromResult(new ErpSendResult(result, result == ErpSendOutcome.Delivered ? null : detail));
        }
    }

    private sealed class StubHandler(HttpStatusCode status = HttpStatusCode.OK, bool fail = false, string body = "{\"title\":\"x\"}") : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (fail)
                throw new HttpRequestException("bağlantı reddedildi");
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    /// <summary>Kaydetme anına (bir kez) başka bir işlemi sokar: eşzamanlı yazma yarışını taklit eder.</summary>
    private sealed class BeforeSave(Action action) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private bool _done;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                action();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class RecordingPublisher : ILiveUpdatePublisher
    {
        public List<LiveUpdate> Updates { get; } = new();

        public Task PublishAsync(IReadOnlyList<LiveUpdate> updates, CancellationToken cancellationToken = default)
        {
            Updates.AddRange(updates);
            return Task.CompletedTask;
        }
    }
}
