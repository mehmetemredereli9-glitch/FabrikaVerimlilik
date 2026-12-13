using System.Collections.Concurrent;
using System.Text.Json;
using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

// Herkese açık demo tek süreçte çalışır (Render "free": ikinci servis yok). tools/ErpSimulator ve tools/PlcSimulator'ın
// küçük karşılıkları buradadır; yalnızca Demo:InProcessSimulators=true iken kaydedilir.

public static class InProcessSimulators
{
    public const string ConfirmationPath = "/api/production-confirmations";

    public static bool Enabled(IConfiguration config) => config.GetValue<bool>("Demo:InProcessSimulators");

    /// <summary>Sahte ERP'nin teyit ucu: tools/ErpSimulator ile aynı yol ve yanıtlar (401 / 400 / 503 / 409 / 422 / 200).</summary>
    public static void MapDemoErp(this IEndpointRouteBuilder app) =>
        app.MapPost(ConfirmationPath, (HttpRequest request, JsonElement body, DemoErpState state, IOptions<ErpOptions> options) =>
        {
            var expected = options.Value.OutboundApiKey;
            if (string.IsNullOrWhiteSpace(expected) || request.Headers.Authorization.ToString() != $"Bearer {expected}")
                return Results.Unauthorized();

            var key = request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(key))
                return Results.Problem(title: "Idempotency-Key başlığı gerekli", statusCode: 400);
            if (state.TakeOutage(key))
                return Results.Problem(title: "ERP bakımda (simülasyon)", statusCode: 503);
            switch (state.Accept(key, body))
            {
                case StatusCodes.Status409Conflict:
                    return Results.Conflict(new { title = "Bu teyit zaten alındı", idempotencyKey = key });
                case StatusCodes.Status422UnprocessableEntity:
                    return Results.Problem(title: DemoErpState.DifferentContent, statusCode: 422);
            }

            return Results.Ok(new { received = true, erpDocument = $"CONF-{state.Received.Count:00000}" });
        }).AllowAnonymous().ExcludeFromDescription();
}

/// <summary>Sahte ERP'nin bellekteki durumu.</summary>
public sealed class DemoErpState
{
    private int _outagesLeft;
    private string? _outageKey;

    public const string DifferentContent = "Bu anahtar farklı değerlerle daha önce alındı; ERP'deki kayıt değişmedi";

    public ConcurrentDictionary<string, string> Received { get; } = new();

    // messageId / occurredAt yeniden girişte değişir; karşılaştırılan yalnızca iş değerleridir.
    private static readonly string[] Business = { "type", "workOrderNo", "goodQuantity", "scrapQuantity", "plannedQuantity", "downtimeMinutes" };

    /// <summary>200: ilk kez; 409: aynı teyit tekrar geldi; 422: aynı anahtar, farklı değerler (ör. yedekten dönüş sonrası).</summary>
    public int Accept(string key, JsonElement body)
    {
        var content = string.Join('|', Business.Select(name => body.TryGetProperty(name, out var v) ? v.ToString() : ""));
        var stored = Received.GetOrAdd(key, content);
        return ReferenceEquals(stored, content) ? 200 : stored == content ? 409 : 422;
    }

    /// <summary>
    /// Bu anahtar ilk <paramref name="times"/> denemede 503 alır: ziyaretçi "Bekliyor" durumunu ve yeniden denemeyi görür
    /// (10+20+40+80+160 sn ≈ 5 dakika), sonra teyit gider.
    /// </summary>
    public void SimulateOutage(string key, int times = 5)
    {
        _outageKey = key;
        _outagesLeft = times;
    }

    public bool TakeOutage(string key) => key == _outageKey && Interlocked.Decrement(ref _outagesLeft) >= 0;
}

/// <summary>
/// Açılışta "ERP iş emri gönderdi, MES üretim teyidi döndü" akışını kurar: hat başına bir iş emri (iş emri servisiyle)
/// ve son iki kapanışın yeniden kilitlenmesi; teyitleri normal outbox kuralı (ErpOutboxInterceptor) üretir.
/// </summary>
public sealed class DemoErpSeeder(IServiceScopeFactory scopes, DemoErpState state, TimeProvider clock,
    ILogger<DemoErpSeeder> logger) : BackgroundService
{
    private static readonly (string Line, string Code, string Name)[] Products =
    {
        ("HAT-01", "PRD-A140", "Yan destek sacı"),
        ("HAT-02", "PRD-B260", "Bağlantı plakası"),
        ("HAT-03", "PRD-C350", "Kapak contası")
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await SeedAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Demo ERP verisi kurulamadı"); // demo süsü; uygulama çalışmaya devam eder
        }
    }

    private async Task SeedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.ErpOutbox.AnyAsync(cancellationToken))
            return;

        var orders = scope.ServiceProvider.GetRequiredService<WorkOrderService>();
        var today = clock.FactoryToday();
        foreach (var (line, code, name) in Products)
        {
            var orderNo = $"WO-{today:yyMMdd}-{line.Replace("-", "")}";
            await orders.UpsertFromErpAsync(orderNo,
                new WorkOrderUpsert(code, name, line, 1500, today.AddDays(5), 1), cancellationToken);

            var closures = await db.ShiftClosures.Where(c => c.LineCode == line && c.IsLocked)
                .OrderByDescending(c => c.ClosedAt).Take(2).ToListAsync(cancellationToken);
            foreach (var closure in closures)
            {
                closure.IsLocked = false;
                closure.WorkOrderNo = orderNo;
            }
            await db.SaveChangesAsync(cancellationToken);

            if (line == "HAT-03" && closures.Count > 0)
                state.SimulateOutage($"{ErpOutboxInterceptor.AggregateKey(closures[0])}:1");
            foreach (var closure in closures)
                closure.IsLocked = true;
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

/// <summary>
/// OPC UA yerine rastgele çalış / dur sinyali. Ortalama 4 dakika çalışma, 45 saniye duruş.
/// HAT-03 duruşta başlar: makine kartı ve otomatik duruş kaydı açılışta hemen görünür.
/// </summary>
public sealed class DemoMachineConnector(TimeProvider clock) : IMachineConnector
{
    private readonly Dictionary<string, (bool Running, long Count, int Reason)> _lines = new();
    private DateTime? _lastRead;

    public Task<IReadOnlyList<MachineSnapshot>> ReadAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        var now = clock.UtcNowDateTime();
        var seconds = _lastRead is { } last ? Math.Clamp((now - last).TotalSeconds, 0, 60) : 0;
        _lastRead = now;

        var snapshots = new List<MachineSnapshot>(lines.Count);
        foreach (var line in lines)
        {
            if (!_lines.TryGetValue(line, out var s))
                s = line == "HAT-03" ? (false, 4200, 2) : (true, 5000 + Random.Shared.Next(500), 0);
            else if (Random.Shared.NextDouble() < seconds / (s.Running ? 240 : 45))
                s = (!s.Running, s.Count, s.Running ? Random.Shared.Next(1, 6) : 0);
            if (s.Running)
                s.Count += (long)Math.Round(seconds / 4);
            _lines[line] = s;
            snapshots.Add(new MachineSnapshot(line, s.Running, s.Count, s.Reason));
        }
        return Task.FromResult<IReadOnlyList<MachineSnapshot>>(snapshots);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
