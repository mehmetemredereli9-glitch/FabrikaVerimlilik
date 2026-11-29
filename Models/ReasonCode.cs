namespace FabrikaVerimlilik.Models.Entities;

public class ReasonCode
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CategoryType { get; set; } = "Downtime";
    public string? SubCategory { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<DowntimeLog> DowntimeLogs { get; set; } = new List<DowntimeLog>();
    public ICollection<ScrapLog> ScrapLogs { get; set; } = new List<ScrapLog>();
}