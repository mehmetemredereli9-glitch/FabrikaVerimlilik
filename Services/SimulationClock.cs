using System.IO.MemoryMappedFiles;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Hızlandırılmış pilot simülasyonunun saati (tools/PilotRunner). "Şu an", sürücünün bir dosyaya yazdığı UTC
/// tick değeridir; saat yalnızca sürücü ilerletince akar. Yalnızca "Simulation" ortamında kullanılabilir.
/// </summary>
public sealed class SimulationClock : TimeProvider, IDisposable
{
    public const string EnvironmentName = "Simulation";

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;

    public SimulationClock(string path)
    {
        _file = Open(path);
        _view = _file.CreateViewAccessor(0, sizeof(long));
    }

    /// <summary>Saat dosyasını sürücü ile paylaşımlı açar (yol ile açmak Windows'ta dosyayı kilitler).</summary>
    public static MemoryMappedFile Open(string path) => MemoryMappedFile.CreateFromFile(
        new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite),
        null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);

    /// <summary>Simulation:ClockFile verilmediyse null (gerçek saat kullanılır).</summary>
    public static SimulationClock? From(IConfiguration configuration, IHostEnvironment environment)
    {
        if (configuration["Simulation:ClockFile"] is not { Length: > 0 } path)
            return null;
        return environment.IsEnvironment(EnvironmentName)
            ? new SimulationClock(path)
            : throw new InvalidOperationException($"Simulation:ClockFile yalnızca {EnvironmentName} ortamında kullanılabilir.");
    }

    public override DateTimeOffset GetUtcNow() => new(_view.ReadInt64(0), TimeSpan.Zero);

    /// <summary>Task.Delay(x, clock) simülasyon süresiyle beklesin: süre dolunca bir kez (ya da periyodik) çalışır.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        new SimulationTimer(this, callback, state, dueTime, period);

    public void Dispose()
    {
        _view.Dispose();
        _file.Dispose();
    }

    private sealed class SimulationTimer : ITimer
    {
        private readonly SimulationClock _clock;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private readonly Timer _poll;
        private readonly Lock _gate = new();
        private DateTimeOffset? _due;
        private TimeSpan _period;

        public SimulationTimer(SimulationClock clock, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            (_clock, _callback, _state) = (clock, callback, state);
            _poll = new Timer(_ => Check(), null, Timeout.Infinite, Timeout.Infinite);
            Change(dueTime, period);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                _period = period;
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.GetUtcNow() + dueTime;
            }
            return _poll.Change(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
        }

        private void Check()
        {
            lock (_gate)
            {
                var now = _clock.GetUtcNow();
                if (_due is not { } due || now < due)
                    return;
                _due = _period > TimeSpan.Zero ? now + _period : null;
            }
            _callback(_state);
        }

        public void Dispose() => _poll.Dispose();

        public ValueTask DisposeAsync() => _poll.DisposeAsync();
    }
}
