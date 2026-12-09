namespace FabrikaVerimlilik.Models.Entities;

/// <summary>
/// Haftalık çalışma planında bir personelin belirli bir günkü vardiyasının elle değiştirilmesi.
/// (WorkDate, EmployeeCode) çifti benzersizdir: bir kişinin bir günü için tek kayıt.
/// </summary>
public class ShiftAssignmentOverrideRecord
{
    public int Id { get; set; }
    public DateOnly WorkDate { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftWindow { get; set; } = string.Empty;
    public double RegularHours { get; set; }
    public double OvertimeHours { get; set; }
    public bool IsOffOrLeave { get; set; }
    public string Note { get; set; } = string.Empty;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
