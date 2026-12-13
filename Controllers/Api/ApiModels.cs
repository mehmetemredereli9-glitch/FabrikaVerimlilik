using System.ComponentModel.DataAnnotations;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Controllers.Api;

// API sözleşmesi: veritabanı entity'leri dışarı açılmaz, yalnızca bu kayıtlar (DTO) döner.
// Böylece tablo yapısı değişse de API istemcileri bozulmaz ve gereksiz alan sızmaz.

public sealed record CurrentUserDto(string UserName, string FullName, string Role, string RoleTitle, string? EmployeeCode);

public sealed record ProductionLineDto(string Code, string Name, int TargetUnitsPerHour, bool IsActive);

public sealed record OeeDto(double Availability, double Performance, double Quality, double Oee, bool Suspect = false)
{
    public static OeeDto From(OeeBreakdown b) => new(b.Availability, b.Performance, b.Quality, b.Oee, b.Suspect);
}

public sealed record OeeTotalsDto(int ClosedShifts, long PlannedUnits, long ProducedUnits, long ScrapUnits, long GoodUnits, long DowntimeMinutes, OeeDto Oee)
{
    public static OeeTotalsDto From(OeeTotals t) =>
        new(t.ClosedShifts, t.PlannedUnits, t.ProducedUnits, t.ScrapUnits, Math.Max(0, t.ProducedUnits - t.ScrapUnits), t.DowntimeMinutes, OeeDto.From(t.Oee));
}

public sealed record OeeGroupDto(string Key, OeeTotalsDto Totals);

public sealed record OeeSummaryDto(DateOnly From, DateOnly To, string? LineCode, string? ShiftName,
    OeeTotalsDto Overall, IReadOnlyList<OeeGroupDto> ByLine, IReadOnlyList<OeeGroupDto> ByShift);

/// <summary>Kilitli vardiya kapanışı: OEE hesabının dayandığı resmi kayıt.</summary>
/// <param name="Id">Kapanış kaydının kimliği.</param>
/// <param name="ShiftCode">Vardiya kodu (VRD-yyyyMMdd-n).</param>
/// <param name="ShiftName">Vardiya adı (ör. "Vardiya 1 (08:00-16:00)").</param>
/// <param name="ShiftDate">Vardiyanın üretim günü (fabrika takvimi).</param>
/// <param name="ShiftNo">1: 08-16, 2: 16-24, 3: 00-08 (fabrika saati).</param>
/// <param name="LineCode">Üretim hattı kodu.</param>
/// <param name="ClosedAt">Kapanış anı, UTC ("Z" ile).</param>
/// <param name="ClosedBy">Kapanışı yapan kullanıcının görünen adı.</param>
/// <param name="PlannedUnits">Vardiya için planlanan adet.</param>
/// <param name="ProducedUnits">Üretilen toplam adet (fire dahil).</param>
/// <param name="ScrapUnits">Fire / hurda adedi.</param>
/// <param name="DowntimeMinutes">Toplam plansız duruş süresi (dakika).</param>
/// <param name="Oee">Kullanılabilirlik, performans, kalite ve OEE yüzdeleri.</param>
/// <param name="IsLocked">true: kayıt kilitli, değiştirilemez.</param>
/// <param name="Notes">Kapanış notu.</param>
/// <param name="Revision">Kaydın sürümü; revizyon isteğinde geri gönderilir.</param>
/// <param name="BreakMinutes">Mola (dk).</param>
/// <param name="PlannedStopMinutes">Planlı duruş (dk).</param>
public sealed record ShiftClosureDto(
    int Id, string ShiftCode, string ShiftName, DateOnly ShiftDate, int ShiftNo, string LineCode, DateTime ClosedAt, string ClosedBy,
    int PlannedUnits, int ProducedUnits, int ScrapUnits, int DowntimeMinutes, OeeDto Oee, bool IsLocked, string Notes, int Revision,
    int BreakMinutes = 0, int PlannedStopMinutes = 0)
{
    public static ShiftClosureDto From(ShiftClosureRecord c) => new(
        c.Id, c.ShiftCode, c.ShiftName, c.ShiftDate, c.ShiftNo, c.LineCode, DateTime.SpecifyKind(c.ClosedAt, DateTimeKind.Utc), c.ClosedBy,
        c.PlannedUnits, c.ProducedUnits, c.ScrapUnits, c.DowntimeMinutes,
        OeeDto.From(ShiftClosureService.CalculateOee(c)),
        c.IsLocked, c.Notes, c.Revision, c.BreakMinutes, c.PlannedStopMinutes);
}

/// <summary>Vardiya kapanışı isteği. İş kuralları (hat aktif mi, fire üretimi aşıyor mu...) ShiftClosureService'te.</summary>
public sealed class CloseShiftApiRequest
{
    /// <summary>
    /// Vardiyanın üretim günü (fabrika takvimi). <see cref="ShiftNo"/> ile birlikte verilir; verilirse kod ve vardiya adı
    /// bunlardan üretilir (VRD-20261209-3) ve ShiftCode / ShiftName yok sayılır. Önerilen kullanım budur.
    /// </summary>
    public DateOnly? ShiftDate { get; init; }

    /// <summary>1: 08-16, 2: 16-24, 3: 00-08 (fabrika saati).</summary>
    [Range(1, 3)]
    public int? ShiftNo { get; init; }

    /// <summary>Eski istemciler için. ShiftDate / ShiftNo yoksa kullanılır; kapanış en son biten vardiyaya yazılır.</summary>
    [StringLength(30, MinimumLength = 3)]
    public string? ShiftCode { get; init; }

    [StringLength(60)]
    public string? ShiftName { get; init; } = "1. Vardiya (08:00-16:00)";

    [Required, StringLength(24)]
    public string LineCode { get; init; } = string.Empty;

    /// <summary>
    /// Yalnızca saatlik hedefi tanımlı olmayan hatlarda kullanılır. Hedefi tanımlı hatlarda planlanan adet
    /// (OEE'nin ideal hızı) hattın ana verisinden hesaplanır ve bu alan yok sayılır.
    /// </summary>
    [Range(0, 1_000_000)]
    public int PlannedUnits { get; init; }

    [Range(0, 1_000_000)]
    public int ProducedUnits { get; init; }

    [Range(0, 500_000)]
    public int ScrapUnits { get; init; }

    [Range(0, ShiftClosureService.ShiftMinutes)]
    public int DowntimeMinutes { get; init; }

    /// <summary>Mola (dk). Boşsa vardiya takvimindeki mola.</summary>
    [Range(0, ShiftClosureService.ShiftMinutes)]
    public int? BreakMinutes { get; init; }

    /// <summary>Planlı duruş (bakım, kurulum; dk). Boşsa takvim ayarı + "Planlı" sınıfındaki duruş kayıtları.</summary>
    [Range(0, ShiftClosureService.ShiftMinutes)]
    public int? PlannedStopMinutes { get; init; }

    [StringLength(500)]
    public string? Notes { get; init; }

    /// <summary>
    /// Kilidi açılmış kaydı revize ederken zorunlu: kaydı okuduğunuzdaki revision değeri. Arada kayıt değiştiyse
    /// 409 döner. Yeni kapanışta boş bırakılır.
    /// </summary>
    public int? Revision { get; init; }
}
