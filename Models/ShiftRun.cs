using System.ComponentModel.DataAnnotations;

namespace FabrikaVerimlilik.Models.Entities;

public class ShiftRun
{
    public int Id { get; set; }
    public DateOnly RunDate { get; set; }

    public int ShiftId { get; set; }
    public Shift? Shift { get; set; }

    public int ProductionLineId { get; set; }
    public ProductionLine? ProductionLine { get; set; }

    public int ProductId { get; set; }
    public Product? Product { get; set; }

    public int TargetQuantity { get; set; }
    public int ProducedQuantity { get; set; }
    public int ScrapQuantity { get; set; }

    [MaxLength(1000)]
    public string? HandoverNotes { get; set; }

    [MaxLength(500)]
    public string? OpenActions { get; set; }

    public bool IsClosed { get; set; }
    public DateTime? ClosedAt { get; set; }

    [MaxLength(100)]
    public string? ClosedBy { get; set; }

    [MaxLength(50)]
    public string? ClosedByRole { get; set; }

    [MaxLength(1500)]
    public string? ClosingSummary { get; set; }

    public double? SnapshotAvailability { get; set; }
    public double? SnapshotPerformance { get; set; }
    public double? SnapshotQuality { get; set; }
    public double? SnapshotOee { get; set; }

    public bool IsHandoverAcknowledged { get; set; }
    public DateTime? HandoverAcknowledgedAt { get; set; }

    [MaxLength(100)]
    public string? HandoverAcknowledgedBy { get; set; }

    public ICollection<DowntimeLog> DowntimeLogs { get; set; } = new List<DowntimeLog>();
    public ICollection<ScrapLog> ScrapLogs { get; set; } = new List<ScrapLog>();
    public ICollection<ShiftRevisionLog> RevisionLogs { get; set; } = new List<ShiftRevisionLog>();
}