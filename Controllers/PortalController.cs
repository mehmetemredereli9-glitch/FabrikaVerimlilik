using System.Security.Cryptography;
using System.Text;
using FabrikaVerimlilik.Models;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

public class PortalController : Controller
{
        private static readonly ConcurrentDictionary<string, DateTime> __fvCloseShiftLocks = new ConcurrentDictionary<string, DateTime>();
            private readonly AppDbContext _db;

    public PortalController(AppDbContext db)
    {
        _db = db;
        EnsureSeeded();
    }

    private void EnsureSeeded()
    {
        if (!_db.AttendanceRecords.Any())
        {
            _db.AttendanceRecords.AddRange(
                new AttendanceRecord { EmployeeName = "Selin Doğan", Code = "OP-101", Branch = "Merkez Fabrika", ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = "07:54", CheckOut = "16:05", Status = "Zamanında" },
                new AttendanceRecord { EmployeeName = "Onur Kılıç", Code = "OP-104", Branch = "Merkez Fabrika", ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = "08:14", CheckOut = "-", Status = "Geç Kalma" },
                new AttendanceRecord { EmployeeName = "Zeynep Koç", Code = "MH-202", Branch = "Montaj Tesisi", ShiftName = "1. Vardiya (08:00-16:00)", CheckIn = "07:58", CheckOut = "15:20", Status = "Erken Çıkış" },
                new AttendanceRecord { EmployeeName = "Burak Şahin", Code = "OP-109", Branch = "Merkez Fabrika", ShiftName = "2. Vardiya (16:00-00:00)", CheckIn = "15:55", CheckOut = "00:02", Status = "Zamanında" }
            );
        }

        if (!_db.BranchLocations.Any())
        {
            _db.BranchLocations.AddRange(
                new BranchLocation { Code = "SUB-01", Name = "Merkez Fabrika", City = "Adana", Manager = "Selin Doğan", LineCount = 4, IsActive = true },
                new BranchLocation { Code = "SUB-02", Name = "Montaj Tesisi", City = "Adana", Manager = "Zeynep Koç", LineCount = 3, IsActive = true },
                new BranchLocation { Code = "SUB-03", Name = "Lojistik & Sevkiyat Merkezi", City = "Mersin", Manager = "Burak Şahin", LineCount = 2, IsActive = true }
            );
        }

        if (!_db.ProductionLines.Select(p => new FabrikaVerimlilik.Models.Entities.LineStation { Id = p.Id, Code = p.Code, LineName = p.Code, CapacityPerHour = p.TargetUnitsPerHour, IsActive = p.IsActive }).ToList().Any())
        {
            _db.ProductionLines.Select(p => new FabrikaVerimlilik.Models.Entities.LineStation { Id = p.Id, Code = p.Code, LineName = p.Code, CapacityPerHour = p.TargetUnitsPerHour, IsActive = p.IsActive }).ToList().AddRange(
                new FabrikaVerimlilik.Models.Entities.LineStation { Id = 0, Code = "HAT-01", LineName = "HAT-01", CapacityPerHour = 120, IsActive = true },
                new FabrikaVerimlilik.Models.Entities.LineStation { Id = 0, Code = "HAT-01", LineName = "HAT-01", CapacityPerHour = 120, IsActive = true },
                new FabrikaVerimlilik.Models.Entities.LineStation { Id = 0, Code = "HAT-01", LineName = "HAT-01", CapacityPerHour = 120, IsActive = true }
            );
        }

        if (!_db.EmployeeRecords.Any())
        {
            _db.EmployeeRecords.AddRange(
                new EmployeeRecord { Code = "OP-101", FullName = "Mehmet Kaya", Role = "Operatör", TeamName = "A Ekibi", Branch = "Merkez Fabrika", ShiftName = "1. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "MH-202", FullName = "Zeynep Koç", Role = "Vardiya Mühendisi", TeamName = "A Ekibi", Branch = "Montaj Tesisi", ShiftName = "1. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "OP-104", FullName = "Onur Kılıç", Role = "Operatör", TeamName = "B Ekibi", Branch = "Merkez Fabrika", ShiftName = "2. Vardiya", IsActive = true },
                new EmployeeRecord { Code = "SF-301", FullName = "Selin Doğan", Role = "Üretim Şefi", TeamName = "Vardiya Liderleri", Branch = "Merkez Fabrika", ShiftName = "Genel", IsActive = true }
            );
        }

        if (!_db.ShiftTeams.Any())
        {
            _db.ShiftTeams.AddRange(
                new ShiftTeam { Code = "EKP-A", Name = "A Ekibi (Gündüz Montaj)", Leader = "Zeynep Koç", LineAssigned = "HAT-01", MemberCount = 14, IsActive = true },
                new ShiftTeam { Code = "EKP-B", Name = "B Ekibi (Akşam Kaynak)", Leader = "Onur Kılıç", LineAssigned = "HAT-02", MemberCount = 12, IsActive = true },
                new ShiftTeam { Code = "EKP-L", Name = "Vardiya Liderleri & Bakım", Leader = "Selin Doğan", LineAssigned = "Tüm Hatlar", MemberCount = 6, IsActive = true }
            );
        }

        if (!_db.WorkSchedulePlans.Any())
        {
            _db.WorkSchedulePlans.AddRange(
                new WorkSchedulePlan { Code = "V-01", Name = "1. Vardiya (Gündüz)", StartTime = "08:00", EndTime = "16:00", BreakMinutes = 45, OvertimeMultiplier = 1.5m, IsActive = true },
                new WorkSchedulePlan { Code = "V-02", Name = "2. Vardiya (Akşam)", StartTime = "16:00", EndTime = "00:00", BreakMinutes = 45, OvertimeMultiplier = 1.5m, IsActive = true },
                new WorkSchedulePlan { Code = "V-03", Name = "3. Vardiya (Gece)", StartTime = "00:00", EndTime = "08:00", BreakMinutes = 30, OvertimeMultiplier = 1.75m, IsActive = true }
            );
        }

        if (!_db.OvertimePolicies.Any())
        {
            _db.OvertimePolicies.AddRange(
                new OvertimePolicy { Code = "KRL-01", Title = "Hafta İçi Fazla Mesai", Multiplier = "1.50x", MaxDailyHours = 3, BreakPolicy = "Her 4 saatte 15 dk mola", IsActive = true },
                new OvertimePolicy { Code = "KRL-02", Title = "Gece Vardiyası Ek Primi", Multiplier = "1.75x", MaxDailyHours = 2, BreakPolicy = "30 dk yemek + 15 dk çay molası", IsActive = true },
                new OvertimePolicy { Code = "KRL-03", Title = "Resmi Tatil / Pazar Mesaisi", Multiplier = "2.00x", MaxDailyHours = 8, BreakPolicy = "45 dk yemek + 2x15 dk mola", IsActive = true }
            );
        }

        if (!_db.PayrollSummaries.Any())
        {
            _db.PayrollSummaries.AddRange(
                new PayrollSummary { Code = "OP-101", EmployeeName = "Mehmet Kaya", TeamName = "A Ekibi", WorkedDays = 22, RegularHours = 176m, OvertimeHours = 12m, BaseSalary = 42000m, BonusAmount = 4500m, Status = "Onaylandı" },
                new PayrollSummary { Code = "MH-202", EmployeeName = "Zeynep Koç", TeamName = "A Ekibi", WorkedDays = 22, RegularHours = 176m, OvertimeHours = 8m, BaseSalary = 54000m, BonusAmount = 5000m, Status = "Onaylandı" },
                new PayrollSummary { Code = "OP-104", EmployeeName = "Onur Kılıç", TeamName = "B Ekibi", WorkedDays = 21, RegularHours = 168m, OvertimeHours = 6m, BaseSalary = 39500m, BonusAmount = 2000m, Status = "Bekliyor" },
                new PayrollSummary { Code = "SF-301", EmployeeName = "Selin Doğan", TeamName = "Vardiya Liderleri", WorkedDays = 22, RegularHours = 176m, OvertimeHours = 14m, BaseSalary = 58000m, BonusAmount = 6000m, Status = "Bekliyor" }
            );
        }

        if (!_db.LeaveRequestRecords.Any())
        {
            _db.LeaveRequestRecords.AddRange(
                new LeaveRequestRecord { Code = "OP-104", EmployeeName = "Onur Kılıç", LeaveType = "Yıllık İzin", StartDate = "02.12.2026", EndDate = "04.12.2026", Days = 3, Reason = "Şehir dışı planlı izin", Status = "Bekliyor" },
                new LeaveRequestRecord { Code = "OP-101", EmployeeName = "Mehmet Kaya", LeaveType = "Mazeret İzni", StartDate = "20.11.2026", EndDate = "20.11.2026", Days = 1, Reason = "Resmi işlem", Status = "Onaylandı" },
                new LeaveRequestRecord { Code = "MH-202", EmployeeName = "Zeynep Koç", LeaveType = "Rapor / Sağlık", StartDate = "15.11.2026", EndDate = "16.11.2026", Days = 2, Reason = "Doktor raporu", Status = "Onaylandı" }
            );
        }

        if (!_db.OperationTaskRecords.Any())
        {
            _db.OperationTaskRecords.AddRange(
                new OperationTaskRecord { Code = "GRV-01", Category = "Görev", Title = "2. vardiyada rulman sıcaklığını 65 C altında izle", LineCode = "HAT-01", ImpactMinutesOrQty = 15, Owner = "Selin Doğan", Status = "Açık" },
                new OperationTaskRecord { Code = "GRV-02", Category = "Görev", Title = "Sensör kalibrasyon kontrolü yap", LineCode = "HAT-02", ImpactMinutesOrQty = 20, Owner = "Zeynep Koç", Status = "Kapandı" },
                new OperationTaskRecord { Code = "DUR-01", Category = "Duruş", Title = "Rulman sıkışması ve hat duruşu", LineCode = "HAT-01", ImpactMinutesOrQty = 30, Owner = "Mehmet Kaya", Status = "Kapandı" },
                new OperationTaskRecord { Code = "FIR-02", Category = "Fire", Title = "Ölçü sapması nedeniyle hurda adet", LineCode = "HAT-01", ImpactMinutesOrQty = 12, Owner = "Zeynep Koç", Status = "İnceleniyor" }
            );
        }

        if (!_db.MasterDataCodes.Any())
        {
            _db.MasterDataCodes.AddRange(
                new MasterDataCode { Code = "HAT-01", Type = "Üretim Hattı", Description = "Montaj Hattı 1 (Standart Gövde)", IsActive = true },
                new MasterDataCode { Code = "URN-101", Type = "Ürün Kodu", Description = "Standart Gövde A1", IsActive = true },
                new MasterDataCode { Code = "DUR-01", Type = "Duruş Nedeni", Description = "Mekanik / Rulman Arızası", IsActive = true },
                new MasterDataCode { Code = "FIR-01", Type = "Fire Nedeni", Description = "Ölçü / Tolerans Sapması", IsActive = true }
            );
        }

        if (!_db.SupportTicketRecords.Any())
        {
            _db.SupportTicketRecords.AddRange(
                new SupportTicketRecord { TicketNo = "SUP-101", Subject = "Vardiya kapanışında fire adedi doğrulaması", Module = "Vardiya Yönetimi", Requester = "Mehmet Kaya", Priority = "Orta", Status = "Yanıtlandı" },
                new SupportTicketRecord { TicketNo = "SUP-102", Subject = "CSV raporunda tarih formatı kontrolü", Module = "Raporlar", Requester = "Zeynep Koç", Priority = "Düşük", Status = "Açık" }
            );
        }

        _db.SaveChanges();
    }

