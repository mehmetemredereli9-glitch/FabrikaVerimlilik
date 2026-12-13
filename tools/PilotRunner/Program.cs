// Hızlandırılmış pilot SİMÜLASYONU. Gerçek fabrika pilotu DEĞİLDİR (docs/PILOT-RAPORU.md).
//
// Ayrı süreçler: uygulama (ortam "Simulation"), tools/PlcSimulator (OPC UA, --scripted), tools/ErpSimulator (HTTP, --headless).
// Simülasyon saati olaydan olaya atlar; sabit tohum aynı olay listesini üretir.
//
//   dotnet run -c Release --project tools/PilotRunner -- [--days 30] [--seed 42] [--out artifacts/pilot]
// Çıkış kodu: veri bütünlüğü ölçütlerinden biri tutmazsa 1.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.PilotRunner;
using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Services.Backup;
using Microsoft.EntityFrameworkCore;

var inv = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = inv;

string Arg(string name, string fallback) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? fallback;
var days = int.Parse(Arg("--days", "30"), inv);
var seed = int.Parse(Arg("--seed", "42"), inv);

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root is not null && !File.Exists(Path.Combine(root.FullName, "FabrikaVerimlilik.csproj")))
    root = root.Parent;
var repo = root?.FullName ?? throw new InvalidOperationException("Depo kökü bulunamadı.");
var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
string Dll(string folder, string name) => Path.Combine(repo, folder, "bin", configuration, "net10.0", name + ".dll");

var outDir = Path.GetFullPath(Arg("--out", Path.Combine(repo, "artifacts", "pilot")));
var work = Path.Combine(outDir, "work");
if (Directory.Exists(work))
    Directory.Delete(work, recursive: true);
Directory.CreateDirectory(work);

const string AppUrl = "http://localhost:5399", ErpUrl = "http://localhost:5398", PlcUrl = "opc.tcp://localhost:4899";
var databasePath = Path.Combine(work, "pilot.db");
var backups = Path.Combine(work, "backups");
var appLog = Path.Combine(outDir, "uygulama.log");
var plcLog = Path.Combine(outDir, "plc.log");
var erpLog = Path.Combine(outDir, "erp.log");
foreach (var log in new[] { appLog, plcLog, erpLog })
    File.Delete(log);

FactoryTime.Configure("Europe/Istanbul");
var start = FactoryTime.ToUtc(new DateTime(2026, 11, 2, 8, 0, 0));
var end = start.AddDays(days);
var now = start;

var clockPath = Path.Combine(work, "clock.bin");
File.WriteAllBytes(clockPath, BitConverter.GetBytes(now.Ticks));
using var clockFile = SimulationClock.Open(clockPath);
using var clockView = clockFile.CreateViewAccessor(0, sizeof(long));
using var clock = new SimulationClock(clockPath);

var encryptionKey = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
var inboundKey = "pilot-" + Guid.NewGuid().ToString("N");
var outboundKey = "pilot-" + Guid.NewGuid().ToString("N");
var initialPassword = "Ilk-" + Guid.NewGuid().ToString("N")[..12] + "7a";
var password = "Pilot-" + Guid.NewGuid().ToString("N")[..12] + "7a";
var metricsToken = Guid.NewGuid().ToString("N");
var appEnv = new Dictionary<string, string>
{
    ["ASPNETCORE_ENVIRONMENT"] = SimulationClock.EnvironmentName,
    ["ASPNETCORE_URLS"] = AppUrl,
    ["Simulation__ClockFile"] = clockPath,
    ["Security__AllowHttp"] = "true",
    ["Security__LoginRateLimitPerMinute"] = "1000",
    ["Seed__InitialPassword"] = initialPassword,
    ["ConnectionStrings__DefaultConnection"] = $"Data Source={databasePath}",
    ["Storage__BackupDirectory"] = backups,
    ["Storage__DataProtectionKeys"] = Path.Combine(work, "keys"),
    ["Backup__Enabled"] = "true",
    ["Backup__EncryptionKey"] = encryptionKey,
    ["Machines__Enabled"] = "true",
    ["Machines__Endpoint"] = PlcUrl,
    ["Machines__PollSeconds"] = "1",
    ["Machines__Security__AutoAcceptUntrustedCertificates"] = "true",
    ["Machines__Security__PkiPath"] = Path.Combine(work, "pki"),
    ["Erp__Enabled"] = "true",
    ["Erp__BaseUrl"] = ErpUrl,
    ["Erp__PollSeconds"] = "1",
    ["Erp__InboundApiKey"] = inboundKey,
    ["Erp__OutboundApiKey"] = outboundKey,
    ["Monitoring__Enabled"] = "true",
    ["Monitoring__Token"] = metricsToken
};

