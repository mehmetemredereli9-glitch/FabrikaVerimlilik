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

    public IReadOnlyList<string> EffectiveLines =>
        Lines is { Length: > 0 } ? Lines : new[] { "HAT-01", "HAT-02", "HAT-03" };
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
public sealed record MachineSnapshot(string LineCode, bool Running, long ProducedCount, int StopReason);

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

    public bool Connected { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? LastReadUtc { get; private set; }

    public MachineLineState? Get(string line) => _lines.TryGetValue(line, out var state) ? state : null;

    public IReadOnlyList<MachineLineState> Lines => _lines.Values.OrderBy(l => l.LineCode, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Okumayı kaydeder; durumu değiştiyse "şu andan beri" bilgisi yenilenir. Önceki durumu döndürür.</summary>
    public MachineLineState? Update(MachineSnapshot snapshot, DateTime nowUtc)
    {
        var previous = Get(snapshot.LineCode);
        var since = previous is not null && previous.Running == snapshot.Running ? previous.SinceUtc : nowUtc;
        _lines[snapshot.LineCode] = new MachineLineState(snapshot.LineCode, snapshot.Running, snapshot.ProducedCount,
            snapshot.StopReason, nowUtc, since);
        return previous;
    }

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
