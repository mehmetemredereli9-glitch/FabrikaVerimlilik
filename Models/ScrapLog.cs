namespace FabrikaVerimlilik.Models.Entities;

public class ScrapLog
{
    public int Id { get; set; }
    public int ShiftRunId { get; set; }
    public ShiftRun? ShiftRun { get; set; }
    public int ReasonCodeId { get; set; }
    public ReasonCode? ReasonCode { get; set; }
    public int Quantity { get; set; }
    public string? Notes { get; set; }
}