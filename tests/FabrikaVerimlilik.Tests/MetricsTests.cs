using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>İzleme ölçümleri gerçekten üretiliyor mu? (OpenTelemetry bunları dışarı aktarır.)</summary>
public class MetricsTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");
    private readonly TestDatabase _database = new();
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly AppMetrics _metrics;
    private readonly MeterListener _listener = new();
    private readonly ConcurrentBag<(string Name, double Value, Dictionary<string, object?> Tags)> _measurements = new();

    public MetricsTests()
    {
        var factory = _services.GetRequiredService<IMeterFactory>();
        _metrics = new AppMetrics(factory);

        // Yalnızca bu testin fabrikasından gelen ölçümler (paralel testler birbirini etkilemesin).
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == AppMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _listener.Start();

        using var db = _database.CreateContext();
        db.ProductionLines.Add(new ProductionLine { Code = "HAT-01", Name = "HAT-01", IsActive = true });
        db.SaveChanges();
    }

    private void Record(Instrument i, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var t in tags) dict[t.Key] = t.Value;
        _measurements.Add((i.Name, value, dict));
    }

    public void Dispose()
    {
        _listener.Dispose();
        _services.Dispose();
        _database.Dispose();
    }

    private async Task<ShiftClosureResult> CloseAsync(int downtime = 20)
    {
        await using var db = _database.CreateContext();
        return await new ShiftClosureService(db, new AuditTrail(db), null, _metrics).CloseShiftAsync(
            new CloseShiftRequest(null, null, "HAT-01", 480, 440, 6, downtime, null, new DateOnly(2026, 12, 1), 1), Actor);
    }

    private int Count(string name, string result) =>
        _measurements.Count(m => m.Name == name && Equals(m.Tags.GetValueOrDefault("result"), result));

    [Fact]
    public async Task ShiftClosures_AreCountedByResult_AndOeeIsRecorded()
    {
        await CloseAsync();                 // kapatıldı
        await CloseAsync();                 // aynı vardiya, kilitli: çakışma
        await CloseAsync(downtime: 999);    // geçersiz değer: reddedildi

        Assert.Equal(1, Count("fv.shift_closures", "closed"));
        Assert.Equal(1, Count("fv.shift_closures", "conflict"));
        Assert.Equal(1, Count("fv.shift_closures", "rejected"));
        var oee = Assert.Single(_measurements, m => m.Name == "fv.shift_closure.oee");
        Assert.Equal(90.4, oee.Value, precision: 1);
        Assert.Equal("HAT-01", oee.Tags["line"]);
    }

    [Fact]
    public async Task Logins_AreCounted_WithoutUserNames()
    {
        await using (var db = _database.CreateContext())
        {
            await new UserAuthService(db, NullLogger<UserAuthService>.Instance, null, _metrics).ValidateCredentialsAsync("olmayan.kullanici", "x");
        }

        var login = Assert.Single(_measurements, m => m.Name == "fv.logins");
        Assert.Equal("invalid", login.Tags["result"]);
        Assert.DoesNotContain(login.Tags.Values, v => Equals(v, "olmayan.kullanici")); // kişisel veri etikette yok
    }
}
