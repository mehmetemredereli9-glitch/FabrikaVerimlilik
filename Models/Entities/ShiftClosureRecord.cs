namespace FabrikaVerimlilik.Models.Entities;

public class ShiftClosureRecord
{
    public int Id { get; set; }
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;
    public DateTime ClosedAt { get; set; } = DateTime.Now;
    public string ClosedBy { get; set; } = string.Empty;
    public int PlannedUnits { get; set; }
    public int ProducedUnits { get; set; }
    public int ScrapUnits { get; set; }
    public int DowntimeMinutes { get; set; }
    public double OeeScore { get; set; }
    public bool IsLocked { get; set; } = true;
    public string Notes { get; set; } = string.Empty;
}