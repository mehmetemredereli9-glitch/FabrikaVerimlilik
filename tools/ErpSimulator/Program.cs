// FabrikaVerimlilik sahte ERP'si. MES'in ERP ile konuştuğu iki ucu canlandırır:
//
//   ERP → MES  İş emirlerini MES'e gönderir:  PUT {mes}/api/v1/erp/work-orders/{no}   (X-Api-Key)
//   MES → ERP  Üretim teyitlerini alır:        POST /api/production-confirmations     (Bearer + Idempotency-Key)
//
// Tuşlar:  W yeni iş emri   U son iş emrini güncelle (sürüm+1)   C son iş emrini iptal et
//          D ERP'yi kapat / aç (503: MES yeniden denemeyi gösterir)   R sonraki teyidi reddet (422)
//          Q kapat
// Tarayıcıda http://localhost:5300 alınan teyitleri gösterir.
//
// Çalıştırma:  dotnet run --project tools/ErpSimulator
//              (MES:  dotnet run -- --Erp:Enabled=true)
// Anahtarlar MES'in geliştirme ayarlarıyla (appsettings.Development.json) aynıdır; yalnızca yerel deneme içindir.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FabrikaVerimlilik.ErpSimulator;

var settings = SimulatorSettings.From(args);
var state = new ErpState();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
builder.WebHost.UseUrls(settings.Url);
builder.Logging.ClearProviders();
var app = builder.Build();

// ---- MES → ERP: üretim teyidi ----
app.MapPost("/api/production-confirmations", async (HttpRequest request) =>
{
    if (request.Headers.Authorization.ToString() != $"Bearer {settings.OutboundKey}")
    {
        Out.Warn("Teyit reddedildi: geçersiz anahtar (401)");
        return Results.Unauthorized();
    }

    var key = request.Headers["Idempotency-Key"].ToString();
    if (string.IsNullOrWhiteSpace(key))
        return Results.Problem(title: "Idempotency-Key başlığı gerekli", statusCode: 400);

    if (state.Down)
    {
        Out.Warn($"ERP KAPALI: {key} alınmadı (503). MES sonra yeniden deneyecek.");
        return Results.Problem(title: "ERP bakımda (simülasyon)", statusCode: 503);
    }

    var body = await JsonSerializer.DeserializeAsync<JsonElement>(request.Body, json);
    Interlocked.Increment(ref state.Requests);

    if (state.TakeRejectNext())
    {
        Out.Error($"Teyit REDDEDİLDİ (422): {key} · simülasyon: malzeme ana verisi eksik");
        return Results.Problem(title: "Malzeme ana verisi eksik (simülasyon)", statusCode: 422);
    }

    var received = Received.From(key, body);
    if (!state.Confirmations.TryAdd(key, received))
    {
        // Aynı anahtar farklı değerlerle: 409 denirse MES "gönderildi" sayar ve fark sessizce kaybolur.
        var first = state.Confirmations[key];
        if (first with { At = received.At } != received)
        {
            Out.Error($"Teyit REDDEDİLDİ (422): {key} · daha önce farklı değerlerle alındı");
            return Results.Problem(title: "Bu anahtar farklı değerlerle daha önce alındı; ERP'deki kayıt değişmedi", statusCode: 422);
        }

        Interlocked.Increment(ref state.Duplicates);
        Out.Info($"Tekrar gelen teyit tanındı: {key} (409, ikinci kez işlenmedi)");
        return Results.Conflict(new { title = "Bu teyit zaten alındı", idempotencyKey = key });
    }

    Out.Success(received.ToString());
    // Kayıp yanıt denemesi (pilot): teyit işlendi ama yanıt gitmedi; MES aynı anahtarla yeniden göndermeli.
    if (state.TakeDropResponse())
        return Results.Problem(title: "Yanıt kayboldu (simülasyon)", statusCode: 503);
    return Results.Ok(new { received = true, erpDocument = $"CONF-{state.Confirmations.Count:00000}" });
});

