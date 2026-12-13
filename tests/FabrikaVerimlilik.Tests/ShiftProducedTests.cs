using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

public sealed class ShiftProducedTests
{
    [Fact]
    public void CountsFromShiftStart_AndHandlesCounterResetAndNewShift()
    {
        var store = new MachineStateStore();
        var start = new DateTime(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc);
        void Read(long count, DateTime at) => store.Update(new MachineSnapshot("HAT-01", true, count, 0), at);

        Read(100, start);
        Read(130, start.AddMinutes(1));
        Assert.Equal(30, store.ShiftProduced("HAT-01"));

        Read(5, start.AddMinutes(2));            // sayaç sıfırlandı
        Assert.Equal(5, store.ShiftProduced("HAT-01"));

        Read(8, start.AddHours(8));              // yeni vardiya: önceki okumadan sayılır
        Assert.Equal(3, store.ShiftProduced("HAT-01"));
    }
}
