namespace FabrikaVerimlilik.Models.Entities;

public class DowntimeLog
{
    public int Id { get; set; }
    public int ShiftRunId { get; set; }
    public ShiftRun? ShiftRun { get; set; }
    public int ReasonCodeId { get; set; }
    public ReasonCode? ReasonCode { get; set; }
    public int DurationMinutes { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public string? Description { get; set; }
}