// ---- Durum sayfası ----
app.MapGet("/", () => Results.Content(StatusPage.Render(state), "text/html; charset=utf-8"));

// ---- Durum sayfasındaki düğmeler (konsoldaki D / R tuşlarının aynısı) ----
// Yalnızca bu sayfanın kendi formundan gelen istek kabul edilir (başka bir sitenin formu bayrağı değiştiremez).
bool FromStatusPage(HttpRequest request) =>
    request.Headers.Origin.ToString() is var origin && (origin.Length == 0 || origin.TrimEnd('/') == settings.Url.TrimEnd('/'));

app.MapPost("/control/toggle-down", (HttpRequest request) =>
{
    if (!FromStatusPage(request))
        return Results.StatusCode(403);
    state.Down = !state.Down;
    Out.Warn(state.Down ? "ERP KAPATILDI (sayfadan): teyitler 503 alacak." : "ERP AÇILDI (sayfadan): bekleyen teyitler gelecek.");
    return Results.Redirect("/");
});

app.MapPost("/control/reject-next", (HttpRequest request) =>
{
    if (!FromStatusPage(request))
        return Results.StatusCode(403);
    state.RejectNext = true;
    Out.Warn("Sonraki teyit reddedilecek (422) (sayfadan).");
    return Results.Redirect("/");
});

// ---- Pilot koşucusu için: alınanların tamamı ve yanıt kaybı tetikleyicisi ----
app.MapGet("/state.json", () => Results.Json(new
{
    state.Requests, state.Duplicates, Confirmations = state.Confirmations.Values
}, json));
app.MapPost("/control/drop-response", (HttpRequest request) =>
{
    if (!FromStatusPage(request))
        return Results.StatusCode(403);
    state.DropNext();
    return Results.Ok();
});

await app.StartAsync();
ConsoleQuickEdit.Disable();
Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine();
Console.WriteLine($"  Sahte ERP çalışıyor: {settings.Url}   (teyitler tarayıcıda bu adreste)");
Console.WriteLine($"  MES: {settings.MesUrl}");
Console.WriteLine("  Tuşlar: W yeni iş emri · U güncelle · C iptal · D ERP kapat/aç · R sonraki teyidi reddet · Q kapat");
Console.WriteLine();

using var mes = new HttpClient { BaseAddress = new Uri(settings.MesUrl), Timeout = TimeSpan.FromSeconds(10) };
mes.DefaultRequestHeaders.Add("X-Api-Key", settings.InboundKey);
var orders = new WorkOrderBook();

// Açılışta her hatta bir iş emri (aynı gün yeniden açılırsa aynı numara + aynı sürüm: MES "zaten güncel" der).
_ = Task.Run(async () =>
{
    foreach (var order in orders.Initial())
    {
        for (var attempt = 1; attempt <= 30 && !await SendAsync(order, quietIfDown: attempt < 30); attempt++)
            await Task.Delay(TimeSpan.FromSeconds(2));
    }
});

// --headless: konsol yok (pilot koşucusu süreci öldürerek kapatır).
if (args.Contains("--headless"))
    await app.WaitForShutdownAsync();

while (!args.Contains("--headless"))
{
    var key = Console.IsInputRedirected ? 'Q' : char.ToUpperInvariant(Console.ReadKey(intercept: true).KeyChar);
    if (key == 'Q')
        break;
    switch (key)
    {
        case 'W': await SendAsync(orders.New(), quietIfDown: false); break;
        case 'U' when orders.Last is { } last: await SendAsync(orders.Update(last), quietIfDown: false); break;
        case 'C' when orders.Last is { } last: await SendAsync(orders.Cancel(last), quietIfDown: false); break;
        case 'D':
            state.Down = !state.Down;
            Out.Warn(state.Down ? "ERP KAPATILDI: teyitler 503 alacak." : "ERP AÇILDI: bekleyen teyitler gelecek.");
            break;
        case 'R':
            state.RejectNext = true;
            Out.Warn("Sonraki teyit reddedilecek (422).");
            break;
    }
}

