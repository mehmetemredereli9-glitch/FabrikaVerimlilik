using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Şube / fabrika tesisleri, bölümler ve hat istasyonları. Yalnızca Admin.</summary>
[Route("Portal/[action]")]
public sealed class FacilitiesController : PortalControllerBase
{
    public FacilitiesController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Locations(string? search, string? status, string? city) => Branches(search, status, city);

    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Branches(string? search, string? status, string? city)
    {
        var all = _db.BranchLocations.ToList();
        var cities = new[] { "Adana", "Mersin", "Gaziantep", "\u0130stanbul", "Kocaeli" }
            .Concat(all.Select(x => x.City)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<BranchLocation> query = all;
        query = query.Search(search, x => x.Code, x => x.Name, x => x.City, x => x.Manager);
        query = query.WhereEquals(city, x => x.City);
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
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddBranch(string code, string name, string city, string manager, int lineCount)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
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
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult ToggleBranch(int id)
    {
        var item = _db.BranchLocations.FirstOrDefault(x => x.Id == id);
        if (item != null)
        {
            item.IsActive = !item.IsActive;
            LogAudit("Lokasyonlar", item.IsActive ? "Lokasyon Aktif Edildi" : "Lokasyon Pasif Edildi", $"{item.Code} - {item.Name}");
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Branches));
    }

    /// <summary>Üretim hatları (tek kaynak). Vardiya kapanışı, duruş/fire ve görevler buradaki aktif hatları kullanır.</summary>
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Stations(string? search, string? status)
    {
        IEnumerable<ProductionLine> query = _db.ProductionLines.AsNoTracking().OrderBy(l => l.Code).ToList();

        query = query.Search(search, x => x.Code, x => x.Name);
        if (!string.IsNullOrWhiteSpace(status) && !IsAll(status))
        {
            var st = Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        // Her hattın kaç vardiya kapanışında kullanıldığı: pasife almadan önce etkisini görmek için.
        ViewBag.ClosureCounts = _db.ShiftClosures.AsNoTracking()
            .GroupBy(c => c.LineCode)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToList()
            .GroupBy(x => ProductionLineCatalog.Normalize(x.Key))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = string.IsNullOrWhiteSpace(status) ? "Tümü" : status.Trim();
        return View(query.ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddStation(string? code, string? name, int capacityPerHour)
    {
        var cleanCode = ProductionLineCatalog.Normalize(code);
        var cleanName = (name ?? string.Empty).Trim();

        if (!System.Text.RegularExpressions.Regex.IsMatch(cleanCode, "^[A-Z0-9-]{2,24}$"))
        {
            TempData["ErrorMessage"] = "Hat kodu 2-24 karakter olmalı; yalnızca harf (Türkçe karakter hariç), rakam ve tire içerebilir (örn. HAT-04).";
            return RedirectToAction(nameof(Stations));
        }
        if (cleanName.Length is < 2 or > 100)
        {
            TempData["ErrorMessage"] = "Hat adı 2 ile 100 karakter arasında olmalıdır.";
            return RedirectToAction(nameof(Stations));
        }
        if (capacityPerHour is <= 0 or > 100_000)
        {
            TempData["ErrorMessage"] = "Saatlik hedef kapasite 1 ile 100.000 adet/saat arasında olmalıdır.";
            return RedirectToAction(nameof(Stations));
        }
        if (_db.ProductionLines.AsEnumerable().Any(l => ProductionLineCatalog.Normalize(l.Code) == cleanCode))
        {
            TempData["ErrorMessage"] = $"{cleanCode} kodlu hat zaten tanımlı.";
            return RedirectToAction(nameof(Stations));
        }

        _db.ProductionLines.Add(new ProductionLine { Code = cleanCode, Name = cleanName, TargetUnitsPerHour = capacityPerHour, IsActive = true });
        LogAudit("Üretim Hatları", "Yeni Hat Eklendi", $"{cleanCode} - {cleanName} ({capacityPerHour} adet/saat)");
        _db.SaveChanges();
        TempData["SuccessMessage"] = $"{cleanCode} hattı eklendi; vardiya kapanışı ve duruş/fire kayıtlarında artık seçilebilir.";
        return RedirectToAction(nameof(Stations));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult ToggleStation(int id)
    {
        var line = _db.ProductionLines.FirstOrDefault(l => l.Id == id);
        if (line is null)
        {
            TempData["ErrorMessage"] = "Hat bulunamadı.";
            return RedirectToAction(nameof(Stations));
        }

        if (line.IsActive && _db.ProductionLines.Count(l => l.IsActive) <= 1)
        {
            TempData["ErrorMessage"] = "Son aktif hat pasife alınamaz; vardiya kapanışı yapılabilecek en az bir hat kalmalıdır.";
            return RedirectToAction(nameof(Stations));
        }

        line.IsActive = !line.IsActive;
        LogAudit("Üretim Hatları", line.IsActive ? "Hat Aktifleştirildi" : "Hat Pasife Alındı", $"{line.Code} - {line.Name}");
        _db.SaveChanges();
        TempData["SuccessMessage"] = line.IsActive
            ? $"{line.Code} aktifleştirildi."
            : $"{line.Code} pasife alındı. Geçmiş kayıtları korunur; yeni kapanış ve duruş/fire kaydı girilemez.";
        return RedirectToAction(nameof(Stations));
    }
}
