using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Fabrika saati ve vardiya takvimi. Veritabanı UTC tutar; vardiya sınırları fabrika saatine (Europe/Istanbul, UTC+3)
/// göredir. En riskli yerler gece yarısı ve vardiya geçiş anlarıdır: burada tek tek sabitlenir.
/// </summary>
public class ShiftCalendarTests
{
    private static DateTime Utc(int y, int mo, int d, int h, int mi = 0) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

    /// <summary>Fabrika saatini UTC'ye çevirir (İstanbul: -3 saat).</summary>
    private static DateTime Local(int y, int mo, int d, int h, int mi = 0) => FactoryTime.ToUtc(new DateTime(y, mo, d, h, mi, 0));

    // ------------------------------------------------------------------
    // FactoryTime
    // ------------------------------------------------------------------

    [Fact]
    public void FactoryTime_ConvertsBothWays_WithIstanbulOffset()
    {
        Assert.Equal(Utc(2026, 12, 8, 21), FactoryTime.ToUtc(new DateTime(2026, 12, 9, 0, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 9, 0, 0, 0), FactoryTime.ToLocal(Utc(2026, 12, 8, 21)));
        Assert.Equal(DateTimeKind.Unspecified, FactoryTime.ToLocal(Utc(2026, 12, 8, 21)).Kind);
    }

    [Fact]
    public void FactoryTime_TreatsDatabaseValues_AsUtc()
    {
        // SQLite'tan gelen değerin Kind'ı Unspecified olabilir: UTC kabul edilmeli, sistem saatine göre değil.
        var fromDb = new DateTime(2026, 12, 8, 6, 5, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 12, 8, 9, 5, 0), fromDb.ToFactoryLocal());
    }

    [Fact]
    public void DayStartUtc_IsLocalMidnight()
    {
        Assert.Equal(Utc(2026, 12, 8, 21), FactoryTime.DayStartUtc(new DateOnly(2026, 12, 9)));
    }

    [Theory]
    [InlineData("Europe/Istanbul")]
    [InlineData("Turkey Standard Time")]
    public void Resolve_AcceptsIanaAndWindowsNames(string id)
    {
        Assert.Equal(TimeSpan.FromHours(3), FactoryTime.Resolve(id).GetUtcOffset(Utc(2026, 7, 1, 12)));
    }

    [Fact]
    public void Resolve_UnknownZone_FailsWithClearMessage()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => FactoryTime.Resolve("Mars/Olympus"));
        Assert.Contains("Factory:TimeZone", ex.Message);
    }

    // ------------------------------------------------------------------
    // Vardiya pencereleri
    // ------------------------------------------------------------------

    [Fact]
    public void NightShift_StartsAtLocalMidnight_AndBelongsToThatDay()
    {
        var night = ShiftCalendar.Of(new DateOnly(2026, 12, 9), 3);

        Assert.Equal(Utc(2026, 12, 8, 21), night.StartUtc); // 9 Aralık 00:00 İstanbul
        Assert.Equal(Utc(2026, 12, 9, 5), night.EndUtc);    // 9 Aralık 08:00 İstanbul
        Assert.Equal("VRD-20261209-3", night.Code);
        Assert.Equal("3. Vardiya (00:00-08:00)", night.Name);
    }

    [Fact]
    public void EveningShift_EndsAtLocalMidnight()
    {
        var evening = ShiftCalendar.Of(new DateOnly(2026, 12, 8), 2);

        Assert.Equal(Utc(2026, 12, 8, 13), evening.StartUtc);
        Assert.Equal(ShiftCalendar.Of(new DateOnly(2026, 12, 9), 3).StartUtc, evening.EndUtc); // boşluk ya da çakışma yok
    }

    [Theory]
    [InlineData(23, 59, 8, 2)]  // gece yarısından bir dakika önce: 8 Aralık akşam vardiyası
    [InlineData(0, 0, 9, 3)]    // gece yarısı: 9 Aralık gece vardiyası başlar
    [InlineData(7, 59, 9, 3)]
    [InlineData(8, 0, 9, 1)]    // bitiş anı bir sonraki vardiyaya aittir
    [InlineData(15, 59, 9, 1)]
    [InlineData(16, 0, 9, 2)]
    public void Containing_UsesFactoryClock_AtBoundaries(int hour, int minute, int expectedDay, int expectedShift)
    {
        var day = hour == 23 ? 8 : 9;
        var window = ShiftCalendar.Containing(Local(2026, 12, day, hour, minute));

        Assert.Equal(new DateOnly(2026, 12, expectedDay), window.Date);
        Assert.Equal(expectedShift, window.ShiftNo);
    }

    [Fact]
    public void Containing_DoesNotUseUtcDay()
    {
        // 8 Aralık 22:30 UTC = 9 Aralık 01:30 İstanbul: UTC'ye göre bakılsaydı 8 Aralık akşam vardiyası sanılırdı.
        var window = ShiftCalendar.Containing(Utc(2026, 12, 8, 22, 30));

        Assert.Equal(new DateOnly(2026, 12, 9), window.Date);
        Assert.Equal(3, window.ShiftNo);
    }

    [Theory]
    [InlineData(15, 30, 9, 1)]  // vardiya bitmek üzere: kendisi
    [InlineData(16, 10, 9, 1)]  // vardiya yeni bitti: biten vardiya
    [InlineData(12, 0, 9, 3)]   // vardiya ortası: bir önceki (gece) vardiya
    [InlineData(0, 30, 8, 2)]   // gece yarısından sonra: önceki günün akşam vardiyası
    [InlineData(7, 10, 9, 3)]
    public void ToClose_SuggestsTheShiftThatJustEnded(int hour, int minute, int expectedDay, int expectedShift)
    {
        var window = ShiftCalendar.ToClose(Local(2026, 12, 9, hour, minute));

        Assert.Equal(new DateOnly(2026, 12, expectedDay), window.Date);
        Assert.Equal(expectedShift, window.ShiftNo);
    }

    [Theory]
    [InlineData("VRD-20261209-3", true)]
    [InlineData(" vrd-20261209-1 ", true)]
    [InlineData("VRD-20261209-4", false)]
    [InlineData("VRD-20261332-1", false)] // geçersiz tarih
    [InlineData("VRD-TEST-01", false)]
    [InlineData(null, false)]
    public void TryParseCode_AcceptsOnlyCalendarCodes(string? code, bool expected)
    {
        Assert.Equal(expected, ShiftCalendar.TryParseCode(code, out _));
    }

    [Fact]
    public void TryParseCode_ReturnsTheSameWindow()
    {
        Assert.True(ShiftCalendar.TryParseCode("VRD-20261209-3", out var window));
        Assert.Equal(ShiftCalendar.Of(new DateOnly(2026, 12, 9), 3), window);
    }
}
