using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Models.ViewModels;

// Portal ekranlarının view model'leri. Filtre alanları formu geri doldurur; seçenek listeleri açılır kutuları besler.

public sealed record MasterCodesViewModel(List<MasterDataCode> Items, string? Search, string Status);

public sealed record SupportViewModel(List<SupportTicketRecord> Items, PageInfo Pager, string? Search, string Status);

public sealed class AuditLogsViewModel
{
    public required List<AuditLogRecord> Items { get; init; }
    public required string SelectedModule { get; init; }
    public required string SelectedActor { get; init; }
    public required string SelectedSearch { get; init; }
    public required string FromDate { get; init; }
    public required string ToDate { get; init; }
    public required List<string> Modules { get; init; }
    public required AuditChainReport ChainReport { get; init; }
    public AuditAnchor? Anchor { get; init; }
    public string AnchorInput { get; init; } = string.Empty;
    public AuditAnchorCheck? AnchorCheck { get; init; }
}

/// <summary>Giriş-çıkış ve geç kalanlar ekranlarının ortak modeli.</summary>
public sealed record AttendanceViewModel(
    List<AttendanceRecord> Items, PageInfo Pager, string Search, string Status, string Branch, List<string> Branches);

public sealed record ErpPageViewModel(ErpOverview Overview, string Status);

/// <summary>Şubeler ve Konumlar ekranlarının ortak modeli.</summary>
public sealed record BranchesViewModel(
    List<BranchLocation> Items, string Search, string Status, string City, List<string> Cities);

public sealed record StationsViewModel(
    List<ProductionLine> Items, Dictionary<string, int> ClosureCounts, string Search, string Status);

public sealed record LeaveRequestsViewModel(
    List<LeaveRequestRecord> Items, PageInfo Pager, string Search, string Status, string LeaveType,
    List<string> LeaveTypes, string? OwnEmployeeCode);

/// <summary>Görevler ve Duruş &amp; Fire ekranlarının ortak modeli. <see cref="Lines"/> aktif hatlardır.</summary>
public sealed class OperationListViewModel
{
    public required List<OperationTaskRecord> Items { get; init; }
    public required PageInfo Pager { get; init; }
    public required string Search { get; init; }
    public required string Status { get; init; }
    public required string Line { get; init; }
    public required string Category { get; init; }
    public string From { get; init; } = string.Empty;
    public string To { get; init; } = string.Empty;
    public required List<string> Lines { get; init; }
    public required List<string> Statuses { get; init; }
    public required List<string> Categories { get; init; }
}

public sealed record PersonnelViewModel(
    List<EmployeeRecord> Items, PageInfo Pager, string Search, string Status, string Team, string Role,
    List<string> Teams, List<string> Roles);

public sealed record TeamsViewModel(List<ShiftTeam> Items, string Search, string Line, List<string> Lines);

public sealed class ShiftClosuresViewModel
{
    public required List<ShiftClosureRecord> Items { get; init; }
    public required PageInfo Pager { get; init; }
    public required string Search { get; init; }
    public required string Line { get; init; }
    public required string LockState { get; init; }
    /// <summary>Filtre kutusu: aktif hatlar ve geçmiş kapanışlarda geçen hatlar.</summary>
    public required List<string> Lines { get; init; }
    /// <summary>Kapanış formu: yalnızca aktif hatlar.</summary>
    public required List<string> ActiveLines { get; init; }
    public required int DuplicateClosureCount { get; init; }
    public required double OeeTarget { get; init; }
    /// <summary>Kapanış Id'si → bağlı duruş / fire kaydı sayısı.</summary>
    public required Dictionary<int, int> LinkedCounts { get; init; }
    public required ShiftWindow DefaultWindow { get; init; }
    public ShiftLossSuggestion? DefaultSuggestion { get; init; }
}

public sealed record WorkSchedulesViewModel(
    EnterpriseScheduleBoardViewModel Board, EnterpriseScheduleBoardViewModel PreviousBoard, List<string> ActiveLines);

public sealed record OvertimeRulesViewModel(List<OvertimePolicy> Items, string Search);
