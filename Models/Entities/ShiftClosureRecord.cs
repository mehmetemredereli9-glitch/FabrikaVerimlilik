namespace FabrikaVerimlilik.Models.Entities;

public class ShiftClosureRecord
{
    public int Id { get; set; }
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;

    /// <summary>Vardiyanın üretim günü (fabrika takvimi): 3. vardiya için gecenin başladığı gün. Bkz. ShiftCalendar.</summary>
    public DateOnly ShiftDate { get; set; }

    /// <summary>1: 08-16, 2: 16-24, 3: 00-08 (fabrika saati).</summary>
    public int ShiftNo { get; set; }

    /// <summary>Kapanışın yapıldığı an (UTC). Raporlar kapanış anına değil vardiyanın gününe göre filtreler.</summary>
    public DateTime ClosedAt { get; set; } = DateTime.UtcNow;
    public string ClosedBy { get; set; } = string.Empty;
    public int PlannedUnits { get; set; }
    public int ProducedUnits { get; set; }
    public int ScrapUnits { get; set; }
    public int DowntimeMinutes { get; set; }
    public double OeeScore { get; set; }
    public bool IsLocked { get; set; } = true;
    public string Notes { get; set; } = string.Empty;

    /// <summary>
    /// Bu vardiyada üretilen iş emri (ERP). Kapanışta hattın sıradaki açık iş emrine bağlanır; iyi adet ve fire
    /// iş emrinin ilerlemesine sayılır ve ERP'ye üretim teyidi olarak bildirilir. İş emri yoksa boş.
    /// </summary>
    public string? WorkOrderNo { get; set; }

    /// <summary>
    /// İyimser eşzamanlılık sürümü: kayıt her güncellendiğinde AppDbContext bir artırır. Revizyon isteği okuduğu
    /// sürümü gönderir; arada kayıt değiştiyse reddedilir, son kaydeden sessizce kazanamaz.
    /// </summary>
    public int Revision { get; set; }

    /// <summary>Arama sütunu (ShiftCode, ShiftName, ClosedBy, Notes; Türkçe normalleştirilmiş). AppDbContext kaydederken doldurur.</summary>
    public string SearchKey { get; set; } = string.Empty;

    /// <summary>Hat filtresinin indeksli sütunu: normalleştirilmiş LineCode. AppDbContext doldurur.</summary>
    public string LineKey { get; set; } = string.Empty;
}