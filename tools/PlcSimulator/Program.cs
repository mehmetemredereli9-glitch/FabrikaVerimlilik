// FabrikaVerimlilik makine (PLC) simülatörü: gerçek bir OPC UA sunucusu.
//
// Her hat için üç sinyal yayınlar (MES uygulaması bu adları okur, bkz. Services/Machines/MachineModels.cs):
//   {HAT}.Running        bool   makine çalışıyor mu
//   {HAT}.ProducedCount  long   üretim sayacı (çalışırken hattın hızıyla artar)
//   {HAT}.StopReason     int    duruş nedeni kodu (0 = çalışıyor, 1-5 = kalıp, malzeme, sensör, hidrolik, konveyör)
//
// Makineler ara sıra kendiliğinden durur ve bir süre sonra yeniden çalışır. Demo için klavyeden de
// yönetilebilir: 1 / 2 / 3 tuşu o hattı durdurur ya da yeniden çalıştırır, Q kapatır.
//
// Çalıştırma:   dotnet run --project tools/PlcSimulator            (normal: arada bir duruş)
//               dotnet run --project tools/PlcSimulator -- --fast  (demo: sık ve kısa duruşlar)
//               dotnet run --project tools/PlcSimulator -- --user ad:şifre  (kullanıcı girişini denemek için)
//
// Uyarı: Yalnızca kendi bilgisayarında / test ağında kullanın. Şifreli uç noktaların yanında şifresiz ("None")
// uç nokta da açıktır, anonim bağlantıya izin verilir ve her istemci sertifikası kabul edilir; gerçek bir PLC değildir.

using FabrikaVerimlilik.PlcSimulator;
using Opc.Ua;
using Opc.Ua.Configuration;

var fast = args.Contains("--fast");
var port = args.SkipWhile(a => a != "--port").Skip(1).Select(int.Parse).FirstOrDefault(4840);
var endpoint = $"opc.tcp://localhost:{port}";
var login = args.SkipWhile(a => a != "--user").Skip(1).FirstOrDefault()?.Split(':', 2);
var (user, password) = login is [var name, var secret] ? (name, secret) : (null, null);

var lines = new[]
{
    new LineSimulator("HAT-01", unitsPerMinute: 60),
    new LineSimulator("HAT-02", unitsPerMinute: 55),
    new LineSimulator("HAT-03", unitsPerMinute: 45)
};

var telemetry = DefaultTelemetry.Create(_ => { });
var application = new ApplicationInstance(telemetry)
{
    ApplicationName = "FabrikaVerimlilik PLC Simulator",
    ApplicationType = ApplicationType.Server
};

var pkiRoot = Path.Combine(AppContext.BaseDirectory, "pki");
var security = application
    .Build("urn:FabrikaVerimlilik:PlcSimulator:App", "uri:FabrikaVerimlilik")
    .AsServer(new[] { endpoint })
    .AddSignAndEncryptPolicies()
    .AddSignPolicies()
    .AddUnsecurePolicyNone()
    .AddUserTokenPolicy(UserTokenType.Anonymous);
if (user is not null)
    security.AddUserTokenPolicy(UserTokenType.UserName);
await security
    .AddSecurityConfiguration(ApplicationConfigurationBuilder.CreateDefaultApplicationCertificates(
        "CN=FabrikaVerimlilik PLC Simulator", CertificateStoreType.Directory, Path.Combine(pkiRoot, "own")), pkiRoot)
    .SetAutoAcceptUntrustedCertificates(true)
    .CreateAsync();

await application.CheckApplicationInstanceCertificatesAsync(false);

// Pilot koşucusu (--scripted): makine durumunu klavye / rastgelelik yerine stdin satırları belirler:
//   "HAT-01 1 1234 0 <utcTicks>"  (çalışıyor, sayaç, neden, damga); "go" satırından sonra sunucu açılır.
var scripted = args.Contains("--scripted");
if (scripted)
    while (Console.ReadLine() is { } initial && initial != "go")
        Apply(initial);

var server = new SimulatorServer(lines, telemetry, user, password);
try
{
    await application.StartAsync(server);
}
catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadNoCommunication)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"  {port} portu kullanımda: büyük olasılıkla başka bir simülatör penceresi hâlâ açık.");
    Console.WriteLine("  O pencereyi kapatın ya da başka port deneyin:  --port 4841");
    Console.WriteLine("  (Uygulamayı da aynı porta yönlendirin:  --Machines:Endpoint=opc.tcp://localhost:4841)");
    Console.ResetColor();
    return 1;
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine();
Console.WriteLine($"  PLC simülatörü çalışıyor: {endpoint}");
Console.WriteLine($"  Ad alanı: {SimulatorNodeManager.NamespaceUri}");
Console.WriteLine($"  Mod: {(fast ? "demo (sık ve kısa duruşlar)" : "normal")}");
Console.WriteLine("  Tuşlar: 1 / 2 / 3 = o hattı durdur / çalıştır,  Q = kapat");
Console.WriteLine();

// Windows konsolunda pencereye tıklamak "seçim (QuickEdit)" moduna sokar ve ekrana yazan program donar:
// simülasyon durur, değerler takılı kalır. Bu pencerede o mod kapatılır.
ConsoleQuickEdit.Disable();

if (scripted)
{
    server.NodeManager?.Publish(lines);
    Console.WriteLine("ready");
    while (Console.ReadLine() is { } command && command != "q")
    {
        var at = Apply(command);
        server.NodeManager?.Publish(lines, at);
        Console.WriteLine("ok");
    }
    await application.StopAsync();
    return 0;
}

var random = new Random();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var tick = TimeSpan.FromSeconds(1);
while (!cts.IsCancellationRequested)
{
    while (!Console.IsInputRedirected && Console.KeyAvailable)
    {
        var key = Console.ReadKey(intercept: true).KeyChar;
        if (key is 'q' or 'Q')
            cts.Cancel();
        else if (key is >= '1' and <= '3')
            Report(lines[key - '1'].Toggle(random));
    }

    foreach (var line in lines)
    {
        if (line.Step(tick, fast, random) is { } change)
            Report(change);
    }
    server.NodeManager?.Publish(lines);

    try { await Task.Delay(tick, cts.Token); }
    catch (OperationCanceledException) { break; }
}

Console.WriteLine("  Kapatılıyor...");
await application.StopAsync();
return 0;

DateTime Apply(string command)
{
    var part = command.Split(' ');
    lines.Single(l => l.Code == part[0]).Set(part[1] == "1", long.Parse(part[2]), int.Parse(part[3]));
    return new DateTime(long.Parse(part[4]), DateTimeKind.Utc);
}

static void Report(string message)
{
    var stopped = message.Contains("DURDU");
    Console.ForegroundColor = stopped ? ConsoleColor.Red : ConsoleColor.Green;
    Console.WriteLine($"  {DateTime.Now:HH:mm:ss}  {message}");
    Console.ResetColor();
}

/// <summary>Windows konsolunda QuickEdit (fareyle seçim) modunu kapatır; diğer sistemlerde bir şey yapmaz.</summary>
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
