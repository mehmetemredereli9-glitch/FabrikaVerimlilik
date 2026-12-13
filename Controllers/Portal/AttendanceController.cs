using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>PDKS: vardiya giriş / çıkış hareketleri ve geç kalma kayıtları.</summary>
[Route("Portal/[action]")]
public sealed class AttendanceController : PortalDbControllerBase
{
    public AttendanceController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    public async Task<IActionResult> Attendance(string? search, string? status, string? branch, CancellationToken cancellationToken, int page = 1)
    {
        var all = _db.AttendanceRecords.AsNoTracking();
        var branches = new[] { "Merkez Fabrika", "Montaj Tesisi", "Lojistik & Sevkiyat Merkezi" }
            .Concat(await all.Select(x => x.Branch).Distinct().ToListAsync(cancellationToken)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        var query = all;

        // Operatör yalnızca kendi giriş-çıkış kayıtlarını görür.
        if (IsWorker)
        {
            var own = CurrentEmployeeCode();
            var ownNorm = Normalize(own);
            query = query.Where(x => own != null && ListFilter.Normalize(x.Code) == ownNorm);
        }
        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.ShiftName, x => x.Branch);
        query = query.WhereEquals(branch, x => x.Branch);
        query = query.WhereEquals(status, x => x.Status);

        var (items, pager) = await query.OrderByDescending(x => x.WorkDate).ThenByDescending(x => x.Id).ToPageAsync(page, cancellationToken);
        return View(new AttendanceViewModel(items, pager, search ?? string.Empty,
            string.IsNullOrWhiteSpace(status) ? "Tümü" : status.Trim(),
            string.IsNullOrWhiteSpace(branch) ? "Tümü" : branch.Trim(),
            branches));
    }

    public async Task<IActionResult> LateArrivals(string? search, string? status, string? branch, CancellationToken cancellationToken, int page = 1)
    {
        var deviations = new[] { "ge\u00e7 kalma", "erken \u00e7\u0131k\u0131\u015f", "bekleniyor" };
        var all = _db.AttendanceRecords.AsNoTracking().Where(x => deviations.Contains(ListFilter.Normalize(x.Status)));
        var branches = new[] { "Merkez Fabrika", "Montaj Tesisi" }
            .Concat(await all.Select(x => x.Branch).Distinct().ToListAsync(cancellationToken)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        var query = all;

        // Operatör yalnızca kendi giriş-çıkış kayıtlarını görür.
        if (IsWorker)
        {
            var own = CurrentEmployeeCode();
            var ownNorm = Normalize(own);
            query = query.Where(x => own != null && ListFilter.Normalize(x.Code) == ownNorm);
        }
        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.Branch);
        query = query.WhereEquals(branch, x => x.Branch);
        query = query.WhereEquals(status, x => x.Status);

        var (items, pager) = await query.OrderByDescending(x => x.WorkDate).ThenByDescending(x => x.Id).ToPageAsync(page, cancellationToken);
        return View(new AttendanceViewModel(items, pager, search ?? string.Empty,
            string.IsNullOrWhiteSpace(status) ? "Tümü" : status.Trim(),
            string.IsNullOrWhiteSpace(branch) ? "Tümü" : branch.Trim(),
            branches));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.AdminOrEngineer)] // PDKS kaydını vardiya sorumlusu girer; operatör kendi kaydını uyduramaz
    public async Task<IActionResult> AddAttendance(string? code, string? branch, DateOnly? workDate, string? checkIn, string? checkOut, string? status,
        CancellationToken cancellationToken)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        var employee = await _db.EmployeeRecords.FirstOrDefaultAsync(e => e.Code.ToUpper() == cleanCode, cancellationToken);
        if (employee is null)
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' sicilli personel bulunamadı. PDKS kaydı yalnızca kayıtlı personel için girilebilir.";
            return RedirectToAction(nameof(Attendance));
        }

        if (!TryParseTime(checkIn, out var inTime) || !TryParseTime(checkOut, out var outTime))
        {
            TempData["ErrorMessage"] = "Giriş ve çıkış saati SS:dd biçiminde olmalıdır (örn. 07:55) ya da boş bırakılmalıdır.";
            return RedirectToAction(nameof(Attendance));
        }

        var today = this.Clock().FactoryToday();
        var day = workDate ?? today;
        if (day > today || day < today.AddDays(-31))
        {
            TempData["ErrorMessage"] = "PDKS kaydı bugün ya da son 31 gün için girilebilir; ileri tarihli kayıt açılamaz.";
            return RedirectToAction(nameof(Attendance));
        }

        if (await _db.AttendanceRecords.AnyAsync(a => a.Code == employee.Code && a.WorkDate == day, cancellationToken))
        {
            TempData["ErrorMessage"] = $"{employee.Code} için {day:dd.MM.yyyy} tarihli giriş-çıkış kaydı zaten var.";
            return RedirectToAction(nameof(Attendance));
        }

        var cleanStatus = AttendanceStatuses.Contains(status ?? string.Empty) ? status! : "Zamanında";
        var record = new AttendanceRecord
        {
            // Ad, formdan değil personel kartından alınır: sicil ile isim uyuşmazlığı oluşamaz.
            EmployeeName = employee.FullName,
            Code = employee.Code,
            Branch = string.IsNullOrWhiteSpace(branch) ? employee.Branch : branch.Trim(),
            ShiftName = string.IsNullOrWhiteSpace(employee.ShiftName) ? "1. Vardiya (08:00-16:00)" : employee.ShiftName,
            WorkDate = day,
            CheckIn = inTime,
            CheckOut = outTime,
            Status = cleanStatus
        };

        _db.AttendanceRecords.Add(record);
        LogAudit("Giriş-Çıkış", "PDKS Kaydı Eklendi", $"{record.Code} - {record.EmployeeName} | {record.WorkDate:dd.MM.yyyy} {record.CheckIn?.ToString("HH:mm") ?? "-"} - {record.CheckOut?.ToString("HH:mm") ?? "-"} | {record.Status}");
        await _db.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = $"{record.EmployeeName} için giriş-çıkış kaydı eklendi.";
        return RedirectToAction(nameof(Attendance));
    }

    private static readonly string[] AttendanceStatuses = { "Zamanında", "Geç Kalma", "Erken Çıkış", "Bekleniyor" };

    /// <summary>Boş veya "-" → null (henüz okutulmadı); "SS:dd" → saat. Başka her şey geçersiz.</summary>
    private static bool TryParseTime(string? value, out TimeOnly? time)
    {
        time = null;
        var v = (value ?? string.Empty).Trim();
        if (v.Length == 0 || v == "-")
            return true;
        if (!TimeOnly.TryParseExact(v, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            return false;
        time = parsed;
        return true;
    }
}
