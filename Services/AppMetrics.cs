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

    private readonly TimeProvider _clock;
    private volatile MonitoringSnapshot? _snapshot;

    /// <summary>Anlık durum ölçerlerinin kaynağı; MonitoringCollector yazar, ölçüm toplanırken okunur.</summary>
    public MonitoringSnapshot? Snapshot { get => _snapshot; set => _snapshot = value; }

    public AppMetrics(IMeterFactory meterFactory, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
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

        // Kapalı özelliğin (ERP, makine, yedek) ölçeri hiç değer üretmez; alarmı da çalmaz.
        meter.CreateObservableGauge("fv.erp_outbox.messages", ErpMessages, "{message}",
            "ERP kuyruğu (status: pending / failed / sent; sent son 24 saattir)");
        meter.CreateObservableGauge("fv.machine.connected", MachineConnections,
            description: "Makine (OPC UA) bağlantısı, hat başına: 1 bağlı, 0 kopuk");
        meter.CreateObservableGauge("fv.backup.age", BackupAge, "s",
            "En yeni yedeğin yaşı (hiç yedek yoksa +Inf)");
        meter.CreateObservableGauge("fv.backup.restore_test_success", RestoreTest,
            description: "Son geri yükleme testi: 1 başarılı, 0 başarısız");
        meter.CreateObservableGauge("fv.alarms.open", Alarms, "{alarm}",
            "Ana sayfadaki açık OEE uyarıları (severity: danger / warning, son 7 gün)");
    }

    private static Measurement<long> Tagged(long value, string key, string tag) =>
        new(value, new KeyValuePair<string, object?>(key, tag));

    private IEnumerable<Measurement<long>> ErpMessages() => _snapshot?.Erp is { } erp
        ? [Tagged(erp.Pending, "status", "pending"), Tagged(erp.Failed, "status", "failed"), Tagged(erp.Sent, "status", "sent")]
        : [];

    private IEnumerable<Measurement<long>> MachineConnections() => _snapshot?.Machines is { } machines
        ? machines.Lines.Select(line => Tagged(machines.Connected ? 1 : 0, "line", line))
        : [];

    // Yaş toplama anında hesaplanır: toplayıcı takılsa bile büyümeye devam eder.
    private IEnumerable<Measurement<double>> BackupAge() => _snapshot?.Backup is { } backup
        ? [new(backup.LastUtc is { } last ? (_clock.GetUtcNow().UtcDateTime - last).TotalSeconds : double.PositiveInfinity)]
        : [];

    private IEnumerable<Measurement<long>> RestoreTest() => _snapshot?.Backup?.RestoreTestSucceeded is { } ok
        ? [new(ok ? 1 : 0)]
        : [];

    private IEnumerable<Measurement<long>> Alarms() => _snapshot?.Alarms is { } alarms
        ? [Tagged(alarms.Danger, "severity", "danger"), Tagged(alarms.Warning, "severity", "warning")]
        : [];

    public void ShiftClosure(string line, string result) =>
        _closures.Add(1, new KeyValuePair<string, object?>("line", line), new KeyValuePair<string, object?>("result", result));

    public void ClosureOee(string line, double oee) =>
        _closureOee.Record(oee, new KeyValuePair<string, object?>("line", line));

    public void Login(string result) => _logins.Add(1, new KeyValuePair<string, object?>("result", result));

    public void LockedRecordEditBlocked() => _blockedEdits.Add(1);

    public void ErpMessage(string result) => _erpMessages.Add(1, new KeyValuePair<string, object?>("result", result));
}
