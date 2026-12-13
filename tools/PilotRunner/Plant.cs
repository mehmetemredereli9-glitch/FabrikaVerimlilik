namespace FabrikaVerimlilik.PilotRunner;

/// <summary>Bir hattın GERÇEK (simülatördeki) durumu: MES'in yazdıkları bununla karşılaştırılır.</summary>
public sealed class Line(string code, int unitsPerMinute)
{
    private long _seconds;          // sayaç = üretimde geçen saniyeden (yuvarlama birikmez)
    private DateTime _since;
    private long _counterAtShiftStart;

    public string Code { get; } = code;
    public bool Running { get; private set; } = true;
    public bool Manual { get; private set; }   // PLC'nin görmediği duruş: sinyal "çalışıyor", sayaç durur
    public int Reason { get; private set; }
    public bool Producing => Running && !Manual;

    public long Counter(DateTime now) => 1000 + (_seconds + (Producing ? Seconds(now) : 0)) * unitsPerMinute / 60;

    public void Start(DateTime now) => _since = now;
    public void Stop(DateTime now, int reason) => Change(now, () => (Running, Reason) = (false, reason));
    public void Resume(DateTime now) => Change(now, () => (Running, Reason) = (true, 0));
    public void SetManual(DateTime now, bool manual) => Change(now, () => Manual = manual);

    /// <summary>Vardiya sonu: operatörün sayaçtan okuyacağı üretim.</summary>
    public long ShiftProduced(DateTime now)
    {
        var counter = Counter(now);
        var produced = counter - (_counterAtShiftStart == 0 ? 1000 : _counterAtShiftStart);
        _counterAtShiftStart = counter;
        return produced;
    }

    private long Seconds(DateTime now) => (long)(now - _since).TotalSeconds;

    private void Change(DateTime now, Action change)
    {
        if (Producing)
            _seconds += Seconds(now);
        _since = now;
        change();
    }
}

public sealed record Failure(string Line, DateTime Start, DateTime End, int Reason, bool Manual, int Tag)
{
    public int Minutes => Math.Max(1, (int)Math.Ceiling((End - Start).TotalMinutes));
}

/// <summary>/metrics örneklerinde deploy/monitoring alarm kurallarının koşulları.</summary>
public sealed class Metrics
{
    public int Scrapes { get; private set; }
    public int Empty { get; private set; }
    public double MaxBackupAgeSeconds { get; private set; }
    public double MaxErpFailed { get; private set; }
    public int MachineDisconnected { get; private set; }
    public int RestoreTestFailed { get; private set; }

    public void Add(string text)
    {
        if (text.Length == 0)
        {
            Empty++;
            return;
        }
        Scrapes++;
        var disconnected = false;
        foreach (var line in text.Split('\n').Where(l => l.StartsWith("fv_")))
        {
            var parts = line.Split(' ');
            var name = parts[0];
            // Etiket değerinde boşluk yok; "+Inf" (hiç yedek yok) sayı sayılmaz.
            if (!double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                continue;
            if (name.StartsWith("fv_backup_age_seconds"))
                MaxBackupAgeSeconds = Math.Max(MaxBackupAgeSeconds, value);
            else if (name.StartsWith("fv_erp_outbox_messages") && name.Contains("failed"))
                MaxErpFailed = Math.Max(MaxErpFailed, value);
            else if (name.StartsWith("fv_machine_connected"))
                disconnected |= value == 0;
            else if (name.StartsWith("fv_backup_restore_test_success") && value == 0)
                RestoreTestFailed++;
        }
        if (disconnected)
            MachineDisconnected++;
    }
}

public sealed class ShiftTruth
{
    public required string Line { get; init; }
    public required string Code { get; init; }
    public required DateOnly Date { get; init; }
    public required int ShiftNo { get; init; }
    public required DateTime EndUtc { get; init; }
    public long Produced { get; set; }
    public int Scrap { get; set; }
}
