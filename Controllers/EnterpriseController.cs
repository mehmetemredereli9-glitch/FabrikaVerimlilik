using System;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Controllers
{
    public sealed class EnterpriseController : Controller
    {
        private readonly EnterpriseGovernanceService _service;

        public EnterpriseController(IHostEnvironment env)
        {
            _service = new EnterpriseGovernanceService(env.ContentRootPath);
        }

        [HttpGet]
        public IActionResult Index()
        {
            var vm = _service.BuildControlViewModel();
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddAction(string lineCode, string shiftCode, string rootCause, string title, string assigneeName, string assigneeRole, DateTime dueDate, decimal estimatedCostTry)
        {
            if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(assigneeName))
            {
                var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Selin Doğan (SF-301)";
                _service.CreateAction(lineCode, shiftCode, rootCause, title, assigneeName, assigneeRole, dueDate, estimatedCostTry, actor);
                TempData["EnterpriseStatus"] = "Yeni aksiyon kaydı oluşturuldu ve denetim izine işlendi.";
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult CloseAction(int id)
        {
            var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Selin Doğan (SF-301)";
            _service.CloseAction(id, actor);
            TempData["EnterpriseStatus"] = $"Aksiyon #{id} kapatıldı.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddHandover(string outgoingShiftCode, string incomingShiftCode, string lineCode, string handoverBy, string openIssuesSummary, string stockAndSafetyNotes)
        {
            if (!string.IsNullOrWhiteSpace(outgoingShiftCode) && !string.IsNullOrWhiteSpace(incomingShiftCode))
            {
                var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Zeynep Koç (MH-202)";
                _service.CreateHandover(outgoingShiftCode, incomingShiftCode, lineCode, handoverBy, openIssuesSummary ?? "-", stockAndSafetyNotes ?? "-", actor);
                TempData["EnterpriseStatus"] = "Vardiya devir teslim kaydı oluşturuldu.";
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AcknowledgeHandover(int id, string acknowledgedBy)
        {
            var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Selin Doğan (SF-301)";
            var who = string.IsNullOrWhiteSpace(acknowledgedBy) ? actor : acknowledgedBy;
            _service.AcknowledgeHandover(id, who, actor);
            TempData["EnterpriseStatus"] = $"Devir teslim #{id} onaylandı.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveThresholds(decimal minimumOeeTarget, int maxScrapThreshold, int maxDowntimeThresholdMinutes, decimal hourlyDowntimeCostTry, decimal unitScrapCostTry)
        {
            var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Selin Doğan (SF-301)";
            _service.UpdateThresholdsAndCosts(minimumOeeTarget, maxScrapThreshold, maxDowntimeThresholdMinutes, hourlyDowntimeCostTry, unitScrapCostTry, actor);
            TempData["EnterpriseStatus"] = "Eşik uyarıları ve birim kayıp maliyetleri güncellendi.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BackupDatabase()
        {
            var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name! : "Selin Doğan (SF-301)";
            var file = _service.CreateDatabaseBackup(actor);
            TempData["EnterpriseStatus"] = $"Veritabanı yedeği alındı: {file}";
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public IActionResult ExportCostCsv()
        {
            var csv = _service.BuildExecutiveCsvReport();
            var bytes = Encoding.UTF8.GetPreamble();
            var content = new byte[bytes.Length + Encoding.UTF8.GetByteCount(csv)];
            Buffer.BlockCopy(bytes, 0, content, 0, bytes.Length);
            Encoding.UTF8.GetBytes(csv, 0, csv.Length, content, bytes.Length);
            return File(content, "text/csv; charset=utf-8", "FabrikaVerimlilik_Maliyet_Raporu.csv");
        }
    }
}