Console.WriteLine("  Kapatılıyor...");
await app.StopAsync();
return;

async Task<bool> SendAsync(ErpWorkOrder order, bool quietIfDown)
{
    try
    {
        using var response = await mes.PutAsJsonAsync($"/api/v1/erp/work-orders/{Uri.EscapeDataString(order.OrderNo)}", order.Body(), json);
        var text = await response.Content.ReadAsStringAsync();
        var what = $"{order.OrderNo} · {order.ProductCode} · {order.LineCode} · {order.Quantity:N0} adet · sürüm {order.Revision}" +
                   (order.Cancelled ? " · İPTAL" : string.Empty);
        switch ((int)response.StatusCode)
        {
            case 201: Out.Success($"İş emri gönderildi → MES oluşturdu (201): {what}"); break;
            case 200: Out.Info($"İş emri gönderildi → MES: güncellendi / zaten güncel (200): {what}"); break;
            case 409: Out.Warn($"MES reddetti (409): {what} · {ProblemTitle(text)}"); break;
            case 401: Out.Error("MES anahtarı kabul etmedi (401): Erp:InboundApiKey ile simülatörün anahtarı aynı mı?"); break;
            default: Out.Error($"MES {(int)response.StatusCode}: {what} · {Shorten(text)}"); break;
        }
        return true;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        if (!quietIfDown)
            Out.Error($"MES'e ulaşılamadı ({settings.MesUrl}): {ex.Message}");
        return false;
    }
}

static string ProblemTitle(string body)
{
    try
    {
        var root = JsonDocument.Parse(body).RootElement;
        return (root.TryGetProperty("detail", out var detail) ? detail.GetString() : null)
               ?? root.GetProperty("title").GetString() ?? body;
    }
    catch (JsonException) { return Shorten(body); }
    catch (KeyNotFoundException) { return Shorten(body); }
    catch (InvalidOperationException) { return Shorten(body); }
}

static string Shorten(string text) => text.Length <= 200 ? text : text[..200] + "…";

namespace FabrikaVerimlilik.ErpSimulator
{
    internal sealed record SimulatorSettings(string Url, string MesUrl, string InboundKey, string OutboundKey)
    {
        public static SimulatorSettings From(string[] args)
        {
            string Arg(string name, string fallback)
            {
                var i = Array.IndexOf(args, name);
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
            }
            return new SimulatorSettings(
                Arg("--url", "http://localhost:5300"),
                Arg("--mes", "http://localhost:5277"),
                Arg("--inbound-key", "dev-erp-to-mes-key-yalnizca-gelistirme"),
                Arg("--outbound-key", "dev-mes-to-erp-key-yalnizca-gelistirme"));
        }
    }

    /// <summary>ERP'nin bellekteki durumu: alınan teyitler (Idempotency-Key → teyit) ve hata simülasyonu bayrakları.</summary>
    internal sealed class ErpState
    {
        private int _rejectNext;
        private int _dropNext;
        public int Requests;
        public int Duplicates;
        public void DropNext() => Interlocked.Exchange(ref _dropNext, 1);
        public bool TakeDropResponse() => Interlocked.Exchange(ref _dropNext, 0) == 1;
        public volatile bool Down;
        public ConcurrentDictionary<string, Received> Confirmations { get; } = new();

        public bool RejectNext
        {
            get => Volatile.Read(ref _rejectNext) == 1;
            set => Interlocked.Exchange(ref _rejectNext, value ? 1 : 0);
        }

        public bool TakeRejectNext() => Interlocked.Exchange(ref _rejectNext, 0) == 1;
    }