    private bool IsLineLocked(string? lineCode)
    {
        if (string.IsNullOrWhiteSpace(lineCode)) return false;
        var ln = Normalize(lineCode);
        return _db.ShiftClosures.ToList().Any(x => x.IsLocked && Normalize(x.LineCode) == ln);
    }
    private void LogAudit(string module, string action, string detail)
    {
        var user = User?.Identity?.Name ?? "Sistem";
        var sicil = User?.FindFirst("Sicil")?.Value ?? "-";
        var role = User?.FindFirst("RoleTitle")?.Value ?? "Y\u00f6netici";
        _db.AuditLogs.Add(new AuditLogRecord
        {
            CreatedAt = DateTime.Now,
            UserName = $"{user} ({sicil})",
            Role = role,
            Module = module,
            Action = action,
            Detail = detail
        });
    }
    private static readonly System.Globalization.CultureInfo TrCulture = new("tr-TR");
    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLower(TrCulture);
    private static bool IsAll(string? value)
    {
        var n = Normalize(value);
        return string.IsNullOrEmpty(n) || n == "t\u00fcm\u00fc" || n == "tumu";
    }

    public IActionResult Attendance(string? search, string? status, string? branch)
    {
        var all = _db.AttendanceRecords.ToList();
        var branches = new[] { "Merkez Fabrika", "Montaj Tesisi", "Lojistik & Sevkiyat Merkezi" }
            .Concat(all.Select(x => x.Branch)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<AttendanceRecord> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Code).Contains(q) || Normalize(x.ShiftName).Contains(q) || Normalize(x.Branch).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(branch) && !IsAll(branch))
        {
            var br = Normalize(branch);
            query = query.Where(x => Normalize(x.Branch) == br);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Branch = string.IsNullOrWhiteSpace(branch) ? "T\u00fcm\u00fc" : branch.Trim();
        ViewBag.Branches = branches;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }

    public IActionResult LateArrivals(string? search, string? status, string? branch)
    {
        var all = _db.AttendanceRecords.ToList()
            .Where(x => Normalize(x.Status) == "ge\u00e7 kalma" || Normalize(x.Status) == "erken \u00e7\u0131k\u0131\u015f" || Normalize(x.Status) == "bekleniyor")
            .ToList();
        var branches = new[] { "Merkez Fabrika", "Montaj Tesisi" }
            .Concat(all.Select(x => x.Branch)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<AttendanceRecord> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Code).Contains(q) || Normalize(x.Branch).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(branch) && !IsAll(branch))
        {
            var br = Normalize(branch);
            query = query.Where(x => Normalize(x.Branch) == br);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Branch = string.IsNullOrWhiteSpace(branch) ? "T\u00fcm\u00fc" : branch.Trim();
        ViewBag.Branches = branches;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddAttendance(string employeeName, string code, string branch, string? checkIn, string? checkOut, string status)
    {
        if (!string.IsNullOrWhiteSpace(employeeName) && !string.IsNullOrWhiteSpace(code))
        {
            _db.AttendanceRecords.Add(new AttendanceRecord
            {
                EmployeeName = employeeName.Trim(),
                Code = code.Trim().ToUpper(TrCulture),
                Branch = string.IsNullOrWhiteSpace(branch) ? "Merkez Fabrika" : branch.Trim(),
                ShiftName = "1. Vardiya (08:00-16:00)",
                CheckIn = string.IsNullOrWhiteSpace(checkIn) ? "-" : checkIn.Trim(),
                CheckOut = string.IsNullOrWhiteSpace(checkOut) ? "-" : checkOut.Trim(),
                Status = string.IsNullOrWhiteSpace(status) ? "Zaman\u0131nda" : status.Trim()
            });
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Attendance));
    }

    public IActionResult Locations(string? search, string? status, string? city) => Branches(search, status, city);

