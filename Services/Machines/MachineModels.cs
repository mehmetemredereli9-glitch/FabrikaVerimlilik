using System.Collections.Concurrent;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Makine bağlantısı ayarları (appsettings "Machines" bölümü). Varsayılan KAPALI: açıkken uygulama
/// OPC UA sunucusuna (gerçek PLC ya da tools/PlcSimulator) bağlanır ve hatların durumunu okur.
/// </summary>
public sealed class MachineOptions
{
    public const string Section = "Machines";

    public bool Enabled { get; set; }

    /// <summary>OPC UA sunucusunun adresi (ör. opc.tcp://localhost:4840).</summary>
    public string Endpoint { get; set; } = "opc.tcp://localhost:4840";

    /// <summary>Kaç saniyede bir okunacağı (1-60).</summary>
    public int PollSeconds { get; set; } = 2;

    /// <summary>İzlenecek hatlar. Boşsa varsayılan HAT-01, HAT-02, HAT-03.</summary>
    public string[] Lines { get; set; } = Array.Empty<string>();

    /// <summary>Sinyallerin bulunduğu OPC UA ad alanı (namespace) adresi.</summary>
    public string NamespaceUri { get; set; } = MachineSignals.NamespaceUri;

    /// <summary>true ise OPC UA aboneliği (subscription) kullanılır; varsayılan periyodik okuma.</summary>
    public bool UseSubscription { get; set; }

    /// <summary>
    /// Sinyal adı → PLC'deki düğüm (OPC UA NodeId). Ör. "HAT-01.ProducedCount": "nsu=urn:plc;s=Line1.Counter"
    /// ya da "ns=3;s=StepUp". Eşlenmeyen sinyal NamespaceUri ad alanında kendi adıyla ({HAT}.Running) aranır.
    /// </summary>
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Boşsa anonim bağlanılır.</summary>
    public string? Username { get; set; }

    /// <summary>Loglanmaz. appsettings yerine ortam değişkeni (Machines__Password) ya da secret deposu kullanın.</summary>
    public string? Password { get; set; }

    public MachineSecurityOptions Security { get; set; } = new();

    /// <summary>Açılışta denetlenir: Development dışında şifresiz (None) bağlantıya izin verilmez.</summary>
    public string? SecurityError(bool isDevelopment) =>
        !isDevelopment && Security.Mode == MachineSecurityMode.None
            ? "Machines:Security:Mode=None yalnızca Development ortamında kullanılabilir (Sign ya da SignAndEncrypt seçin)."
            : null;

    public IReadOnlyList<string> EffectiveLines =>
        Lines is { Length: > 0 } ? Lines : new[] { "HAT-01", "HAT-02", "HAT-03" };
}

public enum MachineSecurityMode { None, Sign, SignAndEncrypt }

/// <summary>OPC UA bağlantı güvenliği (appsettings "Machines:Security").</summary>
public sealed class MachineSecurityOptions
{
    public MachineSecurityMode Mode { get; set; } = MachineSecurityMode.SignAndEncrypt;

    /// <summary>true: tanınmayan sunucu sertifikası da kabul edilir. Yalnızca geliştirme / simülatör.</summary>
    public bool AutoAcceptUntrustedCertificates { get; set; }

    /// <summary>Sertifika klasörlerinin kökü (own, trusted, issuer, rejected). Göreli yol uygulama klasörüne göredir.</summary>
    public string PkiPath { get; set; } = "pki";

    /// <summary>Güvenilen sunucu sertifikaları; boşsa {PkiPath}/trusted.</summary>
    public string? TrustedPath { get; set; }

    /// <summary>Reddedilen sertifikalar; boşsa {PkiPath}/rejected.</summary>
    public string? RejectedPath { get; set; }
}

/// <summary>PLC'nin zaman damgası geçerliyse o, değilse sunucu zamanı.</summary>
public static class SourceClock
{
    private static readonly TimeSpan MaxAhead = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxBehind = TimeSpan.FromHours(24);

    /// <summary>Boş, gelecekte ya da bir günden eski damga (ayarsız PLC saati) kullanılmaz.</summary>
    public static DateTime Resolve(DateTime? sourceUtc, DateTime nowUtc) =>
        sourceUtc is { } source && source - nowUtc <= MaxAhead && nowUtc - source <= MaxBehind
            ? DateTime.SpecifyKind(source, DateTimeKind.Utc)
            : nowUtc;
}

/// <summary>
/// Makinelerin yayınladığı sinyallerin adları. tools/PlcSimulator aynı adları yayınlar;
/// gerçek bir PLC'de bu adlar PLC programındaki etiketlerle eşleştirilir.
///  • {HAT}.Running      (bool)  makine çalışıyor mu
///  • {HAT}.ProducedCount (long) üretim sayacı
///  • {HAT}.StopReason   (int)   duruş nedeni kodu (0 = çalışıyor)
/// </summary>
public static class MachineSignals
{
    public const string NamespaceUri = "urn:FabrikaVerimlilik:PlcSimulator";

