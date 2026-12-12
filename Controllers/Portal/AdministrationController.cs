using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Ana veri kodları, ayarlar, kullanım kılavuzu, destek talepleri, denetim izi ve kayıt silme.</summary>
[Route("Portal/[action]")]
public sealed class AdministrationController : PortalControllerBase
{
    private readonly RecordDeletionService _deletion;

    public AdministrationController(AppDbContext db, AuditTrail audit, RecordDeletionService deletion)
        : base(db, audit)
    {
        _deletion = deletion;
    }

    public IActionResult MasterCodes(string? search, string? status)
    {
        IQueryable<MasterDataCode> list = _db.MasterDataCodes.AsNoTracking();
        list = list.Search(search, x => x.Code, x => x.Type, x => x.Description);
        if (!string.IsNullOrWhiteSpace(status) && status != "Tümü")
        {
            var st = Normalize(status);
            list = list.Where(x => ListFilter.Normalize(x.Type) == st);
        }
        return View(new MasterCodesViewModel(list.OrderBy(x => x.Id).ToList(), search, status ?? "Tümü"));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddMasterCode(string code, string type, string description)
    {
        var cleanCode = InputRules.Code(code);
        var cleanDescription = InputRules.Text(description);
        if (InputRules.First(InputRules.CodeRule(cleanCode, "Kod"), InputRules.Length(cleanDescription, "Açıklama", 3, 250)) is { } error)
        {
            TempData["ErrorMessage"] = error; // eskiden geçersiz form sessizce yok sayılıyordu
            return RedirectToAction(nameof(MasterCodes));
        }
        if (_db.MasterDataCodes.Any(m => m.Code == cleanCode))
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' kodu zaten kayıtlı.";
            return RedirectToAction(nameof(MasterCodes));
        }

        var item = new MasterDataCode
        {
            Code = cleanCode,
            Type = InputRules.TextOr(type, "Üretim Hattı"),
            Description = cleanDescription,
            IsActive = true
        };
        _db.MasterDataCodes.Add(item);
        LogAudit("Ana Veri", "Kod Eklendi", $"{item.Code} ({item.Type}) - {item.Description}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{item.Code} kodu eklendi.";
        return RedirectToAction(nameof(MasterCodes));
    }

    public IActionResult Settings() => View();

    public IActionResult UserGuide() => View();

    public IActionResult Support(string? search, string? status, int page = 1)
    {
        IQueryable<SupportTicketRecord> list = _db.SupportTicketRecords.AsNoTracking();
        list = list.Search(search, x => x.TicketNo, x => x.Subject, x => x.Module, x => x.Requester);
        if (!string.IsNullOrWhiteSpace(status) && status != "Tümü")
        {
            var st = Normalize(status);
            list = list.Where(x => ListFilter.Normalize(x.Status) == st);
        }
        var (items, pager) = list.OrderByDescending(x => x.Id).ToPage(page);
        return View(new SupportViewModel(items, pager, search, status ?? "Tümü"));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddSupportTicket(string subject, string module, string requester, string priority)
    {
        var cleanSubject = InputRules.Text(subject);
        if (InputRules.Length(cleanSubject, "Talep konusu", 5, 200) is { } error)
        {
            TempData["ErrorMessage"] = error; // eskiden geçersiz form sessizce yok sayılıyordu
            return RedirectToAction(nameof(Support));
        }

        // Count()+101 silinen kayıtlardan sonra çakışabiliyordu; en büyük Id'den türetiliyor.
        var nextNum = (_db.SupportTicketRecords.Max(x => (int?)x.Id) ?? 0) + 101;
        var ticket = new SupportTicketRecord
        {
            TicketNo = $"SUP-{nextNum}",
            Subject = cleanSubject,
            Module = InputRules.TextOr(module, "Genel"),
            Requester = string.IsNullOrWhiteSpace(requester) ? CurrentActor() : requester.Trim(),
            Priority = InputRules.TextOr(priority, "Orta"),
            Status = "Açık"
        };
        _db.SupportTicketRecords.Add(ticket);
        LogAudit("Destek", "Talep Açıldı", $"{ticket.TicketNo} [{ticket.Priority}] {ticket.Module} - {ticket.Subject}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{ticket.TicketNo} numaralı destek talebi açıldı.";
        return RedirectToAction(nameof(Support));
    }

    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> AuditLogs(string? moduleName, string? actor, string? search, DateTime? fromDate, DateTime? toDate, string? anchor)
    {
        var query = _db.AuditLogs.AsQueryable();

        if (!string.IsNullOrWhiteSpace(moduleName) && moduleName != "ALL")
        {
            query = query.Where(x => (x.Module ?? string.Empty) == moduleName);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            var act = actor.Trim();
            // Eskiden boş metin içinde arıyordu ("".Contains(...)), bu yüzden kişi filtresi hiç sonuç döndürmüyordu.
            query = query.Where(x => (x.UserName ?? string.Empty).Contains(act) || (x.Role ?? string.Empty).Contains(act));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            query = query.Where(x =>
                (x.Action ?? string.Empty).Contains(q) ||
                (x.Detail ?? string.Empty).Contains(q) ||
                (x.Module ?? string.Empty).Contains(q));
        }

        // Gün sınırları fabrika saatine göre; kayıtlar UTC.
        if (fromDate.HasValue)
        {
            var start = FactoryTime.DayStartUtc(DateOnly.FromDateTime(fromDate.Value));
            query = query.Where(x => x.CreatedAt >= start);
        }

        if (toDate.HasValue)
        {
            var end = FactoryTime.DayStartUtc(DateOnly.FromDateTime(toDate.Value).AddDays(1));
            query = query.Where(x => x.CreatedAt < end);
        }

        var rows = query
            .OrderByDescending(x => x.Id)
            .Take(500)
            .ToList();

        var model = new AuditLogsViewModel
        {
            Items = rows,
            SelectedModule = moduleName ?? "ALL",
            SelectedActor = actor ?? string.Empty,
            SelectedSearch = search ?? string.Empty,
            FromDate = fromDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            ToDate = toDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            Modules = _db.AuditLogs
                .Select(x => x.Module)
                .Where(m => m != null && m != "")
                .Distinct()
                .OrderBy(m => m)
                .ToList()!,

            // Hash zinciri: kayıtlar sonradan değiştirildi ya da aradan silindi mi?
            ChainReport = await AuditChain.VerifyAsync(_db, HttpContext.RequestAborted),

            // Çapa: zincirin son halkası dışarıda saklanır; sonradan girilen çapa zincirde yoksa kuyruktan silme
            // ya da zincirin yeniden yazılması vardır (zincirin kendisi bunu gösteremez).
            Anchor = await AuditChain.LatestAnchorAsync(_db, HttpContext.RequestAborted),
            AnchorInput = string.IsNullOrWhiteSpace(anchor) ? string.Empty : anchor.Trim(),
            AnchorCheck = string.IsNullOrWhiteSpace(anchor) ? null : await AuditChain.CheckAnchorAsync(_db, anchor, HttpContext.RequestAborted)
        };

        return View(model);
    }

    /// <summary>Kayıt silme: kurallar ve denetim kaydı RecordDeletionService'te.</summary>
    [Authorize(Roles = AppRoles.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [BlockedInPublicDemo(DemoAccountCardsOnly = true)]
    public async Task<IActionResult> DeleteRecord(string? entity, int id, string? returnAction)
    {
        var targetAction = string.IsNullOrWhiteSpace(returnAction) ? "DowntimeAnalysis" : returnAction.Trim();
        var result = await _deletion.DeleteAsync(entity, id, AuditActor.From(User));
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToPortalAction(targetAction);
    }
}
