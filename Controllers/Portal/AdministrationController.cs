using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Ana veri kodları, ayarlar, kullanım kılavuzu, destek talepleri, denetim izi ve kayıt silme.</summary>
[Route("Portal/[action]")]
public sealed class AdministrationController : PortalControllerBase
{
    public AdministrationController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    public IActionResult MasterCodes(string? search, string? status)
    {
        var list = _db.MasterDataCodes.ToList().AsEnumerable();
        list = list.Search(search, x => x.Code, x => x.Type, x => x.Description);
        if (!string.IsNullOrWhiteSpace(status) && status != "Tümü")
        {
            var st = Normalize(status);
            list = list.Where(x => Normalize(x.Type) == st);
        }
        ViewBag.Search = search;
        ViewBag.Status = status ?? "Tümü";
        return View(list.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddMasterCode(string code, string type, string description)
    {
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(description))
        {
            var item = new MasterDataCode
            {
                Code = code.Trim().ToUpperInvariant(),
                Type = string.IsNullOrWhiteSpace(type) ? "Üretim Hattı" : type.Trim(),
                Description = description.Trim(),
                IsActive = true
            };
            _db.MasterDataCodes.Add(item);
            LogAudit("Ana Veri", "Kod Eklendi", $"{item.Code} ({item.Type}) - {item.Description}");
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(MasterCodes));
    }

    public IActionResult Settings() => View();

    public IActionResult UserGuide() => View();

    public IActionResult Support(string? search, string? status)
    {
        var list = _db.SupportTicketRecords.ToList().AsEnumerable();
        list = list.Search(search, x => x.TicketNo, x => x.Subject, x => x.Module, x => x.Requester);
        if (!string.IsNullOrWhiteSpace(status) && status != "Tümü")
        {
            var st = Normalize(status);
            list = list.Where(x => Normalize(x.Status) == st);
        }
        ViewBag.Search = search;
        ViewBag.Status = status ?? "Tümü";
        return View(list.OrderByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddSupportTicket(string subject, string module, string requester, string priority)
    {
        if (!string.IsNullOrWhiteSpace(subject))
        {
            // Count()+101 silinen kayıtlardan sonra çakışabiliyordu; en büyük Id'den türetiliyor.
            var nextNum = (_db.SupportTicketRecords.Max(x => (int?)x.Id) ?? 0) + 101;
            var ticket = new SupportTicketRecord
            {
                TicketNo = $"SUP-{nextNum}",
                Subject = subject.Trim(),
                Module = string.IsNullOrWhiteSpace(module) ? "Genel" : module.Trim(),
                Requester = string.IsNullOrWhiteSpace(requester) ? CurrentActor() : requester.Trim(),
                Priority = string.IsNullOrWhiteSpace(priority) ? "Orta" : priority.Trim(),
                Status = "Açık"
            };
            _db.SupportTicketRecords.Add(ticket);
            LogAudit("Destek", "Talep Açıldı", $"{ticket.TicketNo} [{ticket.Priority}] {ticket.Module} - {ticket.Subject}");
            _db.SaveChanges();
        }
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

        ViewBag.SelectedModule = moduleName ?? "ALL";
        ViewBag.SelectedActor = actor ?? string.Empty;
        ViewBag.SelectedSearch = search ?? string.Empty;
        ViewBag.FromDate = fromDate?.ToString("yyyy-MM-dd") ?? string.Empty;
        ViewBag.ToDate = toDate?.ToString("yyyy-MM-dd") ?? string.Empty;
        ViewBag.Modules = _db.AuditLogs
            .Select(x => x.Module)
            .Where(m => m != null && m != "")
            .Distinct()
            .OrderBy(m => m)
            .ToList();

        // Hash zinciri: kayıtlar sonradan değiştirildi ya da aradan silindi mi?
        ViewBag.ChainReport = await AuditChain.VerifyAsync(_db, HttpContext.RequestAborted);

        // Çapa: zincirin son halkası dışarıda saklanır; sonradan girilen çapa zincirde yoksa kuyruktan silme
        // ya da zincirin yeniden yazılması vardır (zincirin kendisi bunu gösteremez).
        ViewBag.Anchor = await AuditChain.LatestAnchorAsync(_db, HttpContext.RequestAborted);
        if (!string.IsNullOrWhiteSpace(anchor))
        {
            ViewBag.AnchorInput = anchor.Trim();
            ViewBag.AnchorCheck = await AuditChain.CheckAnchorAsync(_db, anchor, HttpContext.RequestAborted);
        }

        return View(rows);
    }

    [Authorize(Roles = AppRoles.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DeleteRecord(string? entity, int id, string? returnAction)
    {
        var targetAction = string.IsNullOrWhiteSpace(returnAction) ? "DowntimeAnalysis" : returnAction.Trim();
        var cleanEntity = (entity ?? string.Empty).Trim();

        if (id <= 0 || string.IsNullOrWhiteSpace(cleanEntity))
        {
            TempData["ErrorMessage"] = "Geçersiz silme isteği.";
            return RedirectToPortalAction(targetAction);
        }

        var deleted = false;
        var label = $"#{id}";
        var actor = CurrentActor();

        switch (cleanEntity)
        {
            case "Attendance":
                var att = _db.AttendanceRecords.FirstOrDefault(x => x.Id == id);
                if (att != null)
                {
                    label = $"{att.Code} - {att.EmployeeName}";
                    LogAudit("Giriş-Çıkış", "Kayıt Silindi", $"{label} | Silen: {actor}");
                    _db.AttendanceRecords.Remove(att);
                    deleted = true;
                }
                break;
            case "Personnel":
                var emp = _db.EmployeeRecords.FirstOrDefault(x => x.Id == id);
                if (emp != null)
                {
                    label = $"{emp.Code} - {emp.FullName}";
                    LogAudit("Personel", "Kayıt Silindi", $"{label} | Silen: {actor}");
                    // Bağlı hesabın oturumundaki sicil eskir: oturum düşürülür (bağ veritabanında SetNull ile kalkar).
                    foreach (var account in _db.SystemUsers.Where(u => u.EmployeeId == emp.Id))
                        account.SecurityStamp = SystemUser.NewSecurityStamp();
                    _db.EmployeeRecords.Remove(emp);
                    deleted = true;
                }
                break;
            case "Team":
                var tm = _db.ShiftTeams.FirstOrDefault(x => x.Id == id);
                if (tm != null)
                {
                    label = $"{tm.Code} - {tm.Name}";
                    LogAudit("Ekipler", "Ekip Silindi", $"{label} | Silen: {actor}");
                    _db.ShiftTeams.Remove(tm);
                    deleted = true;
                }
                break;
            case "Task":
                var tsk = _db.OperationTaskRecords.FirstOrDefault(x => x.Id == id);
                var lockedOwner = tsk?.ShiftClosureId is { } ownerId
                    ? _db.ShiftClosures.Where(c => c.Id == ownerId && c.IsLocked).Select(c => c.ShiftCode).FirstOrDefault()
                    : null;
                if (lockedOwner != null)
                {
                    // Kilitli bir kapanışta sayılmış kayıp silinirse kapanıştaki toplam ile kayıtlar ayrışır.
                    TempData["ErrorMessage"] = $"{tsk!.Code} kilitli {lockedOwner} vardiya kapanışında sayıldı; silmek için önce kapanışın kilidini açın.";
                    return RedirectToPortalAction(targetAction);
                }
                if (tsk != null)
                {
                    label = $"{tsk.Code} - {tsk.Title}";
                    LogAudit("Vardiya Görevleri", "Kayıt Silindi", $"{label} | Silen: {actor}");
                    _db.OperationTaskRecords.Remove(tsk);
                    deleted = true;
                }
                break;
            case "Leave":
                var lv = _db.LeaveRequestRecords.FirstOrDefault(x => x.Id == id);
                if (lv != null)
                {
                    label = $"{lv.Code} - {lv.EmployeeName} ({lv.LeaveType})";
                    LogAudit("İzin Yönetimi", "İzin Talebi Silindi", $"{label} | Silen: {actor}");
                    _db.LeaveRequestRecords.Remove(lv);
                    deleted = true;
                }
                break;
            case "ShiftClosure":
                var closure = _db.ShiftClosures.FirstOrDefault(x => x.Id == id);
                if (closure != null)
                {
                    // Kapanışlar OEE ve maliyet raporlarına giren kayıtlardır: kilitliyken silinemez,
                    // önce bilinçli olarak kilidi açılmalıdır (açma işlemi de denetim izine yazılır).
                    if (closure.IsLocked)
                    {
                        TempData["ErrorMessage"] = $"{closure.ShiftCode} ({closure.LineCode}) kilitli. Silmek için önce kilidini açın.";
                        return RedirectToPortalAction(targetAction);
                    }
                    label = $"{closure.ShiftCode} ({closure.LineCode})";
                    LogAudit("Vardiya Kapanış", "Vardiya Kapanışı Silindi",
                        $"{label} | Üretim: {closure.ProducedUnits}/{closure.PlannedUnits} | OEE: %{closure.OeeScore} | Silen: {actor}");
                    _db.ShiftClosures.Remove(closure);
                    deleted = true;
                }
                break;
            default:
                TempData["ErrorMessage"] = $"Desteklenmeyen kayıt türü '{cleanEntity}'.";
                return RedirectToPortalAction(targetAction);
        }

        if (deleted)
        {
            _db.SaveChanges();
            TempData["SuccessMessage"] = $"{label} kaydı silindi.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Kayıt bulunamadı ({cleanEntity} #{id}).";
        }

        return RedirectToPortalAction(targetAction);
    }
}
