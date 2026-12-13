using System.Globalization;
using System.Text.RegularExpressions;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Bir hattın tek bir vardiyası: üretim günü + vardiya numarası ve UTC olarak başlangıç / bitiş anı.
/// Bitiş hariçtir: 16:00'da açılan duruş kaydı 2. vardiyaya aittir.
/// </summary>
public sealed record ShiftWindow(DateOnly Date, int ShiftNo, DateTime StartUtc, DateTime EndUtc)
{
    /// <summary>Kapanış kodu: VRD-20261209-3 (9 Aralık gece vardiyası).</summary>
    public string Code => $"VRD-{Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{ShiftNo}";

    public string Name => ShiftCalendar.NameOf(ShiftNo);

    public bool Contains(DateTime utc) => utc >= StartUtc && utc < EndUtc;
}

/// <summary>
/// Fabrikanın vardiya takvimi (haftalık çalışma planıyla aynı saatler, fabrika saatiyle):
///   1. vardiya 08:00-16:00, 2. vardiya 16:00-24:00, 3. vardiya (gece) 00:00-08:00.
/// Üretim günü, vardiyanın BAŞLADIĞI takvim günüdür: 10 Aralık 00:00-08:00 gece vardiyası "10 Aralık, 3. vardiya"dır.
/// Saatler fabrika saatidir; UTC karşılığı <see cref="FactoryTime"/> ile hesaplanır (sunucunun saat diliminden bağımsız).
/// </summary>
public static class ShiftCalendar
{
    public const int ShiftHours = 8;

    /// <summary>Vardiyanın takvim süresi (dk).</summary>
    public const int ShiftMinutes = ShiftHours * 60;

    public static readonly IReadOnlyList<int> ShiftNumbers = new[] { 1, 2, 3 };

    private static readonly Regex CodePattern = new(@"^VRD-(\d{8})-([123])$", RegexOptions.CultureInvariant);

    public static bool IsValid(int shiftNo) => shiftNo is >= 1 and <= 3;

    public static int StartHour(int shiftNo) => shiftNo switch
    {
        1 => 8,
        2 => 16,
        3 => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(shiftNo), shiftNo, "Vardiya 1, 2 ya da 3 olmalıdır.")
    };

    public static string NameOf(int shiftNo) => shiftNo switch
    {
        1 => "1. Vardiya (08:00-16:00)",
        2 => "2. Vardiya (16:00-24:00)",
        3 => "3. Vardiya (00:00-08:00)",
        _ => "-"
    };

    /// <summary>Belirli günün belirli vardiyası.</summary>
    public static ShiftWindow Of(DateOnly date, int shiftNo)
    {
        var startLocal = date.ToDateTime(new TimeOnly(StartHour(shiftNo), 0));
        return new ShiftWindow(date, shiftNo, FactoryTime.ToUtc(startLocal), FactoryTime.ToUtc(startLocal.AddHours(ShiftHours)));
    }

    /// <summary>Verilen anın (UTC) içinde bulunduğu vardiya.</summary>
    public static ShiftWindow Containing(DateTime utc)
    {
        var local = FactoryTime.ToLocal(utc);
        var shiftNo = local.Hour switch
        {
            < 8 => 3,
            < 16 => 1,
            _ => 2
        };
        return Of(DateOnly.FromDateTime(local), shiftNo);
    }

    /// <summary>Bir önceki vardiya (ör. 3. vardiyadan önce bir önceki günün 2. vardiyası).</summary>
    public static ShiftWindow Previous(ShiftWindow window) => Containing(window.StartUtc.AddMinutes(-1));

    /// <summary>
    /// Kapanış formunun varsayılanı: bitmiş ya da en fazla 1 saat içinde bitecek en son vardiya.
    /// 15:30'da ya da 16:10'da açılan form 1. vardiyayı, 12:00'de açılan form bir önceki gece vardiyasını önerir.
    /// </summary>
    public static ShiftWindow ToClose(DateTime utcNow)
    {
        var current = Containing(utcNow);
        return current.EndUtc - utcNow <= TimeSpan.FromHours(1) ? current : Previous(current);
    }

    /// <summary>"VRD-20261209-3" biçimindeki kodu çözer.</summary>
    public static bool TryParseCode(string? code, out ShiftWindow window)
    {
        window = null!;
        var match = CodePattern.Match(code?.Trim().ToUpperInvariant() ?? string.Empty);
        if (!match.Success ||
            !DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;

        window = Of(date, match.Groups[2].Value[0] - '0');
        return true;
    }
}

/// <summary>
/// Vardiya takviminin süre ayarları (appsettings "Shift" bölümü). Planlanan üretim süresi =
/// vardiya süresi (480 dk) − mola − planlı duruş. Planlı duruşa, vardiyada açılmış "Planlı" sınıfındaki
/// duruş kayıtları (bakım, kurulum) da eklenir.
/// </summary>
public sealed class ShiftTimeOptions
{
    /// <summary>Her vardiyadaki mola (yemek + çay), dk.</summary>
    public int BreakMinutes { get; set; } = 30;

    /// <summary>Her vardiyaya eklenen sabit planlı duruş (ör. vardiya başı temizlik), dk.</summary>
    public int PlannedStopMinutes { get; set; }
}
