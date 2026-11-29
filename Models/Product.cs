namespace FabrikaVerimlilik.Models.Entities;

public class Product
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = "Adet";

    public ICollection<ShiftRun> ShiftRuns { get; set; } = new List<ShiftRun>();
}