using System.Globalization;
using System.Text;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Kurumsal Kontrol Merkezi: maliyet, aksiyon, devir teslim, eşikler ve yedek. Yalnızca Admin.
/// Controller ince tutulur: girdiyi alır, servise verir, sonucu ekrana taşır.
/// İş kuralları ve veritabanı işlemleri Services klasöründeki servislerdedir.
/// </summary>
[Authorize(Roles = AppRoles.Admin)]
public sealed class EnterpriseController : Controller
{
    private readonly EnterpriseGovernanceService _service;
    private readonly CorrectiveActionService _actions;
    private readonly ShiftHandoverService _handovers;
    private readonly DatabaseBackupService _backup;

    public EnterpriseController(EnterpriseGovernanceService service, CorrectiveActionService actions,
        ShiftHandoverService handovers, DatabaseBackupService backup)
    {
        _service = service;
        _actions = actions;
        _handovers = handovers;
        _backup = backup;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var model = await _service.BuildControlViewModelAsync(CurrentActor().DisplayName);
        model.Backup = _backup.GetOverview();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddAction(string? lineCode, string? shiftCode, string? rootCause, string? title,
        string? assigneeName, string? assigneeRole, DateTime dueDate, string? estimatedCostTry)
    {
        if (!TryParseDecimal(estimatedCostTry, out var cost))
            return Fail("Tahmini maliyet geçerli bir sayı olmalı.");

        var result = await _actions.CreateActionAsync(lineCode, shiftCode, rootCause, title,
            assigneeName, assigneeRole, dueDate, cost, CurrentActor());
        return Show(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseAction(int id)
    {
        return Show(await _actions.CloseActionAsync(id, CurrentActor()));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddHandover(string? outgoingShiftCode, string? incomingShiftCode, string? lineCode,
        string? openIssuesSummary, string? stockAndSafetyNotes)
    {
        var result = await _handovers.CreateHandoverAsync(outgoingShiftCode, incomingShiftCode, lineCode,
            openIssuesSummary, stockAndSafetyNotes, CurrentActor());
        return Show(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcknowledgeHandover(int id)
    {
        return Show(await _handovers.AcknowledgeHandoverAsync(id, CurrentActor()));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> SaveThresholds(string? minimumOeeTarget, int maxScrapThreshold,
        int maxDowntimeThresholdMinutes, string? hourlyDowntimeCostTry, string? unitScrapCostTry)
    {
        if (!TryParseDecimal(minimumOeeTarget, out var minOee) ||
            !TryParseDecimal(hourlyDowntimeCostTry, out var hourlyCost) ||
            !TryParseDecimal(unitScrapCostTry, out var unitCost))
        {
            return Fail("Eşik ve maliyet alanlarına geçerli sayılar girin.");
        }

        var settings = new EnterpriseSettings(minOee, maxScrapThreshold, maxDowntimeThresholdMinutes, hourlyCost, unitCost);
        return Show(await _service.UpdateSettingsAsync(settings, CurrentActor()));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo]
    public async Task<IActionResult> BackupDatabase()
    {
        return Show(await _backup.CreateDatabaseBackupAsync(CurrentActor()));
    }

    [HttpGet]
    public async Task<IActionResult> ExportCostCsv()
    {
        var csv = await _service.BuildExecutiveCsvAsync(CurrentActor());

        // UTF-8 + BOM: Excel Türkçe karakterleri doğru göstersin.
        return File(CsvText.ToExcelBytes(csv), CsvText.ContentType, $"FabrikaVerimlilik_Maliyet_Raporu_{this.Clock().FactoryNow():yyyyMMdd}.csv");
    }

    // ----------------------------------------------------------------------------------

    private AuditActor CurrentActor() => AuditActor.From(User);

    private IActionResult Show(EnterpriseResult result)
    {
        TempData[result.Success ? "EnterpriseStatus" : "EnterpriseError"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    private IActionResult Fail(string message) => Show(EnterpriseResult.Fail(message));

    /// <summary>
    /// "82.5" ve "82,5" ikisini de 82,5 olarak okur. Sunucu Türkçe kültürdeyken varsayılan
    /// model binding "82.5" değerini 825 olarak okuyabilirdi (nokta = binlik ayırıcı).
    /// </summary>
    private static bool TryParseDecimal(string? value, out decimal result)
    {
        var normalized = (value ?? string.Empty).Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }
}
