namespace FabrikaVerimlilik.Models.Entities;

public class AttendanceRecord
{
    public int Id { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;

    /// <summary>Kaydın ait olduğu iş günü (gece vardiyasında çıkış ertesi güne sarkabilir).</summary>
    public DateOnly WorkDate { get; set; }

    /// <summary>Boş: giriş/çıkış henüz okutulmadı.</summary>
    public TimeOnly? CheckIn { get; set; }
    public TimeOnly? CheckOut { get; set; }
    public string Status { get; set; } = "Zamanında";
}

public class BranchLocation
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Manager { get; set; } = string.Empty;
    public int LineCount { get; set; }
    public bool IsActive { get; set; } = true;
}

public class EmployeeRecord
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string TeamName { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

public class ShiftTeam
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Leader { get; set; } = string.Empty;
    public string LineAssigned { get; set; } = string.Empty;
    public int MemberCount { get; set; }
    public bool IsActive { get; set; } = true;
}

public class WorkSchedulePlan
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TimeOnly StartTime { get; set; } = new(8, 0);
    public TimeOnly EndTime { get; set; } = new(16, 0);
    public int BreakMinutes { get; set; } = 45;
    public decimal OvertimeMultiplier { get; set; } = 1.5m;
    public bool IsActive { get; set; } = true;
}

public class OvertimePolicy
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>Fazla mesai ücret çarpanı (örn. 1,50 = %50 zamlı).</summary>
    public decimal Multiplier { get; set; } = 1.5m;
    public int MaxDailyHours { get; set; }
    public string BreakPolicy { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

public class PayrollSummary
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string TeamName { get; set; } = string.Empty;
    public int WorkedDays { get; set; }
    public decimal RegularHours { get; set; }
    public decimal OvertimeHours { get; set; }
    public decimal BaseSalary { get; set; }
    public decimal BonusAmount { get; set; }
    public decimal TotalPay => BaseSalary + BonusAmount + (OvertimeHours * (BaseSalary / 176m) * 1.5m);
    public string Status { get; set; } = "Bekliyor";
}

public class LeaveRequestRecord
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string LeaveType { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int Days { get; set; } = 1;
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Bekliyor";
}

public class OperationTaskRecord
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Category { get; set; } = "Görev";
    public string Title { get; set; } = string.Empty;
    public string LineCode { get; set; } = "HAT-01";
    public int ImpactMinutesOrQty { get; set; }
    public string Owner { get; set; } = string.Empty;
    public string Status { get; set; } = "Açık";

    /// <summary>Kaydın oluşturulma zamanı: dashboard ve raporlar dönemi buna göre filtreler.</summary>
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class MasterDataCode
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

public class SupportTicketRecord
{
    public int Id { get; set; }
    public string TicketNo { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Requester { get; set; } = string.Empty;
    public string Priority { get; set; } = "Orta";
    public string Status { get; set; } = "Açık";
}