namespace FabrikaVerimlilik.Services;

/// <summary>
/// Fabrika saati. Kural: veritabanındaki tüm zaman damgaları (CreatedAt, ClosedAt, UpdatedAt...) UTC'dir;
/// ekranda, CSV'de ve "bugün" / "dönem" hesaplarında fabrikanın yerel saati kullanılır.
///
/// Neden: sunucu başka bir saat diliminde (ör. bulutta UTC) çalışsa da vardiya sınırları ve raporlar
/// fabrikanın duvar saatine göre doğru kalır. Saat dilimi <c>Factory:TimeZone</c> ayarından gelir
/// (varsayılan Europe/Istanbul) ve uygulama açılışında bir kez ayarlanır.
///
/// Tarih alanları (izin günleri, PDKS iş günü / giriş-çıkış saati, aksiyon termini) zaman damgası değildir:
/// zaten fabrikanın yerel takvimindeki gün / saattir ve dönüştürülmez.
///
/// Saat okuma: iş kuralları (kapanış, kayıt, denetim izi, dashboard, giriş kilidi...) "şimdi"yi DI'dan gelen
/// <see cref="TimeProvider"/> üzerinden okur (<c>clock.FactoryNow()</c>, <c>clock.UtcNowDateTime()</c>); testler
/// FakeTimeProvider ile saati sabitler ya da ileri sarar. Aşağıdaki statik <see cref="Now"/> / <see cref="Today"/>
/// yalnızca saate bağlı kural içermeyen yerler (dosya adı, demo verisi) içindir.
/// </summary>
public static class FactoryTime
{
    public const string DefaultTimeZoneId = "Europe/Istanbul";

    private static TimeZoneInfo _zone = Resolve(DefaultTimeZoneId);

    public static TimeZoneInfo Zone => _zone;

    /// <summary>Açılışta yapılandırmadan çağrılır. Bilinmeyen bir saat dilimi uygulamayı açık bir mesajla durdurur.</summary>
    public static void Configure(string? timeZoneId) =>
        _zone = Resolve(string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId.Trim());

    /// <summary>IANA ("Europe/Istanbul") ya da Windows ("Turkey Standard Time") adını kabul eder.</summary>
    public static TimeZoneInfo Resolve(string id)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            return zone;
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) && TimeZoneInfo.TryFindSystemTimeZoneById(windowsId, out zone))
            return zone;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var ianaId) && TimeZoneInfo.TryFindSystemTimeZoneById(ianaId, out zone))
            return zone;
        throw new InvalidOperationException(
            $"Fabrika saat dilimi bulunamadı: '{id}'. Factory:TimeZone ayarına geçerli bir saat dilimi yazın (ör. Europe/Istanbul).");
    }

    /// <summary>Sistem saatine göre şimdi (UTC). İş kurallarında <see cref="UtcNowDateTime"/> kullanın.</summary>
    public static DateTime UtcNow => TimeProvider.System.UtcNowDateTime();

    /// <summary>Sistem saatine göre fabrika duvar saati. İş kurallarında <see cref="FactoryNow"/> kullanın.</summary>
    public static DateTime Now => TimeProvider.System.FactoryNow();

    /// <summary>Sistem saatine göre fabrika takviminde bugün. İş kurallarında <see cref="FactoryToday"/> kullanın.</summary>
    public static DateOnly Today => TimeProvider.System.FactoryToday();

    /// <summary>Veritabanına yazılacak an (UTC, Kind = Utc).</summary>
    public static DateTime UtcNowDateTime(this TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    /// <summary>Fabrikanın şu anki duvar saati (Kind = Unspecified).</summary>
    public static DateTime FactoryNow(this TimeProvider clock) => ToLocal(clock.UtcNowDateTime());

    /// <summary>Fabrika takvimine göre bugün.</summary>
    public static DateOnly FactoryToday(this TimeProvider clock) => DateOnly.FromDateTime(clock.FactoryNow());

    /// <summary>
    /// UTC zaman damgasını fabrika saatine çevirir. Veritabanından gelen değer UTC kabul edilir; sistem saatine
    /// göre üretilmiş (Kind = Local) bir değer önce UTC'ye çevrilir.
    /// </summary>
    public static DateTime ToLocal(DateTime utc)
    {
        var u = utc.Kind switch
        {
            DateTimeKind.Local => utc.ToUniversalTime(),
            DateTimeKind.Utc => utc,
            _ => DateTime.SpecifyKind(utc, DateTimeKind.Utc)
        };
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(u, _zone), DateTimeKind.Unspecified);
    }

    /// <summary>Fabrika duvar saatini UTC'ye çevirir. Yaz saati geçişindeki "olmayan" saat bir saat ileri alınır.</summary>
    public static DateTime ToUtc(DateTime local)
    {
        var l = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (_zone.IsInvalidTime(l))
            l = l.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(l, _zone);
    }

    /// <summary>Fabrika takvimindeki günün başlangıcı (00:00 yerel), UTC olarak: dönem filtreleri için.</summary>
    public static DateTime DayStartUtc(DateOnly day) => ToUtc(day.ToDateTime(TimeOnly.MinValue));

    /// <summary>Ekranda ve CSV'de gösterim için: <c>@item.CreatedAt.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm")</c>.</summary>
    public static DateTime ToFactoryLocal(this DateTime utc) => ToLocal(utc);

    public static DateTime? ToFactoryLocal(this DateTime? utc) => utc is { } v ? ToLocal(v) : null;
}