    /// <summary>Makinenin açtığı kayıtların "Sorumlu" alanı; elle girilen kayıtlardan bununla ayrılır.</summary>
    public const string Owner = "Makine (OPC-UA)";

    /// <summary>Vardiya sınırında bölünen duruşun ikinci kaydı: süre sayılır, yeni arıza sayılmaz (MTBF / MTTR).</summary>
    public const string ContinuationSuffix = " - devam";

    public static string Running(string line) => $"{line}.Running";
    public static string ProducedCount(string line) => $"{line}.ProducedCount";
    public static string StopReason(string line) => $"{line}.StopReason";

    private static readonly IReadOnlyDictionary<int, string> Reasons = new Dictionary<int, string>
    {
        [1] = "Kalıp sıkışması",
        [2] = "Malzeme bekleme",
        [3] = "Sensör arızası",
        [4] = "Hidrolik basınç düşük",
        [5] = "Konveyör arızası"
    };

    public static string ReasonText(int code) =>
        Reasons.TryGetValue(code, out var text) ? text : code == 0 ? "Neden bildirilmedi" : $"Bilinmeyen neden (kod {code})";
}

/// <summary>Bir hattın tek okumadaki durumu.</summary>
public sealed record MachineSnapshot(string LineCode, bool Running, long ProducedCount, int StopReason, DateTime? SourceTimeUtc = null);

/// <summary>Makinelerden veri okuyan bağlantı (OPC UA). Testlerde sahte uygulama kullanılır.</summary>
public interface IMachineConnector : IAsyncDisposable
{
    Task<IReadOnlyList<MachineSnapshot>> ReadAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken);
}

/// <summary>Bir hattın ekranda gösterilen son durumu.</summary>
public sealed record MachineLineState(string LineCode, bool Running, long ProducedCount, int StopReason, DateTime UpdatedAtUtc, DateTime SinceUtc)
{
    public string StatusText => Running ? "Çalışıyor" : MachineSignals.ReasonText(StopReason);
}

/// <summary>Makinelerin son okunan durumu ve bağlantı bilgisi (bellekte; dashboard ve sağlık kontrolü okur).</summary>
public sealed class MachineStateStore
{
    private readonly ConcurrentDictionary<string, MachineLineState> _lines = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, (string Shift, long Baseline)> _shiftStart = new(StringComparer.OrdinalIgnoreCase);

    public bool Connected { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? LastReadUtc { get; private set; }

    public MachineLineState? Get(string line) => _lines.TryGetValue(line, out var state) ? state : null;

    public IReadOnlyList<MachineLineState> Lines => _lines.Values.OrderBy(l => l.LineCode, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Okumayı kaydeder; durumu değiştiyse "şu andan beri" bilgisi yenilenir. Önceki durumu döndürür.</summary>
    public MachineLineState? Update(MachineSnapshot snapshot, DateTime nowUtc)
    {
        var previous = Get(snapshot.LineCode);
        var since = previous is not null && previous.Running == snapshot.Running ? previous.SinceUtc
            : SourceClock.Resolve(snapshot.SourceTimeUtc, nowUtc);
        _lines[snapshot.LineCode] = new MachineLineState(snapshot.LineCode, snapshot.Running, snapshot.ProducedCount,
            snapshot.StopReason, nowUtc, since);

        // Vardiya üretimi = sayaç − vardiyadaki başlangıç değeri. Sayaç sıfırlanırsa sıfırdan sayılır.
        // shortcut: başlangıç bellekte; uygulama vardiya ortasında açılırsa sayım o andan başlar. Kalıcı gerekirse DB'ye yazın.
        var shift = ShiftCalendar.Containing(nowUtc).Code;
        if (!_shiftStart.TryGetValue(snapshot.LineCode, out var start) || start.Shift != shift)
        {
            _shiftStart[snapshot.LineCode] = (shift, previous?.ProducedCount ?? snapshot.ProducedCount);
        }
        else if (snapshot.ProducedCount < start.Baseline)
        {
            _shiftStart[snapshot.LineCode] = (shift, 0);
        }
        return previous;
    }

    public long ShiftProduced(string line) =>
        Get(line) is { } state && _shiftStart.TryGetValue(line, out var start)
            ? Math.Max(0, state.ProducedCount - start.Baseline) : 0;

    public void MarkConnected(DateTime nowUtc)
    {
        Connected = true;
        LastError = null;
        LastReadUtc = nowUtc;
    }

    public void MarkDisconnected(string error)
    {
        Connected = false;
        LastError = error;
    }
}
