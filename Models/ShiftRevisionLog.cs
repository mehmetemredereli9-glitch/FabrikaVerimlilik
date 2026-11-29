using System.ComponentModel.DataAnnotations;

namespace FabrikaVerimlilik.Models.Entities;

public class ShiftRevisionLog
{
    public int Id { get; set; }

    public int ShiftRunId { get; set; }
    public ShiftRun? ShiftRun { get; set; }

    public DateTime RevisedAt { get; set; } = DateTime.Now;

    [Required]
    [MaxLength(100)]
    public string RevisedBy { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    public string RevisedByRole { get; set; } = string.Empty;

    [Required]
    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    [MaxLength(1500)]
    public string? PreviousSummarySnapshot { get; set; }
}