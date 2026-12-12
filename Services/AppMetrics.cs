using System.Diagnostics.Metrics;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Uygulamaya özel ölçümler (.NET Meter API). OpenTelemetry açıksa (OTEL_EXPORTER_OTLP_ENDPOINT) dışarı aktarılır;
/// açık değilse de <c>dotnet-counters monitor -n FabrikaVerimlilik --counters FabrikaVerimlilik</c> ile canlı izlenir.
/// Etiketlerde kişisel veri yoktur (kullanıcı adı yazılmaz): yalnızca hat, sonuç ve vardiya.
/// </summary>
public sealed class AppMetrics
{
    public const string MeterName = "FabrikaVerimlilik";

    private readonly Counter<long> _closures;
    private readonly Histogram<double> _closureOee;
    private readonly Counter<long> _logins;
    private readonly Counter<long> _blockedEdits;
    private readonly Counter<long> _erpMessages;

    public AppMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _closures = meter.CreateCounter<long>("fv.shift_closures", "{closure}",
            "Vardiya kapanış denemeleri (result: closed / revised / conflict / rejected)");
        _closureOee = meter.CreateHistogram<double>("fv.shift_closure.oee", "%", "Kilitlenen kapanışların OEE dağılımı");
        _logins = meter.CreateCounter<long>("fv.logins", "{attempt}",
            "Giriş denemeleri (result: success / invalid / locked_out)");
        _blockedEdits = meter.CreateCounter<long>("fv.locked_record_edits_blocked", "{attempt}",
            "Kilitli kapanışa bağlı kaydı değiştirme / silme girişimleri");
        _erpMessages = meter.CreateCounter<long>("fv.erp_messages", "{message}",
            "ERP'ye giden mesaj denemeleri (result: sent / retry / rejected / dead_letter)");
    }

    public void ShiftClosure(string line, string result) =>
        _closures.Add(1, new KeyValuePair<string, object?>("line", line), new KeyValuePair<string, object?>("result", result));

    public void ClosureOee(string line, double oee) =>
        _closureOee.Record(oee, new KeyValuePair<string, object?>("line", line));

    public void Login(string result) => _logins.Add(1, new KeyValuePair<string, object?>("result", result));

    public void LockedRecordEditBlocked() => _blockedEdits.Add(1);

    public void ErpMessage(string result) => _erpMessages.Add(1, new KeyValuePair<string, object?>("result", result));
}
