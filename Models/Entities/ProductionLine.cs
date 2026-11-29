namespace FabrikaVerimlilik.Models.Entities;

public class ProductionLine
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int TargetUnitsPerHour { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<ShiftRun> ShiftRuns { get; set; } = new List<ShiftRun>();
}