    internal sealed record Received(string Key, DateTime At, string Type, int Sequence, string? WorkOrderNo, string LineCode,
        string ShiftCode, int Good, int Scrap, double Oee)
    {
        public static Received From(string key, JsonElement body)
        {
            string Text(string name) => body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            int Int(string name) => body.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;
            double Dbl(string name) => body.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;
            return new Received(key, DateTime.Now, Text("type"), Int("sequence"), Text("workOrderNo") is { Length: > 0 } w ? w : null,
                Text("lineCode"), Text("shiftCode"), Int("goodQuantity"), Int("scrapQuantity"), Dbl("oee"));
        }

        public override string ToString()
        {
            var kind = Type == "ProductionConfirmationCancelled" ? "İPTAL" : Sequence > 1 ? $"DÜZELTME #{Sequence}" : "TEYİT";
            return $"{kind} alındı: {LineCode} · {ShiftCode} · iş emri {WorkOrderNo ?? "-"} · {Good:N0} iyi / {Scrap:N0} fire · OEE %{Oee:0.0}  [{Key}]";
        }
    }

    internal sealed record ErpWorkOrder(string OrderNo, string ProductCode, string ProductName, string LineCode, int Quantity,
        DateOnly DueDate, int Revision, bool Cancelled = false)
    {
        public object Body() => new { productCode = ProductCode, productName = ProductName, lineCode = LineCode, quantity = Quantity,
            dueDate = DueDate.ToString("yyyy-MM-dd"), revision = Revision, cancelled = Cancelled };
    }

    /// <summary>Gönderilen iş emirleri ve örnek ürünler.</summary>
    internal sealed class WorkOrderBook
    {
        private static readonly (string Code, string Name, string Line)[] Products =
        {
            ("PRD-A100", "Ön panel braketi", "HAT-01"),
            ("PRD-A140", "Yan destek sacı", "HAT-01"),
            ("PRD-B220", "Montaj kelepçesi", "HAT-02"),
            ("PRD-B260", "Bağlantı plakası", "HAT-02"),
            ("PRD-C310", "Sensör gövdesi", "HAT-03"),
            ("PRD-C350", "Kapak contası", "HAT-03")
        };

        private readonly Random _random = new();
        private int _sequence;
        public ErpWorkOrder? Last { get; private set; }

        public IEnumerable<ErpWorkOrder> Initial()
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            foreach (var (code, name, line) in Products.Where((_, i) => i % 2 == 0))
                yield return Last = new ErpWorkOrder($"WO-{today:yyMMdd}-{line.Replace("-", "")}", code, name, line,
                    line == "HAT-03" ? 900 : 1500, today.AddDays(2), 1);
        }

        public ErpWorkOrder New()
        {
            var (code, name, line) = Products[_random.Next(Products.Length)];
            var today = DateOnly.FromDateTime(DateTime.Now);
            return Last = new ErpWorkOrder($"WO-{DateTime.Now:yyMMddHHmm}-{++_sequence:00}", code, name, line,
                _random.Next(4, 20) * 100, today.AddDays(_random.Next(1, 6)), 1);
        }

        public ErpWorkOrder Update(ErpWorkOrder order) =>
            Last = order with { Quantity = order.Quantity + 200, DueDate = order.DueDate.AddDays(1), Revision = order.Revision + 1 };

