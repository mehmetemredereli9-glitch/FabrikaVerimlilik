using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Hubs;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Makine bağlantısı (OPC UA) iş kuralları: makine durunca duruş kaydı açılır, çalışınca süresi yazılır;
/// tekrar eden okumalar ve uygulama yeniden başlaması mükerrer kayıt üretmez; kilit kuralı makine için de geçerli;
/// bağlantı koparsa izleme durmaz. OPC UA'nın kendisi yerine sahte makine kullanılır.
/// </summary>
public class MachineTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero));
    private MachineStateStore _store = new();

    public MachineTests()
    {
        using var db = _database.CreateContext();
        db.ProductionLines.AddRange(
            new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true },
            new ProductionLine { Code = "HAT-02", Name = "HAT-02", IsActive = true },
            new ProductionLine { Code = "HAT-09", Name = "Eski hat", IsActive = false });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private static MachineSnapshot Stopped(string line = "HAT-01", int reason = 1) => new(line, false, 1500, reason);
    private static MachineSnapshot Running(string line = "HAT-01") => new(line, true, 1600, 0);

    private async Task<int> ApplyAsync(params MachineSnapshot[] snapshots)
    {
        await using var db = _database.CreateContext();
        var recorder = new MachineDowntimeRecorder(db, new AuditTrail(db, _clock), _store, _clock, NullLogger<MachineDowntimeRecorder>.Instance);
        return await recorder.ApplyAsync(snapshots);
    }

    private async Task<List<OperationTaskRecord>> MachineRecordsAsync()
    {
        await using var db = _database.CreateContext();
        return await db.OperationTaskRecords.Where(r => r.Owner == MachineSignals.Owner).OrderBy(r => r.Id).ToListAsync();
    }

    // ---- pilot simülasyonunda bulunan hatalar (docs/PILOT-RAPORU.md) ----

    /// <summary>13:00 UTC = 16:00 İstanbul; 470 dk sonra 3. vardiyanın başlamasına 10 dk var.</summary>
    [Fact]
    public async Task StopAcrossShiftBoundary_IsSplitSoEachShiftGetsItsMinutes()
    {
        _clock.Advance(TimeSpan.FromMinutes(470));
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromMinutes(20));
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromMinutes(5));
        await ApplyAsync(Running());

        var records = await MachineRecordsAsync();
        Assert.Equal(new[] { 10, 15 }, records.Select(r => r.ImpactMinutesOrQty));
        Assert.Equal(new DateTime(2026, 12, 9, 21, 0, 0, DateTimeKind.Utc), records[1].CreatedAt);
        Assert.EndsWith(MachineSignals.ContinuationSuffix, records[1].Title);
    }

    /// <summary>17:00'de başlayan duruş, hiç okuma gelmeden ertesi gün 09:00'da biter: üç vardiya.</summary>
    [Fact]
    public async Task LongOutage_GetsOneRecordPerShift_NoneLongerThanItsShift()
    {
        _clock.Advance(TimeSpan.FromHours(1));
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromHours(16));
        await ApplyAsync(Running());

        var records = await MachineRecordsAsync();
        Assert.Equal(new[] { 420, 480, 60 }, records.Select(r => r.ImpactMinutesOrQty));
        Assert.All(records, r => Assert.Equal("Kapandı", r.Status));
        Assert.Equal(3, records.Select(r => r.Code).Distinct().Count());
    }

    [Fact]
    public async Task OngoingStop_IsNotLockedIntoAClosure()
    {
        await ApplyAsync(Stopped());

        await using var db = _database.CreateContext();
        var suggestion = await new ShiftClosureService(db, new AuditTrail(db, _clock), _clock)
            .SuggestAsync("HAT-01", ShiftCalendar.Containing(_clock.GetUtcNow().UtcDateTime));

        Assert.Empty(suggestion.Records);
    }

    [Fact]
    public async Task StaleLockedRecord_DoesNotSwallowLaterStops()
    {
        await ApplyAsync(Stopped());
        await using (var db = _database.CreateContext())
        {
            var closure = new ShiftClosureRecord { ShiftCode = "VRD-20261209-2", LineCode = "HAT-01", IsLocked = true };
            (await db.OperationTaskRecords.SingleAsync()).ShiftClosure = closure; // eski sürümün kilitlediği açık kayıt
            await db.SaveChangesAsync();
        }
        await ApplyAsync(Running());
        _clock.Advance(TimeSpan.FromMinutes(1));
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromMinutes(7));
        await ApplyAsync(Running());

        Assert.Equal(new[] { 0, 7 }, (await MachineRecordsAsync()).Select(r => r.ImpactMinutesOrQty));
    }

    [Fact]
    public void ContinuationRecord_AddsMinutes_ButNotASecondFailure()
    {
        var line = Assert.Single(Analytics.Reliability([], [("HAT-01", 10, false), ("HAT-01", 15, true)]));

        Assert.Equal(1, line.Failures);
        Assert.Equal(25, line.DowntimeMinutes);
    }

    [Fact]
    public async Task Downtime_UsesPlcSourceTimestamps()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await ApplyAsync(Stopped() with { SourceTimeUtc = now.AddMinutes(-10) });
        await ApplyAsync(Running() with { SourceTimeUtc = now.AddMinutes(-3) });

        var record = Assert.Single(await MachineRecordsAsync());
        Assert.Equal(now.AddMinutes(-10), record.CreatedAt);
        Assert.Equal(7, record.ImpactMinutesOrQty);
    }

    [Fact]
    public async Task MachineStops_OpensADowntimeRecord_WithTheReason()
    {
        await ApplyAsync(Running());
        Assert.Empty(await MachineRecordsAsync());

        await ApplyAsync(Stopped(reason: 1));

        var record = Assert.Single(await MachineRecordsAsync());
        Assert.Equal("Duruş", record.Category);
        Assert.Equal("HAT-01", record.LineCode);
        Assert.Equal("Kalıp sıkışması (makine)", record.Title);
        Assert.Equal(0, record.ImpactMinutesOrQty); // makine hâlâ duruşta
        Assert.StartsWith("MKN-HAT01-", record.Code);

        await using var db = _database.CreateContext();
        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "Makine Duruşu Açıldı");
        Assert.Equal(MachineSignals.Owner, audit.UserName);
        Assert.Contains("Kalıp sıkışması", audit.Detail);
    }

    [Fact]
    public async Task RepeatedStoppedReadings_DoNotCreateDuplicates()
    {
        await ApplyAsync(Stopped());
        await ApplyAsync(Stopped());
        await ApplyAsync(Stopped());

        Assert.Single(await MachineRecordsAsync());
    }

    [Fact]
    public async Task MachineRestarts_WritesTheRealDuration_RoundedUp()
    {
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(10));

        var changes = await ApplyAsync(Running());

        Assert.Equal(1, changes);
        var record = Assert.Single(await MachineRecordsAsync());
        Assert.Equal(4, record.ImpactMinutesOrQty);
        Assert.Equal("Kapandı", record.Status); // olay bitti: açık iş listesinde kalmaz
        await using var db = _database.CreateContext();
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "Makine Duruşu Kapandı" && a.Detail.Contains("4 dk")));
    }

    [Fact]
    public async Task VeryShortStop_CountsAsOneMinute()
    {
        await ApplyAsync(Stopped());
        _clock.Advance(TimeSpan.FromSeconds(20));
        await ApplyAsync(Running());

        Assert.Equal(1, Assert.Single(await MachineRecordsAsync()).ImpactMinutesOrQty);
    }

    [Fact]
    public async Task AppRestartDuringAStop_ContinuesTheSameRecord()
    {
        await ApplyAsync(Stopped());
        _store = new MachineStateStore(); // uygulama yeniden başladı: bellekteki durum kayboldu

        await ApplyAsync(Stopped());            // ilk okuma yine "duruyor": yeni kayıt açılmaz
        _clock.Advance(TimeSpan.FromMinutes(5));
        await ApplyAsync(Running());            // yarım kalan kayıt tamamlanır

        var record = Assert.Single(await MachineRecordsAsync());
        Assert.Equal(5, record.ImpactMinutesOrQty);
    }

    [Fact]
    public async Task RunningMachine_AtStartup_CreatesNothing()
    {
        await ApplyAsync(Running("HAT-01"), Running("HAT-02"));

        Assert.Empty(await MachineRecordsAsync());
        Assert.True(_store.Get("HAT-02")!.Running);
    }

    [Theory]
    [InlineData("HAT-09")] // pasif hat
    [InlineData("HAT-77")] // tanımsız hat
    public async Task InactiveOrUnknownLines_AreIgnored(string line)
    {
        await ApplyAsync(Stopped(line));

        Assert.Empty(await MachineRecordsAsync());
    }

    [Fact]
    public async Task RecordCountedInAClosure_IsNotChangedByTheMachine()
    {
        await ApplyAsync(Stopped());
        await using (var db = _database.CreateContext())
        {
            // Duruş sürerken vardiya kapatıldı ve kayıt kapanışa bağlandı.
            var closure = new ShiftClosureRecord
            {
                ShiftCode = "VRD-T", ShiftName = "T", LineCode = "HAT-01", ShiftDate = new DateOnly(2026, 12, 9), ShiftNo = 1,
                ClosedBy = "t", PlannedUnits = 480, ProducedUnits = 400, IsLocked = true, Notes = ""
            };
            db.ShiftClosures.Add(closure);
            var record = await db.OperationTaskRecords.SingleAsync(r => r.Owner == MachineSignals.Owner);
            record.ShiftClosure = closure;
            await db.SaveChangesAsync();
        }

        _clock.Advance(TimeSpan.FromMinutes(10));
        var changes = await ApplyAsync(Running());

        Assert.Equal(0, changes);
        Assert.Equal(0, Assert.Single(await MachineRecordsAsync()).ImpactMinutesOrQty);
    }

    [Fact]
    public async Task StopAndRestart_AreAnnouncedOnLiveScreens()
    {
        var publisher = new RecordingPublisher();
        async Task Apply(MachineSnapshot s)
        {
            await using var db = _database.CreateContext(new LiveUpdateInterceptor(publisher, NullLogger<LiveUpdateInterceptor>.Instance));
            await new MachineDowntimeRecorder(db, new AuditTrail(db, _clock), _store, _clock, NullLogger<MachineDowntimeRecorder>.Instance)
                .ApplyAsync(new[] { s });
        }

        await Apply(Stopped("HAT-02", reason: 3));
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Apply(Running("HAT-02"));

        Assert.Collection(publisher.Updates,
            stop =>
            {
                Assert.Equal("HAT-02 makinesi durdu", stop.Title);
                Assert.Contains("Sensör arızası", stop.Detail);
                Assert.Equal("danger", stop.Severity);
            },
            resume =>
            {
                Assert.Equal("HAT-02 makinesi yeniden çalışıyor", resume.Title);
                Assert.Contains("2 dk", resume.Detail);
                Assert.Equal("success", resume.Severity);
            });
    }

    [Theory]
    [InlineData(false, false, HealthStatus.Healthy)]  // makine bağlantısı kapalı
    [InlineData(true, true, HealthStatus.Healthy)]    // açık ve bağlı
    [InlineData(true, false, HealthStatus.Degraded)]  // açık ama ulaşılamıyor: uygulama çalışır, uyarı verir
    public async Task HealthCheck_ReflectsTheConnection(bool enabled, bool connected, HealthStatus expected)
    {
        var store = new MachineStateStore();
        if (connected) store.MarkConnected(DateTime.UtcNow);
        else store.MarkDisconnected("bağlantı reddedildi");

        var result = await new MachineHealthCheck(Options.Create(new MachineOptions { Enabled = enabled }), store)
            .CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public void ReasonCodes_HaveReadableTexts()
    {
        Assert.Equal("Hidrolik basınç düşük", MachineSignals.ReasonText(4));
        Assert.Equal("Bilinmeyen neden (kod 42)", MachineSignals.ReasonText(42));
        Assert.Equal(new[] { "HAT-01", "HAT-02", "HAT-03" }, new MachineOptions().EffectiveLines);
    }

    [Fact]
    public async Task MonitorService_RecordsStops_AndSurvivesConnectionLoss()
    {
        var machine = new FakeMachine();
        var services = new ServiceCollection();
        services.AddScoped(_ => _database.CreateContext());
        services.AddScoped(sp => new AuditTrail(sp.GetRequiredService<AppDbContext>(), _clock));
        services.AddScoped(sp => new MachineDowntimeRecorder(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<AuditTrail>(),
            _store, _clock, NullLogger<MachineDowntimeRecorder>.Instance));
        await using var provider = services.BuildServiceProvider();

        var hub = new RecordingHubContext();
        var monitor = new MachineMonitorService(machine, provider.GetRequiredService<IServiceScopeFactory>(), _store, hub, _clock,
            Options.Create(new MachineOptions { Enabled = true, PollSeconds = 1, Lines = new[] { "HAT-01" } }),
            NullLogger<MachineMonitorService>.Instance);

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            machine.Next = Stopped();
            // Servis çalışırken veritabanı okunmaz: testteki tek SQLite bağlantısı eşzamanlı kullanılamaz.
            // Sıra "durum → kayıt → yayın" olduğundan, duruş görüldükten sonraki yayın kaydın yazıldığını gösterir.
            await WaitUntil(() => Task.FromResult(_store.Get("HAT-01") is { Running: false }));
            var sent = hub.Sent;
            await WaitUntil(() => Task.FromResult(hub.Sent > sent));
            Assert.True(_store.Connected);

            machine.Fail = true; // bağlantı koptu
            await WaitUntil(() => Task.FromResult(!_store.Connected));
            Assert.Equal("ağ kablosu çıktı", _store.LastError);

            machine.Fail = false; // bağlantı geri geldi, izleme kendiliğinden devam eder
            await WaitUntil(() => Task.FromResult(_store.Connected));
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
        Assert.True(machine.Disposed);
        Assert.Single(await MachineRecordsAsync());
    }

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Beklenen durum 15 saniyede oluşmadı.");
            await Task.Delay(50);
        }
    }

    private sealed class FakeMachine : IMachineConnector
    {
        public volatile bool Fail;
        public MachineSnapshot Next { get; set; } = new("HAT-01", true, 1000, 0);
        public bool Disposed { get; private set; }

        public Task<IReadOnlyList<MachineSnapshot>> ReadAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken) =>
            Fail
                ? Task.FromException<IReadOnlyList<MachineSnapshot>>(new IOException("ağ kablosu çıktı"))
                : Task.FromResult<IReadOnlyList<MachineSnapshot>>(new[] { Next });

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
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

    /// <summary>SignalR yerine: gönderilen mesajları sayar.</summary>
    private sealed class RecordingHubContext : IHubContext<LiveHub>, IHubClients, IClientProxy
    {
        private int _sent;
        public int Sent => _sent;

        IHubClients IHubContext<LiveHub>.Clients => this;
        IGroupManager IHubContext<LiveHub>.Groups => throw new NotSupportedException();

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sent);
            return Task.CompletedTask;
        }

        IClientProxy IHubClients<IClientProxy>.All => this;
        IClientProxy IHubClients<IClientProxy>.AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        IClientProxy IHubClients<IClientProxy>.Client(string connectionId) => this;
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => this;
        IClientProxy IHubClients<IClientProxy>.Group(string groupName) => this;
        IClientProxy IHubClients<IClientProxy>.GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> groupNames) => this;
        IClientProxy IHubClients<IClientProxy>.User(string userId) => this;
        IClientProxy IHubClients<IClientProxy>.Users(IReadOnlyList<string> userIds) => this;
    }
}