    public IActionResult Branches(string? search, string? status, string? city)
    {
        var all = _db.BranchLocations.ToList();
        var cities = new[] { "Adana", "Mersin", "Gaziantep", "\u0130stanbul", "Kocaeli" }
            .Concat(all.Select(x => x.City)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<BranchLocation> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Name).Contains(q) || Normalize(x.City).Contains(q) || Normalize(x.Manager).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(city) && !IsAll(city))
        {
            var ct = Normalize(city);
            query = query.Where(x => Normalize(x.City) == ct);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.City = string.IsNullOrWhiteSpace(city) ? "T\u00fcm\u00fc" : city.Trim();
        ViewBag.Cities = cities;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddBranch(string code, string name, string city, string manager, int lineCount)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanName = (name ?? string.Empty).Trim();

        if (cleanCode.Length < 2 || cleanCode.Length > 24 || cleanName.Length < 3)
        {
            TempData["ErrorMessage"] = "Tesis kodu en az 2, tesis adı en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(Branches));
        }

        if (lineCount <= 0 || lineCount > 24)
        {
            TempData["ErrorMessage"] = "Hat sayısı 1 ile 24 arasında olmalıdır.";
            return RedirectToAction(nameof(Branches));
        }

        _db.BranchLocations.Add(new BranchLocation
        {
            Code = cleanCode,
            Name = cleanName,
            City = string.IsNullOrWhiteSpace(city) ? "Adana" : city.Trim(),
            Manager = string.IsNullOrWhiteSpace(manager) ? "Fabrika Müdürü" : manager.Trim(),
            LineCount = lineCount,
            IsActive = true
        });
        LogAudit("Şube & Tesisler", "Yeni Tesis Eklendi", $"{cleanCode} - {cleanName} ({lineCount} hat)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} - {cleanName} tesisi eklendi.";
        return RedirectToAction(nameof(Branches));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Yonetici")]
    public IActionResult ToggleBranch(int id)
    {
        var item = _db.BranchLocations.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.IsActive = !item.IsActive; _db.SaveChanges(); }
        return RedirectToAction(nameof(Branches));
    }

    public IActionResult Stations(string? search, string? status, string? department)
    {
        var all = _db.ProductionLines.Select(p => new FabrikaVerimlilik.Models.Entities.LineStation { Id = p.Id, Code = p.Code, LineName = p.Code, CapacityPerHour = p.TargetUnitsPerHour, IsActive = p.IsActive }).ToList();
        var departments = new[] { "Montaj B\u00f6l\u00fcm\u00fc", "Kaynak & G\u00f6vde", "Kalite & Paketleme", "Boyahane B\u00f6l\u00fcm\u00fc", "Tala\u015fl\u0131 \u0130malat" }
            .Concat(all.Select(x => "Montaj")).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<LineStation> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.BranchName).Contains(q) || Normalize("Montaj").Contains(q) || Normalize(x.LineName).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(department) && !IsAll(department))
        {
            var dp = Normalize(department);
            query = query.Where(x => Normalize("Montaj") == dp);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.
        ViewBag.Departments = departments;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddStation(string code, string branchName, string department, string lineName, int capacityPerHour)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanLine = (lineName ?? string.Empty).Trim().ToUpper(TrCulture);

        if (cleanCode.Length < 2 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "İstasyon/hat kodu 2 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction("Stations");
        }

        if (string.IsNullOrWhiteSpace(cleanLine))
        {
            TempData["ErrorMessage"] = "Hat adı boş bırakılamaz.";
            return RedirectToAction("Stations");
        }

        if (capacityPerHour <= 0 || capacityPerHour > 100000)
        {
            TempData["ErrorMessage"] = "Saatlik kapasite 1 ile 100.000 adet/saat arasında olmalıdır.";
            return RedirectToAction("Stations");
        }

        var entity = new FabrikaVerimlilik.Models.Entities.ProductionLine();
        foreach (var prop in entity.GetType().GetProperties())
        {
            if (!prop.CanWrite) continue;
            var n = prop.Name.ToLowerInvariant();
            if (n == "code") prop.SetValue(entity, cleanCode);
            else if (n == "name" || n == "linename" || n == "title") prop.SetValue(entity, cleanLine);
            else if (n == "branchname" || n == "branch") prop.SetValue(entity, string.IsNullOrWhiteSpace(branchName) ? "Merkez Fabrika" : branchName.Trim());
            else if (n == "department" || n == "dept") prop.SetValue(entity, string.IsNullOrWhiteSpace(department) ? "Montaj" : department.Trim());
            else if (n == "capacityperhour" || n == "hourlycapacity" || n == "capacity")
            {
                if (prop.PropertyType == typeof(int)) prop.SetValue(entity, capacityPerHour);
                else if (prop.PropertyType == typeof(double)) prop.SetValue(entity, (double)capacityPerHour);
                else if (prop.PropertyType == typeof(decimal)) prop.SetValue(entity, (decimal)capacityPerHour);
            }
            else if (n == "isactive" && prop.PropertyType == typeof(bool)) prop.SetValue(entity, true);
        }

        _db.Add(entity);
        LogAudit("Bölümler & Hatlar", "Yeni Hat/İstasyon Eklendi", $"{cleanCode} - {cleanLine} ({capacityPerHour} adet/saat)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} kaydı eklendi.";
        return RedirectToAction("Stations");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleStation(int id)
    {
        var item = _db.ProductionLines.Select(p => new FabrikaVerimlilik.Models.Entities.LineStation { Id = p.Id, Code = p.Code, LineName = p.Code, CapacityPerHour = p.TargetUnitsPerHour, IsActive = p.IsActive }).ToList().FirstOrDefault(x => x.Id == id);
        if (item != null) { item.IsActive = !item.IsActive; _db.SaveChanges(); }
        return RedirectToAction(nameof(Stations));
    }

    public IActionResult Personnel(string? search, string? status, string? team, string? role)
    {
        var allEmployees = _db.EmployeeRecords.ToList();
        var teams = new[] { "A Ekibi", "B Ekibi", "C Ekibi", "Vardiya Liderleri", "Bak\u0131m Ekibi" }
            .Concat(allEmployees.Select(x => x.TeamName)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();
        var roles = new[] { "Operat\u00f6r", "Vardiya M\u00fchendisi", "\u00dcretim \u015eefi", "Bak\u0131m Teknisyeni", "Kalite Kontrol Uzman\u0131", "Hat Lideri", "Depo & Lojistik" }
            .Concat(allEmployees.Select(x => x.Role)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<EmployeeRecord> query = allEmployees;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.FullName).Contains(q) || Normalize(x.Code).Contains(q) || Normalize(x.Role).Contains(q) || Normalize(x.TeamName).Contains(q) || Normalize(x.Branch).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(team) && !IsAll(team))
        {
            var tm = Normalize(team);
            query = query.Where(x => Normalize(x.TeamName) == tm);
        }
        if (!string.IsNullOrWhiteSpace(role) && !IsAll(role))
        {
            var rl = Normalize(role);
            query = query.Where(x => Normalize(x.Role) == rl);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Team = string.IsNullOrWhiteSpace(team) ? "T\u00fcm\u00fc" : team.Trim();
        ViewBag.Role = string.IsNullOrWhiteSpace(role) ? "T\u00fcm\u00fc" : role.Trim();
        ViewBag.Teams = teams;
        ViewBag.Roles = roles;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddPersonnel(string code, string fullName, string role, string teamName, string branch)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanName = (fullName ?? string.Empty).Trim();
        var cleanRole = string.IsNullOrWhiteSpace(role) ? "Operatör" : role.Trim();
        var cleanTeam = string.IsNullOrWhiteSpace(teamName) ? "A Ekibi" : teamName.Trim();
        var cleanBranch = string.IsNullOrWhiteSpace(branch) ? "Merkez Fabrika" : branch.Trim();

        if (cleanCode.Length < 2 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "Personel sicil/kod bilgisi 2 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(Personnel));
        }

        if (cleanName.Length < 3 || cleanName.Length > 100)
        {
            TempData["ErrorMessage"] = "Personel ad soyad bilgisi en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(Personnel));
        }

// FV_UNIQUE_CODE_GUARD_START
            var __normCode = (code ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(__normCode) &&
                _db.EmployeeRecords.Any(e => e.Code != null && e.Code.Trim().ToUpper() == __normCode))
            {
                TempData["Error"] = $"'{code?.Trim()}' sicil numarası zaten kayıtlı! Aynı sicille ikinci personel eklenemez.";
                return RedirectToAction(nameof(Personnel));
            }
// FV_UNIQUE_CODE_GUARD_END
        _db.EmployeeRecords.Add(new EmployeeRecord
        {
            Code = cleanCode,
            FullName = cleanName,
            Role = cleanRole,
            TeamName = cleanTeam,
            Branch = cleanBranch,
            IsActive = true
        });
        LogAudit("Personel", "Yeni Personel Eklendi", $"{cleanCode} - {cleanName} ({cleanRole}, {cleanTeam})");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} - {cleanName} personel listesine eklendi.";
        return RedirectToAction(nameof(Personnel));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Yonetici,Muhendis")]
    public IActionResult TogglePersonnel(int id)
    {
        var item = _db.EmployeeRecords.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.IsActive = !item.IsActive; _db.SaveChanges(); }
        return RedirectToAction(nameof(Personnel));
    }

    public IActionResult Teams(string? search, string? line)
    {
        var all = _db.ShiftTeams.ToList();
        var lines = new[] { "HAT-01", "HAT-02", "HAT-03", "T\u00fcm Hatlar" }
            .Concat(all.Select(x => x.LineAssigned)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<ShiftTeam> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x =>
                Normalize(x.Code).Contains(q) ||
                Normalize(x.Name).Contains(q) ||
                Normalize(x.Leader).Contains(q) ||
                Normalize(x.LineAssigned).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            if (ln == "t\u00fcm hatlar")
            {
                query = query.Where(x => Normalize(x.LineAssigned) == "t\u00fcm hatlar");
            }
            else
            {
                query = query.Where(x => Normalize(x.LineAssigned) == ln);
            }
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Line = string.IsNullOrWhiteSpace(line) ? "T\u00fcm\u00fc" : line.Trim();
        ViewBag.Lines = lines;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddTeam(string code, string name, string leader, string lineAssigned, int memberCount)
    {
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name))
        {
            _db.ShiftTeams.Add(new ShiftTeam
            {
                Code = code.Trim().ToUpper(TrCulture),
                Name = name.Trim(),
                Leader = string.IsNullOrWhiteSpace(leader) ? "Mehmet Kaya" : leader.Trim(),
                LineAssigned = string.IsNullOrWhiteSpace(lineAssigned) ? "HAT-01" : lineAssigned.Trim().ToUpper(TrCulture),
                MemberCount = memberCount <= 0 ? 5 : memberCount,
                IsActive = true
            });
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Teams));
    }

    public IActionResult WorkSchedules(string? search, string? status)
    {
        IEnumerable<WorkSchedulePlan> query = _db.WorkSchedulePlans.ToList();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Name).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }
        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddSchedule(string code, string name, string startTime, string endTime, int breakMinutes, decimal overtimeMultiplier)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanName = (name ?? string.Empty).Trim();

        if (cleanCode.Length < 2 || cleanCode.Length > 24 || cleanName.Length < 3)
        {
            TempData["ErrorMessage"] = "Plan kodu en az 2, plan adı en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        if (breakMinutes < 0 || breakMinutes > 120)
        {
            TempData["ErrorMessage"] = "Mola süresi 0 ile 120 dakika arasında olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        if (overtimeMultiplier < 1.0m || overtimeMultiplier > 3.0m)
        {
            TempData["ErrorMessage"] = "Mesai çarpanı 1.0 ile 3.0 arasında olmalıdır.";
            return RedirectToAction(nameof(WorkSchedules));
        }

        _db.WorkSchedulePlans.Add(new WorkSchedulePlan
        {
            Code = cleanCode,
            Name = cleanName,
            StartTime = string.IsNullOrWhiteSpace(startTime) ? "08:00" : startTime.Trim(),
            EndTime = string.IsNullOrWhiteSpace(endTime) ? "16:00" : endTime.Trim(),
            BreakMinutes = breakMinutes,
            OvertimeMultiplier = overtimeMultiplier,
            IsActive = true
        });
        LogAudit("Çalışma Planları", "Yeni Çalışma Planı", $"{cleanCode} - {cleanName} (Mola: {breakMinutes}dk, Çarpan: {overtimeMultiplier})");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} çalışma planı eklendi.";
        return RedirectToAction(nameof(WorkSchedules));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleSchedule(int id)
    {
        var item = _db.WorkSchedulePlans.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.IsActive = !item.IsActive; _db.SaveChanges(); }
        return RedirectToAction(nameof(WorkSchedules));
    }