// ---------------------------------------------------------------- senaryo (tohum sabit)
var random = new Random(seed);
double Exp(double mean) => -mean * Math.Log(1 - random.NextDouble());
DateTime Whole(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

var lines = new[] { new Line("HAT-01", 60), new Line("HAT-02", 55), new Line("HAT-03", 45) };
foreach (var line in lines)
    line.Start(start);

var tag = 0;
var failures = new List<Failure>();
// Sabit olay: vardiya sınırını (ve kapanışı) aşan bir duruş.
var spanning = new Failure("HAT-02", start.AddMinutes(8 * 60 - 5), start.AddMinutes(8 * 60 + 25), 4, false, ++tag);
failures.Add(spanning);
foreach (var line in lines)
{
    var t = start;
    while (true)
    {
        var begin = Whole(t.AddMinutes(5 + Exp(360)));
        var stop = Whole(begin.AddMinutes(1 + Exp(17)));
        t = stop;
        if (stop >= end.AddMinutes(-30))
            break;
        if (line.Code != spanning.Line || stop < spanning.Start.AddMinutes(-5) || begin > spanning.End.AddMinutes(5))
            failures.Add(new Failure(line.Code, begin, stop, random.Next(1, 6), false, ++tag));
    }
    // PLC'nin görmediği duruşlar (ayar, malzeme bekleme): operatör tabletten girer. Günde ~1.
    for (var day = 0; day < days; day++)
    {
        var begin = Whole(start.AddDays(day).AddMinutes(random.Next(30, 1380)));
        var stop = begin.AddMinutes(random.Next(5, 21));
        if (!failures.Any(f => f.Line == line.Code && begin < f.End.AddMinutes(2) && stop > f.Start.AddMinutes(-2)))
            failures.Add(new Failure(line.Code, begin, stop, 0, true, ++tag));
    }
}

var shifts = new List<ShiftTruth>();
var scraps = new List<(DateTime At, ShiftTruth Shift, int Units, int Tag)>();
var queue = new PriorityQueue<Func<Task>, (long, int)>();
var sequence = 0;
void At(DateTime time, Func<Task> action) => queue.Enqueue(action, (time.Ticks, sequence++));

var timeline = new List<string>();
void Note(string text)
{
    var entry = $"| {(now - start).TotalDays + 1:00.00} | {now.ToFactoryLocal():dd.MM HH:mm} | {text} |";
    timeline.Add(entry);
    Console.WriteLine($"  gün {(now - start).TotalDays + 1,5:0.00}  {text}");
}

// ---------------------------------------------------------------- süreçler
Child? app = null, plc = null, erp = null;
var client = new Client(AppUrl, initialPassword, password);
using var control = new HttpClient { BaseAddress = new Uri(ErpUrl), Timeout = TimeSpan.FromSeconds(10) };
var probe = new HttpClient { BaseAddress = new Uri(AppUrl), Timeout = TimeSpan.FromSeconds(5) };

AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={databasePath};Pooling=False").Options);

async Task<bool> WaitAsync(Func<Task<bool>> condition, double seconds)
{
    var watch = Stopwatch.StartNew();
    while (watch.Elapsed.TotalSeconds < seconds)
    {
        if (await condition())
            return true;
        await Task.Delay(100);
    }
    return false;
}

async Task<double> StartAppAsync()
{
    var watch = Stopwatch.StartNew();
    app = new Child(Dll("", "FabrikaVerimlilik"), repo, appLog, [], appEnv);
    if (!await WaitAsync(async () =>
    {
        try { return (await probe.GetAsync("/health")).IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) { return false; }
    }, 90))
        throw new InvalidOperationException($"Uygulama açılmadı; bkz. {appLog}");
    return watch.Elapsed.TotalSeconds;
}

string PlcState(Line l) => $"{l.Code} {(l.Running ? 1 : 0)} {l.Counter(now)} {l.Reason} {now.Ticks}";

void StartPlc()
{
    plc = new Child(Dll("tools/PlcSimulator", "PlcSimulator"), repo, plcLog, ["--scripted", "--port", "4899"]);
    foreach (var line in lines)
        plc.Send(PlcState(line));
    plc.Send("go", "ready");
}

void Push()
{
    if (plc is null)
        return;
    foreach (var line in lines)
        plc.Send(PlcState(line), "ok");
}

var missedAcks = 0;
var machineReady = false; // bağlantı kurulu mu (koptuktan sonra yeniden bağlanana kadar false)

/// MES, makinenin yeni durumunu kayda geçirene kadar saati ilerletme.
async Task AckAsync(Line line)
{
    Push();
    if (app is null || !machineReady)
        return;
    var stopped = !line.Running;
    if (!await WaitAsync(async () =>
    {
        await using var db = Db();
        var open = await db.OperationTaskRecords.AnyAsync(r => r.LineCode == line.Code && r.Owner == MachineSignals.Owner
                                                               && r.ImpactMinutesOrQty == 0 && r.ShiftClosureId == null);
        return open == stopped;
    }, 8))
    {
        missedAcks++;
        Note($"UYARI: {line.Code} {(stopped ? "duruşu" : "çalışması")} MES'e yansımadı");
    }
}

DateTime LastBackup() => BackupFiles.List(backups).FirstOrDefault()?.CreatedUtc ?? DateTime.MinValue;
var maxBackupGap = TimeSpan.Zero;
var backupCount = 0;

void SetClock(DateTime time)
{
    now = time;
    clockView.Write(0, time.Ticks);
}

async Task SettleAsync()
{
    if (app is null)
        return;
    var last = LastBackup();
    if (now - last >= TimeSpan.FromMinutes(14.25))
    {
        if (await WaitAsync(() => Task.FromResult(LastBackup() > last), 10))
        {
            backupCount++;
            if (last > DateTime.MinValue && LastBackup() - last > maxBackupGap)
                maxBackupGap = LastBackup() - last;
        }
    }
    await WaitAsync(async () =>
    {
        await using var db = Db();
        return !await db.ErpOutbox.AnyAsync(m => m.Status == ErpOutboxStatus.Pending && m.NextAttemptAt <= now);
    }, 5);
}

async Task AdvanceAsync(DateTime target)
{
    while (now < target)
    {
        var next = target;
        if (app is not null)
        {
            var due = LastBackup().AddMinutes(14.3);
            if (due > now && due < next)
                next = due;
            else if (due <= now && now.AddMinutes(1) < next)
                next = now.AddMinutes(1);
        }
        SetClock(next);
        await SettleAsync();
    }
}

// ---------------------------------------------------------------- operatör ve mühendis
var operatorLedger = new List<(string Category, string Title, string Line, int Value)>();
var closureLedger = new List<(ShiftTruth Shift, int Scrap, int Downtime)>();
var closureErrors = 0;
var stopCounters = new List<(string Line, DateTime At, long Counter)>();

async Task OperatorAsync(string category, string title, string line, int value)
{
    if (app is null)
    {
        At(now.AddMinutes(11), () => OperatorAsync(category, title, line, value));
        return;
    }
    if (await client.OperatorRecordAsync(category, title, line, value))
        operatorLedger.Add((category, title, line, value));
    else
        Note($"UYARI: operatör girişi reddedildi: {title}");
}

async Task SubmitClosureAsync(ShiftTruth shift, int scrap, int downtime)
{
    var (status, body) = await client.CloseShiftAsync(new
    {
        shiftDate = shift.Date.ToString("yyyy-MM-dd"), shiftNo = shift.ShiftNo, lineCode = shift.Line,
        producedUnits = shift.Produced, scrapUnits = Math.Min(scrap, (int)shift.Produced), downtimeMinutes = downtime
    });
    if ((int)status != 201)
    {
        closureErrors++;
        Note($"UYARI: kapanış {shift.Code} {shift.Line} → {(int)status} {body[..Math.Min(body.Length, 200)]}");
    }
}

async Task CloseAsync(ShiftTruth shift)
{
    if (app is null)
    {
        At(now.AddMinutes(11), () => CloseAsync(shift));
        return;
    }
    await using var db = Db();
    var suggestion = await new ShiftClosureService(db, null!, clock).SuggestAsync(shift.Line, ShiftCalendar.Of(shift.Date, shift.ShiftNo));
    var downtime = Math.Min(480, suggestion.DowntimeMinutes);
    await SubmitClosureAsync(shift, suggestion.ScrapUnits, downtime);
    closureLedger.Add((shift, suggestion.ScrapUnits, downtime));
}

// ---------------------------------------------------------------- olaylar
foreach (var f in failures)
{
    var line = lines.Single(l => l.Code == f.Line);
    At(f.Start, async () =>
    {
        if (f.Manual) { line.SetManual(now, true); Push(); return; }
        line.Stop(now, f.Reason);
        stopCounters.Add((line.Code, now, line.Counter(now)));
        await AckAsync(line);
    });
    At(f.End, async () =>
    {
        if (f.Manual)
        {
            line.SetManual(now, false);
            Push();
            await OperatorAsync("Duruş", $"Pilot duruş {f.Tag}: ayar / malzeme bekleme", f.Line, f.Minutes);
            return;
        }
        line.Resume(now);
        await AckAsync(line);
    });
}

for (var i = 0; i < days * 3; i++)
{
    var window = ShiftCalendar.Containing(start.AddHours(8 * i + 1));
    var delay = i == 0 ? 10 : random.Next(3, 31);
    foreach (var line in lines)
    {
        var shift = new ShiftTruth { Line = line.Code, Code = window.Code, Date = window.Date, ShiftNo = window.ShiftNo, EndUtc = window.EndUtc };
        shifts.Add(shift);
        At(window.EndUtc, async () =>
        {
            shift.Produced = line.ShiftProduced(now);
            Push();
            // Sınırda süren duruşu MES'in bölmesi beklenir (gerçekte kapanış dakikalar sonra, okuma 2 sn'de bir).
            if (app is null || !machineReady || line.Running)
                return;
            if (!await WaitAsync(async () =>
            {
                await using var db = Db();
                return !await db.OperationTaskRecords.AnyAsync(r => r.LineCode == line.Code && r.Owner == MachineSignals.Owner
                    && r.ImpactMinutesOrQty == 0 && r.ShiftClosureId == null && r.CreatedAt < now);
            }, 8))
            {
                missedAcks++;
                Note($"UYARI: {line.Code} duruşu vardiya sınırında bölünmedi");
            }
        });
        At(window.EndUtc.AddMinutes(delay), () => CloseAsync(shift));
        for (var n = random.Next(1, 4); n > 0; n--)
        {
            var entry = (At: window.StartUtc.AddMinutes(random.Next(10, 470)), Shift: shift, Units: random.Next(2, 31), Tag: ++tag);
            scraps.Add(entry);
            At(entry.At, () =>
            {
                entry.Shift.Scrap += entry.Units;
                return OperatorAsync("Fire", $"Pilot fire {entry.Tag}: ölçü dışı parça", entry.Shift.Line, entry.Units);
            });
        }
    }
}

// Saatte bir: ekran + sağlık + /metrics (izleme aracının göreceği değerler).
var metrics = new Metrics();
async Task ScrapeAsync()
{
    if (app is not null)
        metrics.Add(await client.MetricsAsync(metricsToken));
}
for (var t = start.AddHours(1); t < end; t = t.AddHours(1))
    At(t, async () => { if (app is not null) { await client.BrowseAsync(); await ScrapeAsync(); } });

// Kesintiler: koşunun sabit oranlarında.
DateTime Point(double fraction) => start.AddMinutes(Math.Round(days * 1440 * fraction));
// Her ERP kesintisi bir vardiya sonunu kapsar: kapanış teyitleri kesintiye denk gelmeli.
var longFrom = ShiftCalendar.Containing(Point(0.27)).EndUtc.AddMinutes(-20);
var shortFrom = ShiftCalendar.Containing(Point(0.74)).EndUtc.AddMinutes(1);
var outages = new List<(DateTime From, DateTime To)> { (longFrom, longFrom.AddMinutes(120)), (shortFrom, shortFrom.AddMinutes(30)) };
var toggle = async (string text) =>
{
    await control.PostAsync("/control/toggle-down", null);
    Note(text);
};
foreach (var (from, to) in outages)
{
    At(from, () => toggle($"ERP kesintisi başladı ({(to - from).TotalMinutes:0} dk)"));
    At(to, () => toggle("ERP geri geldi"));
}

var dropped = 0;
foreach (var fraction in new[] { 0.12, 0.45, 0.83 })
{
    var next = ShiftCalendar.Containing(Point(fraction)).EndUtc;
    At(next.AddMinutes(1), async () =>
    {
        await control.PostAsync("/control/drop-response", null);
        dropped++;
        Note("ERP yanıtı kaybolacak (teyit işlenir, MES tekrar gönderir)");
    });
}

var reconnects = new List<(double SimMinutes, double RealSeconds)>();
foreach (var (fraction, minutes) in new[] { (0.18, 10), (0.52, 25), (0.88, 5) })
{
    At(Point(fraction), () =>
    {
        plc!.Kill();
        plc.Dispose();
        plc = null;
        machineReady = false;
        Note($"OPC UA bağlantısı koptu ({minutes} dk)");
        return Task.CompletedTask;
    });
    At(Point(fraction).AddMinutes(minutes), async () =>
    {
        await ScrapeAsync(); // kopukken: izleme bunu görüyor mu
        var before = Reconnected();
        var watch = Stopwatch.StartNew();
        StartPlc();
        var ok = await WaitAsync(() => Task.FromResult(app is null || Reconnected() > before), 60);
        reconnects.Add((minutes, watch.Elapsed.TotalSeconds));
        machineReady = app is not null;
        Note($"OPC UA geri geldi; yeniden bağlanma {watch.Elapsed.TotalSeconds:0.0} sn (gerçek){(ok ? "" : " - BAĞLANAMADI")}");
    });
}

int Reconnected()
{
    using var stream = new FileStream(appLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    return Regex.Count(new StreamReader(stream, Encoding.UTF8).ReadToEnd(), "yeniden kuruldu");
}

// Yeniden açılışta makine izleme ilk okumayı yapana kadar kısa süre tanınır (boş PLC değişikliği kayda dönüşmesin).
async Task MachineReadyAsync()
{
    await Task.Delay(3000);
    machineReady = plc is not null;
}

var restartSeconds = 0.0;
At(Point(0.40), () =>
{
    app!.Dispose();
    app = null;
    machineReady = false;
    Note("Uygulama durduruldu (yeniden başlatma, 10 dk)");
    return Task.CompletedTask;
});
At(Point(0.40).AddMinutes(10), async () =>
{
    restartSeconds = await StartAppAsync();
    await MachineReadyAsync();
    Note($"Uygulama açıldı: {restartSeconds:0.0} sn");
});

var rpo = TimeSpan.Zero;
var rto = 0.0;
var lostOperator = 0;
var lostClosures = 0;
var lostMachine = 0;
var lossAt = ShiftCalendar.Containing(Point(0.62)).EndUtc.AddMinutes(32);
async Task DatabaseLossAsync()
{
    // Kayıp, sıradaki yedekten hemen önce olsun (RPO en kötü duruma yakın ölçülsün).
    var age = now - LastBackup();
    if (age < TimeSpan.FromMinutes(13))
    {
        At(LastBackup().AddMinutes(13.8), DatabaseLossAsync);
        return;
    }
    int machineBefore;
    await using (var db = Db())
        machineBefore = await db.OperationTaskRecords.CountAsync(r => r.Owner == MachineSignals.Owner);
    var backup = BackupFiles.List(backups).First();
    rpo = now - backup.CreatedUtc;
    var watch = Stopwatch.StartNew();
    app!.Dispose();
    app = null;
    machineReady = false;
    foreach (var file in new[] { databasePath, databasePath + "-wal", databasePath + "-shm" })
        File.Delete(file);
    Note($"VERİTABANI KAYBI: {Path.GetFileName(backup.Path)} yedeğinden geri yükleniyor");
    using (var restore = new Child(Dll("", "FabrikaVerimlilik"), repo, appLog, ["yedek-ac", backup.Path, databasePath],
               new Dictionary<string, string> { ["Backup__EncryptionKey"] = encryptionKey }))
    {
        restore.Process.WaitForExit(60_000);
        if (restore.Process.ExitCode != 0)
            throw new InvalidOperationException("yedek-ac başarısız");
    }
    await StartAppAsync();
    rto = watch.Elapsed.TotalSeconds;
    await MachineReadyAsync();

    // Geri yükleme sonrası: eksikler kâğıt kayıttan yeniden girilir (PILOT-PLANI: kâğıt kayıt sürer).
    await using var after = Db();
    var titles = (await after.OperationTaskRecords.Select(r => r.Title).ToListAsync()).ToHashSet();
    lostMachine = machineBefore - await after.OperationTaskRecords.CountAsync(r => r.Owner == MachineSignals.Owner);
    var missingOperator = operatorLedger.Where(o => !titles.Contains(o.Title)).ToList();
    lostOperator = missingOperator.Count;
    foreach (var o in missingOperator)
        await client.OperatorRecordAsync(o.Category, o.Title, o.Line, o.Value);
    var closed = (await after.ShiftClosures.Select(c => c.ShiftCode + "/" + c.LineCode).ToListAsync()).ToHashSet();
    var missing = closureLedger.Where(c => !closed.Contains(c.Shift.Code + "/" + c.Shift.Line)).ToList();
    lostClosures = missing.Count;
    foreach (var c in missing)
        await SubmitClosureAsync(c.Shift, c.Scrap, c.Downtime);
    Note($"Geri yükleme bitti: RTO {rto:0.0} sn (gerçek), RPO {rpo.TotalMinutes:0.0} dk (simülasyon); " +
         $"yeniden girilen: {lostClosures} kapanış, {lostOperator} operatör kaydı; geri gelmeyen makine kaydı: {lostMachine}");
}
At(lossAt, DatabaseLossAsync);

// ---------------------------------------------------------------- koşu
var samples = new List<(double Day, double Mb, double CpuSeconds, int Pid)>();
using var sampling = new CancellationTokenSource();
var sampler = Task.Run(async () =>
{
    while (!sampling.IsCancellationRequested)
    {
        try
        {
            if (app?.Process is { HasExited: false } p)
            {
                p.Refresh();
                samples.Add(((now - start).TotalDays, p.WorkingSet64 / 1048576.0, p.TotalProcessorTime.TotalSeconds, p.Id));
            }
        }
        catch (InvalidOperationException) { /* süreç kapanırken */ }
        await Task.Delay(2000);
    }
});

var total = Stopwatch.StartNew();
string erpState;
try
{
    Console.WriteLine($"PİLOT SİMÜLASYONU: {days} gün, tohum {seed}, {failures.Count} duruş, {shifts.Count} vardiya kapanışı");
    StartPlc();
    await StartAppAsync();
    await client.LoginAsync();
    erp = new Child(Dll("tools/ErpSimulator", "ErpSimulator"), repo, erpLog,
        ["--headless", "--url", ErpUrl, "--mes", AppUrl, "--inbound-key", inboundKey, "--outbound-key", outboundKey]);
    await WaitAsync(async () =>
    {
        await using var db = Db();
        return await db.WorkOrders.CountAsync() >= 3;
    }, 60);
    await MachineReadyAsync();
    Note("Pilot simülasyonu başladı");

    var last = end.AddHours(2);
    while (queue.TryDequeue(out var action, out var key))
    {
        var at = new DateTime(key.Item1, DateTimeKind.Utc);
        if (at > last)
            break;
        await AdvanceAsync(at);
        await action();
    }
    // Kuyrukta kalan yeniden denemeler için süre tanı.
    for (var i = 0; i < 12; i++)
        await AdvanceAsync(now.AddMinutes(10));
    Note("Pilot simülasyonu bitti");
    erpState = await control.GetStringAsync("/state.json");
    sampling.Cancel();
    await sampler;
}
finally
{
    sampling.Cancel();
    app?.Dispose();
    plc?.Dispose();
    erp?.Dispose();
}

return await Report.WriteAsync(new ReportInput(days, seed, outDir, Db, start, now, total.Elapsed, erpState, failures, shifts,
    operatorLedger.Select(o => o.Title).ToList(), timeline, client, appLog, samples, reconnects, restartSeconds,
    outages, dropped, missedAcks, closureErrors, backupCount, maxBackupGap, rpo, rto, lostClosures, lostOperator, lostMachine, stopCounters, metrics));
