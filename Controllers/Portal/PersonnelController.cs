using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>Personel listesi ve operatör / mühendis ekipleri. Yalnızca Admin.</summary>
[Route("Portal/[action]")]
public sealed class PersonnelController : PortalControllerBase
{
    public PersonnelController(AppDbContext db, AuditTrail audit)
        : base(db, audit)
    {
    }

    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Personnel(string? search, string? status, string? team, string? role)
    {
        var allEmployees = _db.EmployeeRecords.ToList();
        var teams = new[] { "A Ekibi", "B Ekibi", "C Ekibi", "Vardiya Liderleri", "Bak\u0131m Ekibi" }
            .Concat(allEmployees.Select(x => x.TeamName)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();
        var roles = new[] { "Operat\u00f6r", "Vardiya M\u00fchendisi", "\u00dcretim \u015eefi", "Bak\u0131m Teknisyeni", "Kalite Kontrol Uzman\u0131", "Hat Lideri", "Depo & Lojistik" }
            .Concat(allEmployees.Select(x => x.Role)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<EmployeeRecord> query = allEmployees;
        query = query.Search(search, x => x.FullName, x => x.Code, x => x.Role, x => x.TeamName, x => x.Branch);
        query = query.WhereEquals(team, x => x.TeamName);
        query = query.WhereEquals(role, x => x.Role);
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
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddPersonnel(string code, string fullName, string role, string teamName, string branch)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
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

        if (_db.EmployeeRecords.Any(e => e.Code.Trim().ToUpper() == cleanCode))
        {
            TempData["ErrorMessage"] = $"'{cleanCode}' sicil numarası zaten kayıtlı! Aynı sicille ikinci personel eklenemez.";
            return RedirectToAction(nameof(Personnel));
        }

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
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult TogglePersonnel(int id)
    {
        var item = _db.EmployeeRecords.FirstOrDefault(x => x.Id == id);
        if (item != null)
        {
            item.IsActive = !item.IsActive;
            // Karta bağlı hesabın açık oturumu düşer; kart pasifken giriş de yapılamaz (UserAuthService).
            foreach (var account in _db.SystemUsers.Where(u => u.EmployeeId == item.Id))
                account.SecurityStamp = SystemUser.NewSecurityStamp();
            LogAudit("Personel", item.IsActive ? "Personel Aktif Edildi" : "Personel Pasif Edildi", $"{item.Code} - {item.FullName}");
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Personnel));
    }

    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult Teams(string? search, string? line)
    {
        var all = _db.ShiftTeams.ToList();
        var lines = ActiveLineCodes().Append("T\u00fcm Hatlar")
            .Concat(all.Select(x => x.LineAssigned)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        IEnumerable<ShiftTeam> query = all;
        query = query.Search(search, x => x.Code, x => x.Name, x => x.Leader, x => x.LineAssigned);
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
    [Authorize(Roles = AppRoles.Admin)]
    public IActionResult AddTeam(string code, string name, string leader, string lineAssigned, int memberCount)
    {
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name))
        {
            var team = new ShiftTeam
            {
                Code = code.Trim().ToUpperInvariant(),
                Name = name.Trim(),
                Leader = string.IsNullOrWhiteSpace(leader) ? "-" : leader.Trim(),
                LineAssigned = string.IsNullOrWhiteSpace(lineAssigned) ? DefaultLineCode() : lineAssigned.Trim().ToUpperInvariant(),
                MemberCount = memberCount <= 0 ? 5 : memberCount,
                IsActive = true
            };
            _db.ShiftTeams.Add(team);
            LogAudit("Ekipler", "Ekip Eklendi", $"{team.Code} - {team.Name} ({team.LineAssigned}) | Lider: {team.Leader}");
            _db.SaveChanges();
        }
        return RedirectToAction(nameof(Teams));
    }
}
