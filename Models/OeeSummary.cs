namespace FabrikaVerimlilik.Models;

public class OeeSummary
{
    public int PlannedMinutes { get; set; }
    public int DowntimeMinutes { get; set; }
    public int RunMinutes { get; set; }
    public int TargetQuantity { get; set; }
    public int ProducedQuantity { get; set; }
    public int ScrapQuantity { get; set; }
    public int GoodQuantity { get; set; }

    public double Availability { get; set; } // %
    public double Performance { get; set; }  // %
    public double Quality { get; set; }      // %
    public double Oee { get; set; }          // %
}