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

    /// <summary>
    /// Olayın olduğu an (UTC). Vardiya eşlemesi, filtreler ve analitik bunu kullanır; CreatedAt kaydın girildiği andır.
    /// Verilmezse kaydederken CreatedAt'e eşitlenir (AppDbContext).
    /// </summary>
    public DateTime OccurredAt { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Category { get; set; } = "Görev";
    public string Title { get; set; } = string.Empty;
    public string LineCode { get; set; } = "HAT-01";
    public int ImpactMinutesOrQty { get; set; }
    public string Owner { get; set; } = string.Empty;
    public string Status { get; set; } = "Açık";

    /// <summary>
    /// Duruşun kayıp sınıfı (<see cref="FabrikaVerimlilik.Services.LossClasses"/>): Arıza, Planlı ya da
    /// Malzeme / Organizasyon. Yalnızca duruş kayıtlarında dolu; MTBF / MTTR yalnızca arızaları sayar.
    /// </summary>
    public string LossClass { get; set; } = string.Empty;

    /// <summary>Duruş nedeni kodu (<see cref="FabrikaVerimlilik.Services.DowntimeReasons"/>); Pareto buna göre gruplanır. Title yalnızca nottur.</summary>
    public string ReasonCode { get; set; } = string.Empty;

    /// <summary>Kaydın oluşturulma anı (UTC): dashboard ve raporlar dönemi, vardiya kapanışı vardiyayı buna göre bulur.</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Duruş / fire kaydının sayıldığı vardiya kapanışı. Kapanışta, aynı hat ve vardiya saatlerindeki bağsız kayıtlar
    /// buraya bağlanır; böylece bir kayıp iki vardiyada sayılamaz ve kilitli vardiyanın kaydı sessizce değiştirilemez.
    /// </summary>
    public int? ShiftClosureId { get; set; }

    public ShiftClosureRecord? ShiftClosure { get; set; }

    // Arama ve filtre sütunları (Türkçe normalleştirilmiş, indeksli); AppDbContext kaydederken doldurur, elle atanmaz.
    /// <summary>Code, Title, Owner, LineCode alanlarının birleşik arama anahtarı.</summary>
    public string SearchKey { get; set; } = string.Empty;
    public string CategoryKey { get; set; } = string.Empty;
    public string StatusKey { get; set; } = string.Empty;
    public string LineKey { get; set; } = string.Empty;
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