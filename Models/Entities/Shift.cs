namespace FabrikaVerimlilik.Models.Entities;

public class Shift
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public int PlannedMinutes { get; set; }

    public ICollection<ShiftRun> ShiftRuns { get; set; } = new List<ShiftRun>();
}