    public IActionResult OvertimeRules(string? search)
    {
        IEnumerable<OvertimePolicy> query = _db.OvertimePolicies.ToList();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Title).Contains(q) || Normalize(x.Multiplier).Contains(q) || Normalize(x.BreakPolicy).Contains(q));
        }
        ViewBag.Search = search ?? string.Empty;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddOvertimeRule(string code, string title, string multiplier, int maxDailyHours, string breakPolicy)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanTitle = (title ?? string.Empty).Trim();

        if (cleanCode.Length < 2 || cleanCode.Length > 24 || cleanTitle.Length < 3)
        {
            TempData["ErrorMessage"] = "Kural kodu en az 2, kural başlığı en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(OvertimeRules));
        }

        if (maxDailyHours <= 0 || maxDailyHours > 12)
        {
            TempData["ErrorMessage"] = "Günlük azami mesai saati 1 ile 12 saat arasında olmalıdır.";
            return RedirectToAction(nameof(OvertimeRules));
        }

        _db.OvertimePolicies.Add(new OvertimePolicy
        {
            Code = cleanCode,
            Title = cleanTitle,
            Multiplier = string.IsNullOrWhiteSpace(multiplier) ? "1.5x" : multiplier.Trim(),
            MaxDailyHours = maxDailyHours,
            BreakPolicy = string.IsNullOrWhiteSpace(breakPolicy) ? "Her 2 saatte 15 dk mola" : breakPolicy.Trim()
        });
        LogAudit("Mesai Kuralları", "Yeni Mesai Kuralı", $"{cleanCode} - {cleanTitle} (Max: {maxDailyHours}s)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} mesai kuralı eklendi.";
        return RedirectToAction(nameof(OvertimeRules));
    }

    public IActionResult Timesheet(string? search, string? status, string? team)
    {
        var all = _db.PayrollSummaries.ToList();
        var teams = new[] { "A Ekibi", "B Ekibi", "C Ekibi", "Vardiya Liderleri" }
            .Concat(all.Select(x => x.TeamName)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<PayrollSummary> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Code).Contains(q) || Normalize(x.TeamName).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(team) && !IsAll(team))
        {
            var tm = Normalize(team);
            query = query.Where(x => Normalize(x.TeamName) == tm);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Team = string.IsNullOrWhiteSpace(team) ? "T\u00fcm\u00fc" : team.Trim();
        ViewBag.Teams = teams;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    public IActionResult Payroll(string? search, string? status, string? team)
    {
        var all = _db.PayrollSummaries.ToList();
        var teams = new[] { "A Ekibi", "B Ekibi", "C Ekibi", "Vardiya Liderleri" }
            .Concat(all.Select(x => x.TeamName)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<PayrollSummary> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Code).Contains(q) || Normalize(x.TeamName).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(team) && !IsAll(team))
        {
            var tm = Normalize(team);
            query = query.Where(x => Normalize(x.TeamName) == tm);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Team = string.IsNullOrWhiteSpace(team) ? "T\u00fcm\u00fc" : team.Trim();
        ViewBag.Teams = teams;
        return View(query.OrderBy(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Yonetici")]
    public IActionResult ApprovePayroll(int id)
    {
        var item = _db.PayrollSummaries.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.Status = item.Status == "Onayland\u0131" ? "Bekliyor" : "Onayland\u0131"; _db.SaveChanges(); }
        return RedirectToAction(nameof(Payroll));
    }

    public IActionResult Tasks(string? search, string? status, string? line)
    {
        var all = _db.OperationTaskRecords.ToList().Where(x => Normalize(x.Category) == "g\u00f6rev").ToList();
        var lines = new[] { "HAT-01", "HAT-02", "HAT-03" }
            .Concat(all.Select(x => x.LineCode)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<OperationTaskRecord> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Title).Contains(q) || Normalize(x.Owner).Contains(q) || Normalize(x.LineCode).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            query = query.Where(x => Normalize(x.LineCode) == ln);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Line = string.IsNullOrWhiteSpace(line) ? "T\u00fcm\u00fc" : line.Trim();
        ViewBag.Lines = lines;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddTask(string code, string title, string lineCode, int impactMinutesOrQty, string owner)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanLine = string.IsNullOrWhiteSpace(lineCode) ? "HAT-01" : lineCode.Trim().ToUpper(TrCulture);
        var cleanOwner = string.IsNullOrWhiteSpace(owner) ? "Mehmet Kaya" : owner.Trim();
        var validLines = new[] { "HAT-01", "HAT-02", "HAT-03" };

        if (cleanCode.Length < 3 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "Görev kodu 3 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(Tasks));
        }

        if (_db.OperationTaskRecords.Any(x => x.Code != null && x.Code.ToUpper() == cleanCode))
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' kodlu kayıt zaten mevcut.";
            return RedirectToAction(nameof(Tasks));
        }

        if (cleanTitle.Length < 4 || cleanTitle.Length > 250)
        {
            TempData["ErrorMessage"] = "Görev/aksiyon açıklaması en az 4 karakter olmalıdır.";
            return RedirectToAction(nameof(Tasks));
        }

        if (!validLines.Contains(cleanLine))
        {
            TempData["ErrorMessage"] = $"Geçersiz hat kodu '{cleanLine}'. Yalnızca HAT-01, HAT-02 veya HAT-03 seçilebilir.";
            return RedirectToAction(nameof(Tasks));
        }

        if (impactMinutesOrQty <= 0 || impactMinutesOrQty > 50000)
        {
            TempData["ErrorMessage"] = "Etki değeri (dk/adet) 1 ile 50.000 arasında olmalıdır.";
            return RedirectToAction(nameof(Tasks));
        }

        if (cleanOwner.Length < 2 || cleanOwner.Length > 100)
        {
            TempData["ErrorMessage"] = "Sorumlu adı en az 2 karakter olmalıdır.";
            return RedirectToAction(nameof(Tasks));
        }

        _db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = cleanCode,
            Category = "Görev",
            Title = cleanTitle,
            LineCode = cleanLine,
            ImpactMinutesOrQty = impactMinutesOrQty,
            Owner = cleanOwner,
            Status = "Açık"
        });
        LogAudit("Vardiya Görevleri", "Yeni Görev Eklendi", $"{cleanCode} ({cleanLine}) - {cleanTitle}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} görevi eklendi.";
        return RedirectToAction(nameof(Tasks));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleTask(int id)
    {
        var item = _db.OperationTaskRecords.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.Status = item.Status == "Kapand\u0131" ? "A\u00e7\u0131k" : "Kapand\u0131"; _db.SaveChanges(); }
        return RedirectToAction(nameof(Tasks));
    }

    public IActionResult DowntimeAnalysis(string? search, string? status, string? category, string? line)
    {
        var all = _db.OperationTaskRecords.ToList().Where(x => Normalize(x.Category) == "duru\u015f" || Normalize(x.Category) == "fire").ToList();
        var lines = new[] { "HAT-01", "HAT-02", "HAT-03" }
            .Concat(all.Select(x => x.LineCode)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<OperationTaskRecord> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Title).Contains(q) || Normalize(x.LineCode).Contains(q) || Normalize(x.Owner).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(category) && !IsAll(category))
        {
            var ct = Normalize(category);
            query = query.Where(x => Normalize(x.Category) == ct);
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            query = query.Where(x => Normalize(x.LineCode) == ln);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.Category = string.IsNullOrWhiteSpace(category) ? "T\u00fcm\u00fc" : category.Trim();
        ViewBag.Line = string.IsNullOrWhiteSpace(line) ? "T\u00fcm\u00fc" : line.Trim();
        ViewBag.Lines = lines;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddDowntimeRecord(string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanCategory = string.IsNullOrWhiteSpace(category) ? "Duru\u015f" : category.Trim();
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanLine = string.IsNullOrWhiteSpace(lineCode) ? "HAT-01" : lineCode.Trim().ToUpper(TrCulture);
        var cleanOwner = (owner ?? string.Empty).Trim();

        if (cleanCode.Length < 3 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "Kay\u0131t kodu 3 ile 24 karakter aras\u0131nda olmal\u0131d\u0131r (\u00f6rn. DUR-03, FIR-03).";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (_db.OperationTaskRecords.Any(x => x.Code != null && x.Code.ToUpper() == cleanCode))
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' kodlu kay\u0131t zaten mevcut. Benzersiz bir kod girin.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (cleanCategory != "Duru\u015f" && cleanCategory != "Fire")
        {
            TempData["ErrorMessage"] = "Kay\u0131p t\u00fcr\u00fc yaln\u0131zca Duru\u015f veya Fire olabilir.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (cleanTitle.Length < 4 || cleanTitle.Length > 250)
        {
            TempData["ErrorMessage"] = "Kay\u0131p nedeni en az 4 karakterlik a\u00e7\u0131klay\u0131c\u0131 bir ifade olmal\u0131d\u0131r.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        var validLines = new[] { "HAT-01", "HAT-02", "HAT-03" };
        if (!validLines.Contains(cleanLine))
        {
            TempData["ErrorMessage"] = $"Ge\u00e7ersiz hat kodu '{cleanLine}'. Yaln\u0131zca HAT-01, HAT-02 veya HAT-03 se\u00e7ilebilir.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        var isDurus = cleanCategory == "Duru\u015f";
        if (impactMinutesOrQty <= 0)
        {
            TempData["ErrorMessage"] = "Kay\u0131p de\u011feri (dk veya adet) 0'dan b\u00fcy\u00fck olmal\u0131d\u0131r.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (isDurus && impactMinutesOrQty > 480)
        {
            TempData["ErrorMessage"] = "Duru\u015f s\u00fcresi tek vardiya s\u0131n\u0131r\u0131 olan 480 dakikay\u0131 a\u015famaz.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (!isDurus && impactMinutesOrQty > 50000)
        {
            TempData["ErrorMessage"] = "Tek kay\u0131tta fire adedi 50.000 adedi a\u015famaz.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        if (cleanOwner.Length < 2 || cleanOwner.Length > 100)
        {
            TempData["ErrorMessage"] = "Sorumlu ki\u015fi ad\u0131 en az 2 karakter olmal\u0131d\u0131r.";
            return RedirectToAction(nameof(DowntimeAnalysis));
        }

        _db.OperationTaskRecords.Add(new OperationTaskRecord
        {
            Code = cleanCode,
            Category = cleanCategory,
            Title = cleanTitle,
            LineCode = cleanLine,
            ImpactMinutesOrQty = impactMinutesOrQty,
            Owner = cleanOwner,
            Status = "A\u00e7\u0131k"
        });
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} kayd\u0131 ba\u015far\u0131yla eklendi.";
        return RedirectToAction(nameof(DowntimeAnalysis));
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

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x =>
                Normalize(x.Code).Contains(q) ||
                Normalize(x.Code).Contains(q) ||
                Normalize(x.LeaveType).Contains(q) ||
                Normalize(x.Reason).Contains(q));
        }

        if (!string.IsNullOrWhiteSpace(leaveType) && !IsAll(leaveType))
        {
            var lt = Normalize(leaveType);
            query = query.Where(x => Normalize(x.LeaveType) == lt);
        }

        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.LeaveType = string.IsNullOrWhiteSpace(leaveType) ? "T\u00fcm\u00fc" : leaveType.Trim();
        ViewBag.LeaveTypes = types;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult AddLeaveRequest(string code, string employeeName, string leaveType, string startDate, string endDate, int days, string? reason)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanEmp = (employeeName ?? string.Empty).Trim();
        var cleanType = string.IsNullOrWhiteSpace(leaveType) ? "Yıllık İzin" : leaveType.Trim();
        var cleanStart = (startDate ?? string.Empty).Trim();
        var cleanEnd = (endDate ?? string.Empty).Trim();
        var cleanReason = (reason ?? string.Empty).Trim();

        if (cleanCode.Length < 3 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "İzin talep kodu 3 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (cleanEmp.Length < 3 || cleanEmp.Length > 100)
        {
            TempData["ErrorMessage"] = "Personel adı soyadı en az 3 karakter olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (days <= 0 || days > 60)
        {
            TempData["ErrorMessage"] = "İzin gün sayısı 1 ile 60 gün arasında olmalıdır.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        if (DateTime.TryParse(cleanStart, out var dtStart) && DateTime.TryParse(cleanEnd, out var dtEnd) && dtEnd.Date < dtStart.Date)
        {
            TempData["ErrorMessage"] = "İzin bitiş tarihi başlangıç tarihinden önce olamaz.";
            return RedirectToAction(nameof(LeaveRequests));
        }

        _db.LeaveRequestRecords.Add(new LeaveRequestRecord
        {
            Code = cleanCode,
            EmployeeName = cleanEmp,
            LeaveType = cleanType,
            StartDate = string.IsNullOrWhiteSpace(cleanStart) ? DateTime.Today.ToString("yyyy-MM-dd") : cleanStart,
            EndDate = string.IsNullOrWhiteSpace(cleanEnd) ? DateTime.Today.AddDays(Math.Max(0, days - 1)).ToString("yyyy-MM-dd") : cleanEnd,
            Days = days,
            Reason = string.IsNullOrWhiteSpace(cleanReason) ? "Operasyonel izin talebi" : cleanReason,
            Status = "Beklemede"
        });
        LogAudit("İzin Yönetimi", "Yeni İzin Talebi", $"{cleanCode} - {cleanEmp} ({cleanType}, {days} gün)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} izin talebi oluşturuldu.";
        return RedirectToAction(nameof(LeaveRequests));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Yonetici,Muhendis")]
    public IActionResult SetLeaveStatus(int id, string status)
    {
        var item = _db.LeaveRequestRecords.FirstOrDefault(x => x.Id == id);
        if (item != null) { item.Status = status; _db.SaveChanges(); }
        return RedirectToAction(nameof(LeaveRequests));
    }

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

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x =>
                Normalize(x.Code).Contains(q) ||
                Normalize(x.Code).Contains(q) ||
                Normalize(x.LeaveType).Contains(q));
        }

        if (!string.IsNullOrWhiteSpace(leaveType) && !IsAll(leaveType))
        {
            var lt = Normalize(leaveType);
            query = query.Where(x => Normalize(x.LeaveType) == lt);
        }

        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "T\u00fcm\u00fc" : status.Trim();
        ViewBag.LeaveType = string.IsNullOrWhiteSpace(leaveType) ? "T\u00fcm\u00fc" : leaveType.Trim();
        ViewBag.LeaveTypes = types;
        return View(query.OrderByDescending(x => x.Id).ToList());
    }
    public IActionResult MasterCodes(string? search, string? status)
    {
        var list = _db.MasterDataCodes.ToList().AsEnumerable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            list = list.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Type).Contains(q) || Normalize(x.Description).Contains(q));
        }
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
    public IActionResult AddMasterCode(string code, string type, string description)
    {
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(description))
        {
            _db.MasterDataCodes.Add(new MasterDataCode
            {
                Code = code.Trim().ToUpperInvariant(),
                Type = string.IsNullOrWhiteSpace(type) ? "Üretim Hattı" : type.Trim(),
                Description = description.Trim(),
                IsActive = true
            });
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(MasterCodes));
    }

    public IActionResult Settings() => View();
    public IActionResult UserGuide() => View();

    public IActionResult Support(string? search, string? status)
    {
        var list = _db.SupportTicketRecords.ToList().AsEnumerable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            list = list.Where(x => Normalize(x.TicketNo).Contains(q) || Normalize(x.Subject).Contains(q) || Normalize(x.Module).Contains(q) || Normalize(x.Requester).Contains(q));
        }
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
            var nextNum = (_db.SupportTicketRecords.Count() + 101);
            _db.SupportTicketRecords.Add(new SupportTicketRecord
            {
                TicketNo = $"SUP-{nextNum}",
                Subject = subject.Trim(),
                Module = string.IsNullOrWhiteSpace(module) ? "Genel" : module.Trim(),
                Requester = string.IsNullOrWhiteSpace(requester) ? "Saha Kullanıcısı" : requester.Trim(),
                Priority = string.IsNullOrWhiteSpace(priority) ? "Orta" : priority.Trim(),
                Status = "Açık"
            });
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Support));
    }
    // FABRIKA_AUDIT_LOGS_ACTION_START
    public IActionResult AuditLogs(string? moduleName, string? actor, string? search, DateTime? fromDate, DateTime? toDate)
    {
        var query = _db.AuditLogs.AsQueryable();

        if (!string.IsNullOrWhiteSpace(moduleName) && moduleName != "ALL")
        {
            query = query.Where(x => (x.Module ?? string.Empty) == moduleName);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            var act = actor.Trim();
            query = query.Where(x => (string.Empty ?? string.Empty ?? string.Empty).Contains(act));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            query = query.Where(x =>
                (x.Action ?? string.Empty).Contains(q) ||
                (x.Detail ?? string.Empty).Contains(q) ||
                (x.Module ?? string.Empty).Contains(q));
        }

        if (fromDate.HasValue)
        {
            var start = fromDate.Value.Date;
            query = query.Where(x => (((DateTime?)x.CreatedAt) ?? DateTime.MinValue) >= start);
        }

        if (toDate.HasValue)
        {
            var end = toDate.Value.Date.AddDays(1);
            query = query.Where(x => (((DateTime?)x.CreatedAt) ?? DateTime.MaxValue) < end);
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

        return View(rows);
    }
    // FABRIKA_AUDIT_LOGS_ACTION_END

    [Authorize(Roles = "Yonetici,Muhendis")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult EditTask(int id, string code, string category, string title, string lineCode, int impactMinutesOrQty, string owner, string status, string returnAction)
    {
        var targetAction = string.IsNullOrWhiteSpace(returnAction) ? "DowntimeAnalysis" : returnAction.Trim();
        var item = _db.OperationTaskRecords.FirstOrDefault(x => x.Id == id);
        if (item == null)
        {
            TempData["ErrorMessage"] = "Düzenlenecek kayıt bulunamadı.";
            return RedirectToAction(targetAction);
        }

        if (IsLineLocked(item.LineCode))
        {
            TempData["ErrorMessage"] = $"{item.LineCode} hattı Vardiya Kapanış ekranında KİLİTLİ durumda. Düzenlemek için önce kilidi açın.";
            return RedirectToAction(targetAction);
        }

        var cleanCode = (code ?? string.Empty).Trim().ToUpper(TrCulture);
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanLine = string.IsNullOrWhiteSpace(lineCode) ? item.LineCode : lineCode.Trim().ToUpper(TrCulture);
        var cleanOwner = (owner ?? string.Empty).Trim();
        var cleanCategory = string.IsNullOrWhiteSpace(category) ? item.Category : category.Trim();
        var cleanStatus = string.IsNullOrWhiteSpace(status) ? item.Status : status.Trim();
        var validLines = new[] { "HAT-01", "HAT-02", "HAT-03" };

        if (cleanCode.Length < 3 || cleanCode.Length > 24)
        {
            TempData["ErrorMessage"] = "Kayıt kodu 3 ile 24 karakter arasında olmalıdır.";
            return RedirectToAction(targetAction);
        }

        if (_db.OperationTaskRecords.Any(x => x.Id != id && x.Code != null && x.Code.ToUpper() == cleanCode))
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' kodu başka bir kayıtta kullanılıyor.";
            return RedirectToAction(targetAction);
        }

        if (cleanTitle.Length < 4 || cleanTitle.Length > 250)
        {
            TempData["ErrorMessage"] = "Açıklama en az 4 karakter olmalıdır.";
            return RedirectToAction(targetAction);
        }

        if (!validLines.Contains(cleanLine))
        {
            TempData["ErrorMessage"] = $"Geçersiz hat kodu '{cleanLine}'.";
            return RedirectToAction(targetAction);
        }

        if (impactMinutesOrQty <= 0)
        {
            TempData["ErrorMessage"] = "Etki değeri (dk veya adet) 0'dan büyük olmalıdır.";
            return RedirectToAction(targetAction);
        }

        if (Normalize(cleanCategory) == "duru\u015f" && impactMinutesOrQty > 480)
        {
            TempData["ErrorMessage"] = "Duruş süresi tek vardiya sınırı olan 480 dakikayı aşamaz.";
            return RedirectToAction(targetAction);
        }

        if (impactMinutesOrQty > 50000)
        {
            TempData["ErrorMessage"] = "Kayıt değeri 50.000 sınırını aşamaz.";
            return RedirectToAction(targetAction);
        }

        if (cleanOwner.Length < 2 || cleanOwner.Length > 100)
        {
            TempData["ErrorMessage"] = "Sorumlu adı en az 2 karakter olmalıdır.";
            return RedirectToAction(targetAction);
        }

        item.Code = cleanCode;
        item.Category = cleanCategory;
        item.Title = cleanTitle;
        item.LineCode = cleanLine;
        item.ImpactMinutesOrQty = impactMinutesOrQty;
        item.Owner = cleanOwner;
        item.Status = cleanStatus;

        LogAudit("Kayıt Düzenleme", "Kayıt Güncellendi", $"{cleanCode} ({cleanLine}) | Durum: {cleanStatus} | Değer: {impactMinutesOrQty}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} kaydı güncellendi.";
        return RedirectToAction(targetAction);
    }

    public IActionResult ShiftClosures(string? search, string? line, string? lockState)
    {
        var all = _db.ShiftClosures.OrderByDescending(x => x.Id).ToList();
        var lines = new[] { "HAT-01", "HAT-02", "HAT-03" }
            .Concat(all.Select(x => x.LineCode)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<ShiftClosureRecord> query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.ShiftCode).Contains(q) || Normalize(x.ShiftName).Contains(q) || Normalize(x.ClosedBy).Contains(q) || Normalize(x.Notes).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            query = query.Where(x => Normalize(x.LineCode) == ln);
        }
        if (!string.IsNullOrWhiteSpace(lockState) && !IsAll(lockState))
        {
            var ls = Normalize(lockState);
            if (ls == "kilitli") query = query.Where(x => x.IsLocked);
            else if (ls == "açık" || ls == "acik") query = query.Where(x => !x.IsLocked);
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Line = string.IsNullOrWhiteSpace(line) ? "T\u00fcm\u00fc" : line.Trim();
        ViewBag.LockState = string.IsNullOrWhiteSpace(lockState) ? "T\u00fcm\u00fc" : lockState.Trim();
        ViewBag.Lines = lines;
        return View(query.ToList());
    }

    [Authorize(Roles = "Yonetici,Muhendis")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CloseShift(string shiftCode, string shiftName, string lineCode, int plannedUnits, int producedUnits, int scrapUnits, int downtimeMinutes, string? notes)
    {
        // FV_CLOSESHIFT_SERVER_LOCK_START
        {
            var __fvKey = string.Join("|", Request.Form.Keys.OrderBy(k => k).Select(k => k + "=" + Request.Form[k]));
            var __fvUtc = DateTime.UtcNow;
            if (__fvCloseShiftLocks.TryGetValue(__fvKey, out var __fvPrev) && (__fvUtc - __fvPrev).TotalSeconds < 4.0)
            {
                return RedirectToAction(nameof(ShiftClosures));
            }
            __fvCloseShiftLocks[__fvKey] = __fvUtc;
        }
        // FV_CLOSESHIFT_SERVER_LOCK_END
                var ln = string.IsNullOrWhiteSpace(lineCode) ? "HAT-01" : lineCode.Trim().ToUpper(TrCulture);
        var validLines = new[] { "HAT-01", "HAT-02", "HAT-03" };
        if (!validLines.Contains(ln))
        {
            TempData["ErrorMessage"] = $"Geçersiz hat kodu '{ln}'. Vardiya kapanışı yalnızca HAT-01, HAT-02 veya HAT-03 için yapılabilir.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        if (plannedUnits <= 0 || plannedUnits > 1000000)
        {
            TempData["ErrorMessage"] = "Planlanan üretim adedi 1 ile 1.000.000 arasında olmalıdır.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        if (producedUnits < 0 || producedUnits > 1000000)
        {
            TempData["ErrorMessage"] = "Üretilen adet negatif veya 1.000.000 üzerinde olamaz.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        if (scrapUnits < 0 || scrapUnits > 500000)
        {
            TempData["ErrorMessage"] = "Fire adedi negatif veya 500.000 üzerinde olamaz.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        if (producedUnits > 0 && scrapUnits > producedUnits)
        {
            TempData["ErrorMessage"] = $"Fire adedi ({scrapUnits}) üretilen adetten ({producedUnits}) büyük olamaz.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        if (downtimeMinutes < 0 || downtimeMinutes > 480)
        {
            TempData["ErrorMessage"] = "Duruş süresi tek vardiya sınırına uygun olarak 0 ile 480 dakika arasında olmalıdır.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        var lineNorm = Normalize(ln);
        var tasks = _db.OperationTaskRecords.ToList().Where(x => Normalize(x.LineCode) == lineNorm).ToList();

        var calcDown = downtimeMinutes > 0 ? downtimeMinutes : Math.Min(480, tasks.Where(x => Normalize(x.Category) == "duru\u015f").Sum(x => Math.Max(0, x.ImpactMinutesOrQty)));
        var calcScrap = scrapUnits > 0 ? scrapUnits : tasks.Where(x => Normalize(x.Category) == "fire").Sum(x => Math.Max(0, x.ImpactMinutesOrQty));
        var plan = plannedUnits;
        var prod = producedUnits > 0 ? producedUnits : Math.Max(0, plan - calcScrap);

        var avail = Math.Clamp(((480.0 - calcDown) / 480.0) * 100.0, 0.0, 100.0);
        var perf = Math.Clamp((prod / (double)Math.Max(1, plan)) * 100.0, 0.0, 100.0);
        var qual = Math.Clamp(((prod - calcScrap) / (double)Math.Max(1, prod)) * 100.0, 0.0, 100.0);
        var oee = Math.Round((avail / 100.0) * (perf / 100.0) * (qual / 100.0) * 100.0, 1);

        var code = string.IsNullOrWhiteSpace(shiftCode) ? $"VRD-{DateTime.Now:MMdd-HHmm}" : shiftCode.Trim().ToUpper(TrCulture);
        if (code.Length < 3 || code.Length > 30)
        {
            TempData["ErrorMessage"] = "Vardiya kodu 3 ile 30 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        var name = string.IsNullOrWhiteSpace(shiftName) ? "Vardiya Kapanış Özeti" : shiftName.Trim();
        var actor = $"{User?.Identity?.Name ?? "Sistem"} ({User?.FindFirst("RoleTitle")?.Value ?? "Mühendis"})";

        _db.ShiftClosures.Add(new ShiftClosureRecord
        {
            ShiftCode = code,
            ShiftName = name,
            LineCode = ln,
            ClosedAt = DateTime.Now,
            ClosedBy = actor,
            PlannedUnits = plan,
            ProducedUnits = prod,
            ScrapUnits = calcScrap,
            DowntimeMinutes = calcDown,
            OeeScore = oee,
            IsLocked = true,
            Notes = string.IsNullOrWhiteSpace(notes) ? "Vardiya kapanışı onaylandı ve kilitlendi." : notes.Trim()
        });

        LogAudit("Vardiya Kapanış", "Vardiya Kilitlendi", $"{code} - {ln} | OEE: %{oee} | Duruş: {calcDown}dk | Fire: {calcScrap} | İşlem: {actor}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{code} ({ln}) vardiyası OEE %{oee} ile kapatıldı ve kilitlendi.";
        return RedirectToAction(nameof(ShiftClosures));
    }

    [Authorize(Roles = "Yonetici")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleShiftLock(int id)
    {
        if (id <= 0)
        {
            TempData["ErrorMessage"] = "Geçersiz vardiya kapanış kaydı.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        var item = _db.ShiftClosures.FirstOrDefault(x => x.Id == id);
        if (item == null)
        {
            TempData["ErrorMessage"] = $"#{id} numaralı vardiya kapanış kaydı bulunamadı.";
            return RedirectToAction(nameof(ShiftClosures));
        }

        item.IsLocked = !item.IsLocked;
        var actor = $"{User?.Identity?.Name ?? "Sistem"} ({User?.FindFirst("RoleTitle")?.Value ?? "Mühendis"})";
        var actionLabel = item.IsLocked ? "Vardiya Kilitlendi" : "Vardiya Kilidi Açıldı";
        LogAudit("Vardiya Kapanış", actionLabel, $"{item.ShiftCode} ({item.LineCode}) | İşlem: {actor}");
        _db.SaveChanges();

        TempData["SuccessMessage"] = item.IsLocked
            ? $"{item.ShiftCode} ({item.LineCode}) vardiyası yeniden kilitlendi."
            : $"{item.ShiftCode} ({item.LineCode}) vardiya kilidi açıldı (denetim kaydı işlendi).";
        return RedirectToAction(nameof(ShiftClosures));
    }
                [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BulkToggleShiftLock(string mode, string? line, string? lockState, int[]? selectedIds)
        {
            var normalizedMode = (mode ?? string.Empty).Trim().ToLowerInvariant();
            var query = _db.ShiftClosures.AsQueryable();

            if (selectedIds != null && selectedIds.Length > 0)
            {
                query = query.Where(x => selectedIds.Contains(x.Id));
            }
            else if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
            {
                var ln = Normalize(line);
                query = query.Where(x => x.LineCode != null && x.LineCode.ToUpper() == ln);
            }

            var records = query.ToList();
            var changedCount = 0;

            if (normalizedMode == "toggle")
            {
                // Tum kayitlar kilitliyse hepsini ac, degilse hepsini kilitle (toplu ac/kapa)
                var allLocked = records.Count > 0 && records.All(x => x.IsLocked);
                var targetState = !allLocked;
                foreach (var rec in records)
                {
                    if (rec.IsLocked != targetState)
                    {
                        rec.IsLocked = targetState;
                        changedCount++;
                    }
                }
            }
            else
            {
                var targetLock = normalizedMode == "lock";
                foreach (var rec in records)
                {
                    if (rec.IsLocked != targetLock)
                    {
                        rec.IsLocked = targetLock;
                        changedCount++;
                    }
                }
            }

            if (changedCount > 0)
            {
                _db.SaveChanges();
            }

            TempData["SuccessMessage"] = normalizedMode == "toggle"
                ? $"Toplu aç/kapa tamamlandı ({changedCount} kayıt güncellendi)."
                : (normalizedMode == "lock"
                    ? $"{changedCount} vardiya kapanış kaydı kilitlendi."
                    : $"{changedCount} vardiya kapanış kaydının kilidi açıldı.");

            return RedirectToAction(nameof(ShiftClosures), new { line, lockState });
        }

    [Authorize(Roles = "Yonetici")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DeleteRecord(string? entity, int id, string? returnAction)
    {
        var targetAction = string.IsNullOrWhiteSpace(returnAction) ? "DowntimeAnalysis" : returnAction.Trim();
        var cleanEntity = (entity ?? string.Empty).Trim();

        if (id <= 0 || string.IsNullOrWhiteSpace(cleanEntity))
        {
            TempData["ErrorMessage"] = "Geçersiz silme isteği.";
            return RedirectToAction(targetAction);
        }

        var deleted = false;
        var label = $"#{id}";
        var actor = $"{User?.Identity?.Name ?? "Sistem"} ({User?.FindFirst("RoleTitle")?.Value ?? "Mühendis"})";

        switch (cleanEntity)
        {
            case "Attendance":
                var att = _db.AttendanceRecords.FirstOrDefault(x => x.Id == id);
                if (att != null)
                {
                    label = $"{att.Code} - {att.Code}";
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
                if (tsk != null)
                {
                    if (IsLineLocked(tsk.LineCode))
                    {
                        LogAudit("Veri Bütünlüğü Kilidi", "Kilitli Vardiya Silme Engellendi", $"{tsk.LineCode} hattı kilitli olduğu için {tsk.Code} silinemedi. | Kullanıcı: {actor}");
                        _db.SaveChanges();
                        TempData["ErrorMessage"] = $"{tsk.LineCode} hattı Vardiya Kapanış ekranında KİLİTLİ durumda. Silmek için önce Vardiya Kapanış & Kilit ekranından kilidi açın.";
                        return RedirectToAction(targetAction);
                    }
                    label = $"{tsk.Code} - {tsk.Title}";
                    LogAudit("Görev & Duruş", "Kayıt Silindi", $"{label} | Silen: {actor}");
                    _db.OperationTaskRecords.Remove(tsk);
                    deleted = true;
                }
                break;
            case "Leave":
                var lv = _db.LeaveRequestRecords.FirstOrDefault(x => x.Id == id);
                if (lv != null)
                {
                    label = $"{lv.Code} - {lv.Code} ({lv.LeaveType})";
                    LogAudit("İzin Yönetimi", "İzin Talebi Silindi", $"{label} | Silen: {actor}");
                    _db.LeaveRequestRecords.Remove(lv);
                    deleted = true;
                }
                break;
            default:
                TempData["ErrorMessage"] = $"Desteklenmeyen kayıt türü '{cleanEntity}'.";
                return RedirectToAction(targetAction);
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

        return RedirectToAction(targetAction);
    }

    [HttpGet]
    public IActionResult ExportDowntimeCsv(string? search, string? category, string? line, string? status)
    {
        var all = _db.OperationTaskRecords.OrderByDescending(x => x.Id).ToList();
        IEnumerable<FabrikaVerimlilik.Models.Entities.OperationTaskRecord> query = all;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.Code).Contains(q) || Normalize(x.Title).Contains(q) || Normalize(x.Owner).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(category) && !IsAll(category))
        {
            var cat = Normalize(category);
            query = query.Where(x => Normalize(x.Category) == cat);
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            query = query.Where(x => Normalize(x.LineCode) == ln);
        }
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            query = query.Where(x => Normalize(x.Status) == st);
        }

        string Esc(string? s) => $"\"{(s ?? string.Empty).Replace("\"", "\"\"")}\"";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Kod;Tur;Aciklama;Hat;Kayip_Dk_Adet;Sorumlu;Durum");
        foreach (var r in query)
        {
            sb.AppendLine($"{Esc(r.Code)};{Esc(r.Category)};{Esc(r.Title)};{Esc(r.LineCode)};{r.ImpactMinutesOrQty};{Esc(r.Owner)};{Esc(r.Status)}");
        }

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var trEnc = System.Text.Encoding.GetEncoding(1254);
        var bytes = trEnc.GetBytes(sb.ToString());
        LogAudit("Raporlama", "Durus & Fire CSV Indirildi", $"Kayit sayisi: {query.Count()}");
        _db.SaveChanges();
        return File(bytes, "text/csv; charset=windows-1254", $"Durus_Fire_Analiz_{DateTime.Now:yyyyMMdd_HHmm}.csv");
    }

    [HttpGet]
    public IActionResult ExportShiftClosuresCsv(string? search, string? line, string? lockState)
    {
        var all = _db.ShiftClosures.OrderByDescending(x => x.Id).ToList();
        IEnumerable<FabrikaVerimlilik.Models.Entities.ShiftClosureRecord> query = all;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Normalize(search);
            query = query.Where(x => Normalize(x.ShiftCode).Contains(q) || Normalize(x.ShiftName).Contains(q) || Normalize(x.ClosedBy).Contains(q) || Normalize(x.Notes).Contains(q));
        }
        if (!string.IsNullOrWhiteSpace(line) && !IsAll(line))
        {
            var ln = Normalize(line);
            query = query.Where(x => Normalize(x.LineCode) == ln);
        }
        if (!string.IsNullOrWhiteSpace(lockState) && !IsAll(lockState))
        {
            var ls = Normalize(lockState);
            if (ls == "kilitli") query = query.Where(x => x.IsLocked);
            else if (ls == "açık" || ls == "acik") query = query.Where(x => !x.IsLocked);
        }

        string Esc(string? s) => $"\"{(s ?? string.Empty).Replace("\"", "\"\"")}\"";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Vardiya_Kodu;Vardiya_Adi;Hat;Kapanis_Zamani;Onaylayan;Hedef;Uretim;Fire;Durus_Dk;OEE_Yuzde;Kilit_Durumu;Not");
        foreach (var r in query)
        {
            var kilit = r.IsLocked ? "Kilitli" : "Acik";
            sb.AppendLine($"{Esc(r.ShiftCode)};{Esc(r.ShiftName)};{Esc(r.LineCode)};{r.ClosedAt:yyyy-MM-dd HH:mm};{Esc(r.ClosedBy)};{r.PlannedUnits};{r.ProducedUnits};{r.ScrapUnits};{r.DowntimeMinutes};{r.OeeScore.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)};{kilit};{Esc(r.Notes)}");
        }

        var bom = new System.Text.UTF8Encoding(true);
        var bytes = bom.GetBytes(sb.ToString());
        LogAudit("Raporlama", "Vardiya Kapanis CSV Indirildi", $"Kayit sayisi: {query.Count()}");
        _db.SaveChanges();
        return File(bytes, "text/csv; charset=utf-8", $"Vardiya_Kapanis_{DateTime.Now:yyyyMMdd_HHmm}.csv");
    }

        private static bool IsValidLineCode(string? lineCode)
        {
            if (string.IsNullOrWhiteSpace(lineCode)) return false;
            var c = lineCode.Trim().ToUpperInvariant();
            return c == "HAT-01" || c == "HAT-02" || c == "HAT-03";
        }

        private static string? ValidateFactoryLossInput(string? code, string? kind, string? reason, string? lineCode, int amount, string? owner)
        {
            var cleanCode = (code ?? string.Empty).Trim();
            var cleanKind = (kind ?? string.Empty).Trim();
            var cleanReason = (reason ?? string.Empty).Trim();
            var cleanLine = (lineCode ?? string.Empty).Trim().ToUpperInvariant();
            var cleanOwner = (owner ?? string.Empty).Trim();

            if (cleanCode.Length < 3 || cleanCode.Length > 24)
                return "Kayit kodu en az 3, en fazla 24 karakter olmalidir (orn. DUR-03 veya FIR-03).";

            if (cleanKind != "Duru\u015f" && cleanKind != "Durus" && cleanKind != "Fire")
                return "Gecerli bir kayip turu secilmelidir (Durus veya Fire).";

            if (cleanReason.Length < 4 || cleanReason.Length > 250)
                return "Kayip nedeni en az 4 karakterlik aciklayici bir ifade olmalidir.";

            if (cleanLine != "HAT-01" && cleanLine != "HAT-02" && cleanLine != "HAT-03")
                return "Gecersiz hat kodu. Yalnizca HAT-01, HAT-02 veya HAT-03 secilebilir.";

            if (amount <= 0)
                return "Kayip miktari (dk veya adet) 0'dan buyuk olmalidir.";

            var isDurus = cleanKind.StartsWith("Dur", StringComparison.OrdinalIgnoreCase);
            if (isDurus && amount > 480)
                return "Tek vardiyada (480 dk) durus suresi 480 dakikayi asamaz.";

            if (!isDurus && amount > 50000)
                return "Tek kayitta fire adedi 50.000 adedi asamaz.";

            if (cleanOwner.Length < 2 || cleanOwner.Length > 100)
                return "Sorumlu kisi bilgisi zorunludur.";

            return null;
        }

        
        // FV_WEEKLY_ROSTER_EXPORT_START
        [HttpGet]
        public IActionResult ExportWeeklyShiftRosterCsv(string? weekStart)
        {
            DateTime monday;
            if (!DateTime.TryParseExact((weekStart ?? "").Trim(), new[] { "yyyy-MM-dd", "dd.MM.yyyy" },
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDate))
            {
                var today = DateTime.Today;
                int diff = (7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7;
                monday = today.AddDays(-diff).Date;
            }
            else
            {
                int diff = (7 + (parsedDate.DayOfWeek - DayOfWeek.Monday)) % 7;
                monday = parsedDate.AddDays(-diff).Date;
            }

            var sunday = monday.AddDays(6);
            var staff = _db.EmployeeRecords.Where(x => x.IsActive).OrderBy(x => x.TeamName).ThenBy(x => x.Code).ToList();
            var teams = _db.ShiftTeams.ToList();
            var approvedLeaves = _db.LeaveRequestRecords
                .AsEnumerable()
                .Where(x => string.Equals((x.GetType().GetProperty("Status")?.GetValue(x)?.ToString() ?? ""), "Onaylandı", StringComparison.OrdinalIgnoreCase)
                         || string.Equals((x.GetType().GetProperty("Status")?.GetValue(x)?.ToString() ?? ""), "Onaylandi", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"FABRIKA MES - HAFTALIK VARDIYA VE ROTASYON CIZELGESI ({monday:dd.MM.yyyy} - {sunday:dd.MM.yyyy});;;;;;;;;;;;;;");
            sb.AppendLine($"Olusturulma: {DateTime.Now:dd.MM.yyyy HH:mm};Onay Durumu: Planlama Yayinda;Vardiya Standardi: 3 Vardiya (8 Saat / 45 Dk Mola);;;;;;;;;;;;");
            sb.AppendLine(string.Join(";", new[]
            {
                "Sicil No",
                "Personel Ad Soyad",
                "Gorev / Unvan",
                "Ekip",
                "Sube / Tesis",
                "Hat / Istasyon",
                $"Pazartesi ({monday:dd.MM})",
                $"Sali ({monday.AddDays(1):dd.MM})",
                $"Carsamba ({monday.AddDays(2):dd.MM})",
                $"Persembe ({monday.AddDays(3):dd.MM})",
                $"Cuma ({monday.AddDays(4):dd.MM})",
                $"Cumartesi ({monday.AddDays(5):dd.MM})",
                $"Pazar ({monday.AddDays(6):dd.MM})",
                "Haftalik Net Saat",
                "Planlama Notu"
            }));

            foreach (var emp in staff)
            {
                var teamInfo = teams.FirstOrDefault(t => string.Equals(t.Name, emp.TeamName, StringComparison.OrdinalIgnoreCase)
                                                      || (emp.TeamName != null && t.Name.Contains(emp.TeamName, StringComparison.OrdinalIgnoreCase)));
                var lineCode = teamInfo != null && !string.IsNullOrWhiteSpace(teamInfo.LineAssigned) ? teamInfo.LineAssigned : "HAT-01";

                string baseShift;
                if (!string.IsNullOrWhiteSpace(emp.ShiftName) && emp.ShiftName.Contains("2."))
                    baseShift = "V-02 (16:00-00:00)";
                else if (!string.IsNullOrWhiteSpace(emp.ShiftName) && emp.ShiftName.Contains("3."))
                    baseShift = "V-03 (00:00-08:00)";
                else if (!string.IsNullOrWhiteSpace(emp.ShiftName) && emp.ShiftName.Contains("Genel"))
                    baseShift = "G-01 (08:30-17:30)";
                else
                    baseShift = "V-01 (08:00-16:00)";

                var dayCells = new List<string>();
                double weeklyNetHours = 0;
                int leaveDays = 0;

                for (int d = 0; d < 7; d++)
                {
                    var currentDay = monday.AddDays(d);

                    string? leaveTypeText = null;
                    foreach (var lv in approvedLeaves)
                    {
                        var lCode = lv.GetType().GetProperty("Code")?.GetValue(lv)?.ToString()
                                 ?? lv.GetType().GetProperty("EmployeeCode")?.GetValue(lv)?.ToString();
                        var lStartStr = lv.GetType().GetProperty("StartDate")?.GetValue(lv)?.ToString();
                        var lEndStr = lv.GetType().GetProperty("EndDate")?.GetValue(lv)?.ToString();
                        if (string.Equals(lCode, emp.Code, StringComparison.OrdinalIgnoreCase) &&
                            DateTime.TryParse(lStartStr, out var ls) &&
                            DateTime.TryParse(lEndStr, out var le) &&
                            currentDay.Date >= ls.Date && currentDay.Date <= le.Date)
                        {
                            leaveTypeText = lv.GetType().GetProperty("LeaveType")?.GetValue(lv)?.ToString() ?? "Yillik Izin";
                            break;
                        }
                    }

                    if (leaveTypeText != null)
                    {
                        dayCells.Add($"IZINLI ({leaveTypeText})");
                        leaveDays++;
                    }
                    else if (d == 6)
                    {
                        dayCells.Add("HAFTA TATILI (HT)");
                    }
                    else if (d == 5 && baseShift.StartsWith("G-01"))
                    {
                        dayCells.Add("HAFTA TATILI (HT)");
                    }
                    else
                    {
                        dayCells.Add($"{baseShift} [{lineCode}]");
                        weeklyNetHours += 7.5;
                    }
                }

                string note = leaveDays > 0
                    ? $"{leaveDays} gun onayli izin islendi"
                    : (weeklyNetHours >= 45 ? "Tam hafta standart mesai" : "Idari / Genel duzen");

                var row = new List<string>
                {
                    emp.Code,
                    emp.FullName,
                    emp.Role,
                    emp.TeamName,
                    emp.Branch,
                    lineCode
                };
                row.AddRange(dayCells);
                row.Add($"{weeklyNetHours:0.0} saat");
                row.Add(note);

                sb.AppendLine(string.Join(";", row.Select(c => "\"" + (c ?? "").Replace("\"", "\"\"") + "\"")));
            }

            try
            {
                var connStr = _db.Database.GetConnectionString();
                if (!string.IsNullOrWhiteSpace(connStr))
                {
                    using var sqliteConn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
                    sqliteConn.Open();
                    using var cmd = sqliteConn.CreateCommand();
                    cmd.CommandText = "INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail) VALUES ($ca, $un, $rl, $md, $ac, $dt);";
                    cmd.Parameters.AddWithValue("$ca", DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$un", User?.Identity?.Name ?? "Sistem");
                    cmd.Parameters.AddWithValue("$rl", "Planlama / Yonetim");
                    cmd.Parameters.AddWithValue("$md", "Calisma Planlari");
                    cmd.Parameters.AddWithValue("$ac", "Haftalik Vardiya Cizelgesi Indirildi");
                    cmd.Parameters.AddWithValue("$dt", $"Donem: {monday:dd.MM.yyyy} - {sunday:dd.MM.yyyy} | Aktif Personel: {staff.Count}");
                    cmd.ExecuteNonQuery();
                }
            }
            catch { }

            var bom = new byte[] { 0xEF, 0xBB, 0xBF };
            var bytes = bom.Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"Haftalik_Vardiya_Cizelgesi_{monday:yyyyMMdd}_{sunday:yyyyMMdd}.csv");
        }
        // FV_WEEKLY_ROSTER_EXPORT_END

        [HttpGet]
        [HttpGet]
        public IActionResult DownloadWeeklyScheduleCsv(DateTime? weekStart, string? team, string? line, string? shiftCode, string? status)
        {
            var svc = new FabrikaVerimlilik.Services.EnterpriseWeeklyScheduleService(Directory.GetCurrentDirectory());
            var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name : "Selin Doğan (SF-301)";
            var csv = svc.BuildCleanEnterpriseCsv(weekStart, team, line, shiftCode, status, actor);
            var preamble = System.Text.Encoding.UTF8.GetPreamble();
            var body = System.Text.Encoding.UTF8.GetBytes(csv);
            var payload = new byte[preamble.Length + body.Length];
            System.Buffer.BlockCopy(preamble, 0, payload, 0, preamble.Length);
            System.Buffer.BlockCopy(body, 0, payload, preamble.Length, body.Length);
            return File(payload, "text/csv; charset=utf-8", "Kurumsal_Haftalik_Vardiya_Cizelgesi.csv");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveShiftAssignment(DateTime workDate, string employeeCode, string shiftCode, double overtimeHours, string? note, DateTime? weekStart, string? team, string? line, string? status)
        {
            if (!string.IsNullOrWhiteSpace(employeeCode))
            {
                var store = new FabrikaVerimlilik.Services.ShiftOverrideStore(Directory.GetCurrentDirectory());
                var actor = User?.Identity?.IsAuthenticated == true ? User.Identity.Name : "Selin Doğan (SF-301)";
                store.UpsertOverride(workDate, employeeCode, shiftCode ?? "V1", overtimeHours, note ?? string.Empty, actor ?? "Selin Doğan (SF-301)");
                TempData["ScheduleToast"] = $"{workDate:dd.MM.yyyy} tarihi için {employeeCode.Trim()} kaydı güncellendi ({shiftCode}).";
            }

            var w = (weekStart ?? FabrikaVerimlilik.Services.EnterpriseWeeklyScheduleService.GetMonday(workDate)).ToString("yyyy-MM-dd");
            return Redirect($"/Portal/WorkSchedules?weekStart={w}&team={Uri.EscapeDataString(team ?? "TÜMÜ")}&line={Uri.EscapeDataString(line ?? "TÜMÜ")}&status={Uri.EscapeDataString(status ?? "Onaylı")}");
        }

        
        
        [HttpGet]
        public IActionResult Login()
        {
            return View();
        }

                        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Login(string? username, string? password, string? roleName)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "Kullanıcı adı ve şifre zorunludur.";
                return View();
            }

            var rawInput = username.Trim();
            var normalizedKey = rawInput.ToLowerInvariant()
                .Replace(" ", ".")
                .Replace("ı", "i")
                .Replace("ğ", "g")
                .Replace("ü", "u")
                .Replace("ş", "s")
                .Replace("ö", "o")
                .Replace("ç", "c");

            var passwordHash = FvComputeSha256(password);

            try
            {
                _db.Database.ExecuteSqlRaw(@"
                    CREATE TABLE IF NOT EXISTS SystemUsers (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        UserName TEXT NOT NULL UNIQUE,
                        FullName TEXT NOT NULL,
                        RoleCode TEXT NOT NULL,
                        RoleLabel TEXT NOT NULL,
                        PasswordHash TEXT NOT NULL,
                        IsActive INTEGER NOT NULL DEFAULT 1
                    );
                ");
                _db.Database.ExecuteSqlRaw(@"
                    INSERT OR IGNORE INTO SystemUsers (UserName, FullName, RoleCode, RoleLabel, PasswordHash, IsActive) VALUES
                    ('selin.dogan', 'Selin Doğan', 'Admin', 'Fabrika Müdürü / Admin', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
                    ('zeynep.koc', 'Zeynep Koç', 'Engineer', 'Vardiya Mühendisi', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
                    ('mehmet.kaya', 'Mehmet Kaya', 'Worker', 'Hat Operatörü', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1),
                    ('ali.yilmaz', 'Ali Yılmaz', 'Worker', 'Düz İşçi / Saha Personeli', '03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4', 1);
                ");
            }
            catch
            {
                // Tablo hazirlik hatasi yutulur
            }

            var dbUser = _db.Database.SqlQueryRaw<DbAuthUser>(
                @"SELECT UserName, FullName, RoleCode, RoleLabel, PasswordHash, IsActive
                  FROM SystemUsers
                  WHERE LOWER(UserName) = {0} OR LOWER(FullName) = {1}
                  LIMIT 1",
                normalizedKey, rawInput.ToLowerInvariant()
            ).ToList().FirstOrDefault();

            if (dbUser == null)
            {
                ViewBag.Error = "Kullanıcı bulunamadı. Kayıtlı kullanıcı adıyla veya tam adıyla giriş yapın.";
                return View();
            }

            if (dbUser.IsActive == 0)
            {
                ViewBag.Error = "Bu kullanıcı hesabı pasif durumdadır.";
                return View();
            }

            if (!string.Equals(dbUser.PasswordHash, passwordHash, StringComparison.OrdinalIgnoreCase))
            {
                FvWriteAudit("Kimlik & Oturum", "Hatalı Şifre Denemesi", $"{dbUser.FullName} ({dbUser.UserName}) için hatalı şifre girildi.");
                ViewBag.Error = "Şifre hatalı.";
                return View();
            }

            // Rol her zaman veritabanindaki RoleCode ve RoleLabel degerinden alinir
            var resolvedRole = string.IsNullOrWhiteSpace(dbUser.RoleCode) ? "Worker" : dbUser.RoleCode.Trim();
            var resolvedLabel = string.IsNullOrWhiteSpace(dbUser.RoleLabel) ? resolvedRole : dbUser.RoleLabel.Trim();
            var displayUser = $"{dbUser.FullName} ({resolvedLabel})";

            HttpContext.Session.SetString("CurrentUser", displayUser);
            HttpContext.Session.SetString("CurrentRole", resolvedRole);
            FvWriteAudit("Kimlik & Oturum", "Oturum Açıldı", $"{displayUser} [{resolvedRole}] veritabanından doğrulanarak giriş yaptı.");

            TempData["SuccessMessage"] = $"Oturum açıldı: {displayUser}";
            return RedirectToAction("Index", "Home");
        }

        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            TempData["SuccessMessage"] = "Oturum kapatıldı.";
            return RedirectToAction(nameof(Login));
        }
        
        private void FvWriteAudit(string moduleName, string actionName, string detail)
        {
            try
            {
                var u = HttpContext.Session.GetString("CurrentUser") ?? "Sistem Kullanıcısı";
                var r = HttpContext.Session.GetString("CurrentRole") ?? "Admin";
                var t = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
                _db.Database.ExecuteSqlRaw(
                    "INSERT INTO AuditLogs (CreatedAt, UserName, Role, Module, Action, Detail) VALUES ({0}, {1}, {2}, {3}, {4}, {5})",
                    t, u, r, moduleName, actionName, detail);
            }
            catch
            {
                // Denetim logu hatasi ana akisi kesintiye ugratmasin
            }
        }

        private static string FvComputeSha256(string input)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public sealed class DbAuthUser
        {
            public string UserName { get; set; } = string.Empty;
            public string FullName { get; set; } = string.Empty;
            public string RoleCode { get; set; } = string.Empty;
            public string RoleLabel { get; set; } = string.Empty;
            public string PasswordHash { get; set; } = string.Empty;
            public int IsActive { get; set; }
        }
}