        public ErpWorkOrder Cancel(ErpWorkOrder order) => Last = order with { Cancelled = true, Revision = order.Revision + 1 };
    }

    internal static class Out
    {
        private static readonly object Gate = new();
        public static void Success(string m) => Write(m, ConsoleColor.Green);
        public static void Info(string m) => Write(m, ConsoleColor.Cyan);
        public static void Warn(string m) => Write(m, ConsoleColor.Yellow);
        public static void Error(string m) => Write(m, ConsoleColor.Red);

        private static void Write(string message, ConsoleColor color)
        {
            lock (Gate)
            {
                Console.ForegroundColor = color;
                Console.WriteLine($"  {DateTime.Now:HH:mm:ss}  {message}");
                Console.ResetColor();
            }
        }
    }

    internal static class StatusPage
    {
        public static string Render(ErpState state)
        {
            var rows = new StringBuilder();
            foreach (var r in state.Confirmations.Values.OrderByDescending(r => r.At))
            {
                rows.Append("<tr><td>").Append(r.At.ToString("HH:mm:ss")).Append("</td><td>")
                    .Append(WebUtility.HtmlEncode(r.Type == "ProductionConfirmationCancelled" ? "İptal" : r.Sequence > 1 ? $"Düzeltme #{r.Sequence}" : "Teyit"))
                    .Append("</td><td>").Append(WebUtility.HtmlEncode(r.LineCode))
                    .Append("</td><td>").Append(WebUtility.HtmlEncode(r.ShiftCode))
                    .Append("</td><td>").Append(WebUtility.HtmlEncode(r.WorkOrderNo ?? "-"))
                    .Append("</td><td class=n>").Append(r.Good.ToString("N0"))
                    .Append("</td><td class=n>").Append(r.Scrap.ToString("N0"))
                    .Append("</td><td class=n>%").Append(r.Oee.ToString("0.0"))
                    .Append("</td><td><code>").Append(WebUtility.HtmlEncode(r.Key)).Append("</code></td></tr>");
            }
            var status = state.Down ? "<b style=color:#b91c1c>KAPALI (503)</b>" : "<b style=color:#15803d>AÇIK</b>";
            var reject = state.RejectNext ? " · <b style=color:#b45309>Sonraki teyit reddedilecek (422)</b>" : string.Empty;
            var toggle = state.Down ? "ERP'yi aç" : "ERP'yi kapat (503)";
            return $$"""
                <!doctype html><html lang="tr"><head><meta charset="utf-8"><meta http-equiv="refresh" content="3">
                <title>Sahte ERP</title><style>
                body{font-family:system-ui,sans-serif;margin:2rem;color:#0f172a;background:#f8fafc}
                table{border-collapse:collapse;width:100%;background:#fff}td,th{border-bottom:1px solid #e2e8f0;padding:.45rem .6rem;text-align:left;font-size:.9rem}
                th{background:#f1f5f9}.n{text-align:right;font-variant-numeric:tabular-nums}code{font-size:.8rem}
                form{display:inline}button{font:inherit;padding:.4rem .8rem;margin:0 .4rem 1rem 0;border:1px solid #cbd5e1;border-radius:.4rem;background:#fff;cursor:pointer}
                </style></head><body>
                <h2>Sahte ERP · üretim teyitleri</h2>
                <p>Durum: {{status}}{{reject}} · Alınan teyit: <b>{{state.Confirmations.Count}}</b> · Sayfa 3 sn'de bir yenilenir.</p>
                <form method=post action=/control/toggle-down><button>{{toggle}}</button></form><form method=post action=/control/reject-next><button>Sonraki teyidi reddet (422)</button></form>
                <table><thead><tr><th>Saat</th><th>Tür</th><th>Hat</th><th>Vardiya</th><th>İş emri</th><th class=n>İyi</th><th class=n>Fire</th><th class=n>OEE</th><th>Idempotency-Key</th></tr></thead>
                <tbody>{{rows}}</tbody></table></body></html>
                """;
        }
    }

    /// <summary>Windows konsolunda QuickEdit (fareyle seçim) modunu kapatır: pencereye tıklamak programı dondurmaz.</summary>
    internal static partial class ConsoleQuickEdit
    {
        private const int StdInputHandle = -10;
        private const uint EnableQuickEditMode = 0x0040;
        private const uint EnableExtendedFlags = 0x0080;

        public static void Disable()
        {
            if (!OperatingSystem.IsWindows() || Console.IsInputRedirected)
                return;
            var handle = GetStdHandle(StdInputHandle);
            if (GetConsoleMode(handle, out var mode))
                SetConsoleMode(handle, (mode & ~EnableQuickEditMode) | EnableExtendedFlags);
        }

        [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
        private static partial nint GetStdHandle(int handle);

        [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static partial bool GetConsoleMode(nint handle, out uint mode);

        [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static partial bool SetConsoleMode(nint handle, uint mode);
    }
}
