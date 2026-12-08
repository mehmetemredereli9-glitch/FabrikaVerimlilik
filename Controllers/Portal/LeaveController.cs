using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>İzin talepleri, onay akışı ve izin bakiyeleri.</summary>
[Route("Portal/[action]")]
public sealed class LeaveController : PortalControllerBase
{
    public LeaveController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    public IActionResult LeaveRequests(string? search, string? status, string? leaveType)
    {
        var all = _db.LeaveRequestRecords.ToList();
        var defaultTypes = new[] { "Y\u0131ll\u0131k \u0130zin", "Mazeret \u0130zni", "Rapor / Sa\u011fl\u0131k", "\u00dccretsiz \u0130zin" };
        var types = defaultTypes
            .Concat(all.Select(x => x.LeaveType))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        IEnumerable<LeaveRequestRecord> query = all;

        // Operatör yalnızca KENDİ taleplerini görür: izin nedenleri ("Doktor raporu" gibi) sağlık
        // bilgisi içerebilir ve KVKK kapsamında başka çalışanlarla paylaşılmamalıdır.
        if (IsWorker)
        {
            var own = CurrentEmployeeCode();
            query = own is null ? Enumerable.Empty<LeaveRequestRecord>() : query.Where(x => Normalize(x.Code) == Normalize(own));
            ViewBag.OwnEmployeeCode = own;
        }

        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.LeaveType, x => x.Reason);
        query = query.WhereEquals(leaveType, x => x.LeaveType);
        query = query.WhereEquals(status, x => x.Status);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.LeaveType = string.IsNullOrWhiteSpace(leaveType) ? "T\u00fcm\u00fc" : leaveType.Trim();
        ViewBag.LeaveTypes = types;
        return View(query.OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddLeaveRequest(string? code, string? employeeName, string? leaveType, string? startDate, string? endDate, int days, string? reason)
    {
        // Operatör yalnızca KENDİ adına talep açabilir: sicil ve ad formdan değil, oturumdaki
        // kullanıcının bağlı personel kartından alınır. (Eskiden başkası adına talep açılabiliyordu.)
        if (IsWorker)
        {
            code = CurrentEmployeeCode();
            employeeName = User.Identity?.Name;
            if (code is null)
            {
                TempData["ErrorMessage"] = "Hesabınız bir personel kartına bağlı değil. İzin talebi için yöneticinizle görüşün.";
                return RedirectToAction(nameof(LeaveRequests));
            }
        }

        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        var cleanEmp = (employeeName ?? string.Empty).Trim();
        var cleanType = string.IsNullOrWhiteSpace(leaveType) ? "Yıllık İzin" : leaveType.Trim();
        var cleanReason = (reason ?? string.Empty).Trim();

        if (cleanCode.Length < 3 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "Sicil numarası 3 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (cleanEmp.Length < 3 || cleanEmp.Length > 100)
        {
            TempData["ErrorMessage"] = "Personel adı soyadı en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        // Tarihler formdaki tarih seçiciden yyyy-MM-dd gelir; eski "gg.aa.yyyy" yazımı da kabul edilir.
        if (!TryParseDate(startDate, out var start) || !TryParseDate(endDate, out var end))
        {
            TempData["ErrorMessage"] = "Başlangıç ve bitiş tarihi geçerli olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (end < start)
        {
            TempData["ErrorMessage"] = "İzin bitiş tarihi başlangıç tarihinden önce olamaz.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        // Gün sayısı tarihlerden hesaplanır (iki uç dahil); ayrıca girilen değerle tutarsızlık oluşamaz.
        days = end.DayNumber - start.DayNumber + 1;
        if (days > 60)
        {
            TempData["ErrorMessage"] = "Tek talepte en fazla 60 günlük izin istenebilir.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        // Aynı kişinin reddedilmemiş başka bir izniyle tarih çakışıyorsa talep açılmaz
        // (iki aralık çakışır: biri bitmeden diğeri başlamışsa).
        var overlapping = _db.LeaveRequestRecords
            .Where(l => l.Code.ToUpper() == cleanCode.ToUpper() && l.Status != LeaveStatus.Rejected
                     && l.StartDate <= end && l.EndDate >= start)
            .Select(l => new { l.StartDate, l.EndDate, l.Status })
            .FirstOrDefault();
        if (overlapping is not null)
        {
            TempData["ErrorMessage"] = $"Bu tarihlerle çakışan bir izin talebi zaten var: {overlapping.StartDate:dd.MM.yyyy} - {overlapping.EndDate:dd.MM.yyyy} ({overlapping.Status}).";
            return RedirectToAction(nameof(LeaveRequests));
        }

        _db.LeaveRequestRecords.Add(new LeaveRequestRecord
        {
            Code = cleanCode,
            EmployeeName = cleanEmp,
            LeaveType = cleanType,
            StartDate = start,
            EndDate = end,
            Days = days,
            Reason = string.IsNullOrWhiteSpace(cleanReason) ? "Operasyonel izin talebi" : cleanReason,
            Status = LeaveStatus.Pending // eskiden "Beklemede" yazılıyordu, her yer "Bekliyor" sayıyordu
        });
        LogAudit("İzin Yönetimi", "Yeni İzin Talebi", $"{cleanCode} - {cleanEmp} ({cleanType}, {start:dd.MM.yyyy} - {end:dd.MM.yyyy}, {days} gün)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanEmp} için {days} günlük izin talebi oluşturuldu.";
        return RedirectToAction(nameof(LeaveRequests));
    }

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        var formats = new[] { "yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy" };
        return DateOnly.TryParseExact((value ?? string.Empty).Trim(), formats, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out date);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public IActionResult SetLeaveStatus(int id, string? status)
    {
        // Yalnızca "Onaylandı" ya da "Reddedildi"; eskiden formdan gelen her metin durum olarak kaydediliyordu.
        if (status != LeaveStatus.Approved && status != LeaveStatus.Rejected)
        {
            TempData["ErrorMessage"] = "Geçersiz izin durumu.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        var item = _db.LeaveRequestRecords.FirstOrDefault(x => x.Id == id);
        if (item is null)
        {
            TempData["ErrorMessage"] = "İzin talebi bulunamadı.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (!LeaveStatus.IsPending(item.Status))
        {
            TempData["ErrorMessage"] = $"{item.EmployeeName} talebi zaten '{item.Status}' durumunda.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        // Dört göz ilkesi: kimse kendi izin talebini onaylayamaz / reddedemez.
        var own = CurrentEmployeeCode();
        if (own is null)
        {
            TempData["ErrorMessage"] = "Onay için hesabınızın bir personel kartına bağlı olması gerekir (dört göz ilkesi kimin onayladığını bilmelidir).";
            return RedirectToAction(nameof(LeaveRequests));
        }
        if (string.Equals(item.Code, own, StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Kendi izin talebinizi onaylayamazsınız; başka bir yetkili onaylamalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        item.Status = status;
        LogAudit("İzin Yönetimi", status == LeaveStatus.Approved ? "İzin Onaylandı" : "İzin Reddedildi",
            $"{item.Code} - {item.EmployeeName} ({item.LeaveType}, {item.Days} gün, {item.StartDate:dd.MM.yyyy} - {item.EndDate:dd.MM.yyyy})");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{item.EmployeeName} izin talebi: {status}.";
        return RedirectToAction(nameof(LeaveRequests));
    }

    [Authorize(Roles = AppRoles.AdminOrEngineer)]
    public IActionResult LeaveBalances(string? search, string? status, string? leaveType)
    {
        var all = _db.LeaveRequestRecords.ToList();
        var defaultTypes = new[] { "Y\u0131ll\u0131k \u0130zin", "Mazeret \u0130zni", "Rapor / Sa\u011fl\u0131k", "\u00dccretsiz \u0130zin" };
        var types = defaultTypes
            .Concat(all.Select(x => x.LeaveType))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        IEnumerable<LeaveRequestRecord> query = all;

        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.LeaveType);
        query = query.WhereEquals(leaveType, x => x.LeaveType);
        query = query.WhereEquals(status, x => x.Status);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.LeaveType = string.IsNullOrWhiteSpace(leaveType) ? "T\u00fcm\u00fc" : leaveType.Trim();
        ViewBag.LeaveTypes = types;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }
}
