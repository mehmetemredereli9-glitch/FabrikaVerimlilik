using System;

namespace FabrikaVerimlilik.Models.Enterprise
{
    public sealed class ActionItemRecord
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string LineCode { get; set; } = "HAT-01";
        public string ShiftCode { get; set; } = "VARDIYA-A";
        public string RootCauseCategory { get; set; } = "Duruş";
        public string Title { get; set; } = string.Empty;
        public string AssigneeName { get; set; } = string.Empty;
        public string AssigneeRole { get; set; } = "Vardiya Mühendisi";
        public DateTime DueDate { get; set; } = FabrikaVerimlilik.Services.FactoryTime.Now.Date.AddDays(1); // fabrika takviminde gün (saat yok)
        public string Status { get; set; } = "Açık"; // Açık, Devam Ediyor, Kapalı
        public decimal EstimatedCostTry { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Kim açtı, kim ne zaman kapattı: aksiyonun izlenebilirliği için.
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime? ClosedAt { get; set; }
        public string? ClosedBy { get; set; }
    }

    public sealed class ShiftHandoverRecord
    {
        public int Id { get; set; }
        public string OutgoingShiftCode { get; set; } = string.Empty;
        public string IncomingShiftCode { get; set; } = string.Empty;
        public string LineCode { get; set; } = "HAT-01";
        public string HandoverBy { get; set; } = string.Empty;
        public string AcknowledgedBy { get; set; } = string.Empty;
        public bool IsAcknowledged { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public string OpenIssuesSummary { get; set; } = string.Empty;
        public string StockAndSafetyNotes { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class ThresholdRuleRecord
    {
        public int Id { get; set; }
        public string MetricName { get; set; } = string.Empty; // MinOeePercent, MaxScrapUnits, MaxDowntimeMinutes
        public decimal ThresholdValue { get; set; }
        public decimal HourlyDowntimeCostTry { get; set; } = 4500m;
        public decimal UnitScrapCostTry { get; set; } = 185m;
        public bool IsActive { get; set; } = true;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class EnterpriseControlViewModel
    {
        public decimal MinimumOeeTarget { get; set; } = 82.0m;
        public int MaxScrapThreshold { get; set; } = 10;
        public int MaxDowntimeThresholdMinutes { get; set; } = 25;
        public decimal HourlyDowntimeCostTry { get; set; } = 4500m;
        public decimal UnitScrapCostTry { get; set; } = 185m;
        public decimal TotalEstimatedLossTry { get; set; }
        public decimal DowntimeLossTry { get; set; }
        public decimal ScrapLossTry { get; set; }
        public int OpenActionCount { get; set; }
        public int OverdueActionCount { get; set; }
        public int PendingHandoverCount { get; set; }
        public int CostPeriodDays { get; set; }
        public int ClosedShiftCount { get; set; }
        public string CurrentActor { get; set; } = string.Empty;
        public string[] ThresholdAlerts { get; set; } = Array.Empty<string>();
        public ActionItemRecord[] Actions { get; set; } = Array.Empty<ActionItemRecord>();
        public ShiftHandoverRecord[] Handovers { get; set; } = Array.Empty<ShiftHandoverRecord>();
        public LineCostBreakdownItem[] LineCosts { get; set; } = Array.Empty<LineCostBreakdownItem>();
        /// <summary>Aksiyon ve devir teslim formlarındaki hat seçimi.</summary>
        public List<string> ActiveLines { get; set; } = new();
        public FabrikaVerimlilik.Services.BackupOverview? Backup { get; set; }
    }

    public sealed class LineCostBreakdownItem
    {
        public string LineCode { get; set; } = string.Empty;
        public int DowntimeMinutes { get; set; }
        public int ScrapUnits { get; set; }
        public decimal DowntimeCostTry { get; set; }
        public decimal ScrapCostTry { get; set; }
        public decimal TotalCostTry { get; set; }
    }
}