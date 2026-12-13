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
