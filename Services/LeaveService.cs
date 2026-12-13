using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// İzin talebi açma ve onaylama kuralları: tarih doğrulama, çakışma kontrolü, dört göz ilkesi.
/// Kimin adına talep açılacağına (operatör yalnızca kendisi) controller karar verir.
/// </summary>
public sealed class LeaveService(AppDbContext db, AuditTrail audit)
{
    private const string AuditModule = "İzin Yönetimi";

    /// <summary>
    /// İzin listesi. Operatör (<paramref name="ownOnly"/>) yalnızca KENDİ taleplerini görür: izin nedenleri
    /// ("Doktor raporu" gibi) sağlık bilgisi içerebilir ve KVKK kapsamında başka çalışanlarla paylaşılmamalıdır.
    /// </summary>
    public async Task<LeaveRequestsViewModel> ListAsync(string? search, string? status, string? leaveType, int page,
        bool ownOnly, string? employeeCode, CancellationToken cancellationToken)
    {
        var all = db.LeaveRequestRecords.AsNoTracking();
        var types = new[] { "Yıllık İzin", "Mazeret İzni", "Rapor / Sağlık", "Ücretsiz İzin" }
            .Concat(await all.Select(x => x.LeaveType).Distinct().ToListAsync(cancellationToken))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        var query = all;
        string? ownCode = null;
        if (ownOnly)
        {
            var ownNorm = ListFilter.Normalize(employeeCode);
            query = query.Where(x => employeeCode != null && ListFilter.Normalize(x.Code) == ownNorm);
            ownCode = employeeCode;
        }

        query = query.Search(search, x => x.Code, x => x.EmployeeName, x => x.LeaveType, x => x.Reason)
            .WhereEquals(leaveType, x => x.LeaveType)
            .WhereEquals(status, x => x.Status);

        var (items, pager) = await query.OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id).ToPageAsync(page, cancellationToken);
        return new LeaveRequestsViewModel(items, pager, search ?? string.Empty,
            ListFilter.Selected(status), ListFilter.Selected(leaveType), types, ownCode);
    }

    public async Task<OperationResult> CreateAsync(string? code, string? employeeName, string? leaveType, string? startDate, string? endDate,
        string? reason, AuditActor actor, CancellationToken cancellationToken = default)
    {
        var cleanCode = InputRules.Code(code);
        var cleanEmp = InputRules.Text(employeeName);
        var cleanType = InputRules.TextOr(leaveType, "Yıllık İzin");
        var cleanReason = InputRules.Text(reason);

        if (InputRules.First(InputRules.CodeRule(cleanCode, "Sicil numarası", min: 3),
                InputRules.NameRule(cleanEmp, "Personel adı soyadı")) is { } error)
            return Fail(error);

        // Tarihler formdaki tarih seçiciden yyyy-MM-dd gelir; eski "gg.aa.yyyy" yazımı da kabul edilir.
        if (!TryParseDate(startDate, out var start) || !TryParseDate(endDate, out var end))
            return Fail("Başlangıç ve bitiş tarihi geçerli olmalıdır.");

        if (end < start)
            return Fail("İzin bitiş tarihi başlangıç tarihinden önce olamaz.");

        // Gün sayısı tarihlerden hesaplanır (iki uç dahil); ayrıca girilen değerle tutarsızlık oluşamaz.
        var days = end.DayNumber - start.DayNumber + 1;
        if (days > 60)
            return Fail("Tek talepte en fazla 60 günlük izin istenebilir.");

        // Aynı kişinin reddedilmemiş başka bir izniyle tarih çakışıyorsa talep açılmaz
        // (iki aralık çakışır: biri bitmeden diğeri başlamışsa).
        var overlapping = await db.LeaveRequestRecords
            .Where(l => l.Code.ToUpper() == cleanCode.ToUpper() && l.Status != LeaveStatus.Rejected
                     && l.StartDate <= end && l.EndDate >= start)
            .Select(l => new { l.StartDate, l.EndDate, l.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (overlapping is not null)
            return Fail($"Bu tarihlerle çakışan bir izin talebi zaten var: {overlapping.StartDate:dd.MM.yyyy} - {overlapping.EndDate:dd.MM.yyyy} ({overlapping.Status}).");

        db.LeaveRequestRecords.Add(new LeaveRequestRecord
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
        audit.Add(actor, AuditModule, "Yeni İzin Talebi", $"{cleanCode} - {cleanEmp} ({cleanType}, {start:dd.MM.yyyy} - {end:dd.MM.yyyy}, {days} gün)");
        await db.SaveChangesAsync(cancellationToken);
        return Ok($"{cleanEmp} için {days} günlük izin talebi oluşturuldu.");
    }

    /// <summary>Onay / ret. <c>approverCode</c>: onaylayanın personel sicili; hesabı karta bağlı değilse null.</summary>
    public async Task<OperationResult> SetStatusAsync(int id, string? status, string? approverCode, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        // Yalnızca "Onaylandı" ya da "Reddedildi"; eskiden formdan gelen her metin durum olarak kaydediliyordu.
        if (status != LeaveStatus.Approved && status != LeaveStatus.Rejected)
            return Fail("Geçersiz izin durumu.");

        var item = await db.LeaveRequestRecords.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null)
            return Fail("İzin talebi bulunamadı.");

        if (!LeaveStatus.IsPending(item.Status))
            return Fail($"{item.EmployeeName} talebi zaten '{item.Status}' durumunda.");

        // Dört göz ilkesi: kimse kendi izin talebini onaylayamaz / reddedemez.
        if (approverCode is null)
            return Fail("Onay için hesabınızın bir personel kartına bağlı olması gerekir (dört göz ilkesi kimin onayladığını bilmelidir).");
        if (string.Equals(item.Code, approverCode, StringComparison.OrdinalIgnoreCase))
            return Fail("Kendi izin talebinizi onaylayamazsınız; başka bir yetkili onaylamalıdır.");

        item.Status = status;
        audit.Add(actor, AuditModule, status == LeaveStatus.Approved ? "İzin Onaylandı" : "İzin Reddedildi",
            $"{item.Code} - {item.EmployeeName} ({item.LeaveType}, {item.Days} gün, {item.StartDate:dd.MM.yyyy} - {item.EndDate:dd.MM.yyyy})");
        await db.SaveChangesAsync(cancellationToken);
        return Ok($"{item.EmployeeName} izin talebi: {status}.");
    }

    private static OperationResult Ok(string message) => new(true, message);
    private static OperationResult Fail(string message) => new(false, message);

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        var formats = new[] { "yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy" };
        return DateOnly.TryParseExact((value ?? string.Empty).Trim(), formats, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out date);
    }
}
