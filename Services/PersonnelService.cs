using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Personel kartları ve ekipler: liste sorguları ve kayıt işlemleri.</summary>
public sealed class PersonnelService(AppDbContext db, AuditTrail audit)
{
    public async Task<PersonnelViewModel> ListAsync(string? search, string? status, string? team, string? role, int page,
        CancellationToken cancellationToken)
    {
        var all = db.EmployeeRecords.AsNoTracking();
        var teams = Options(new[] { "A Ekibi", "B Ekibi", "C Ekibi", "Vardiya Liderleri", "Bakım Ekibi" },
            await all.Select(x => x.TeamName).Distinct().ToListAsync(cancellationToken));
        var roles = Options(new[] { "Operatör", "Vardiya Mühendisi", "Üretim Şefi", "Bakım Teknisyeni", "Kalite Kontrol Uzmanı", "Hat Lideri", "Depo & Lojistik" },
            await all.Select(x => x.Role).Distinct().ToListAsync(cancellationToken));

        var query = all
            .Search(search, x => x.FullName, x => x.Code, x => x.Role, x => x.TeamName, x => x.Branch)
            .WhereEquals(team, x => x.TeamName)
            .WhereEquals(role, x => x.Role);
        if (!ListFilter.IsAll(status))
        {
            var st = ListFilter.Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        var (items, pager) = await query.OrderBy(x => x.Id).ToPageAsync(page, cancellationToken);
        return new PersonnelViewModel(items, pager, search ?? string.Empty,
            ListFilter.Selected(status), ListFilter.Selected(team), ListFilter.Selected(role), teams, roles);
    }

    public async Task<OperationResult> AddAsync(string code, string fullName, string role, string teamName, string branch,
        AuditActor actor, CancellationToken cancellationToken)
    {
        var cleanCode = InputRules.Code(code);
        var cleanName = InputRules.Text(fullName);
        var cleanRole = InputRules.TextOr(role, "Operatör");
        var cleanTeam = InputRules.TextOr(teamName, "A Ekibi");
        var cleanBranch = InputRules.TextOr(branch, "Merkez Fabrika");

        if (InputRules.First(InputRules.CodeRule(cleanCode, "Personel sicil numarası"),
                InputRules.NameRule(cleanName, "Personel adı soyadı")) is { } error)
            return new OperationResult(false, error);

        if (await db.EmployeeRecords.AnyAsync(e => e.Code.Trim().ToUpper() == cleanCode, cancellationToken))
            return new OperationResult(false, $"'{cleanCode}' sicil numarası zaten kayıtlı! Aynı sicille ikinci personel eklenemez.");

        db.EmployeeRecords.Add(new EmployeeRecord
        {
            Code = cleanCode, FullName = cleanName, Role = cleanRole, TeamName = cleanTeam, Branch = cleanBranch, IsActive = true
        });
        audit.Add(actor, "Personel", "Yeni Personel Eklendi", $"{cleanCode} - {cleanName} ({cleanRole}, {cleanTeam})");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{cleanCode} - {cleanName} personel listesine eklendi.");
    }

    public async Task ToggleAsync(int id, AuditActor actor, CancellationToken cancellationToken)
    {
        var item = await db.EmployeeRecords.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null)
            return;

        item.IsActive = !item.IsActive;
        // Karta bağlı hesabın açık oturumu düşer; kart pasifken giriş de yapılamaz (UserAuthService).
        foreach (var account in await db.SystemUsers.Where(u => u.EmployeeId == item.Id).ToListAsync(cancellationToken))
            account.SecurityStamp = SystemUser.NewSecurityStamp();
        audit.Add(actor, "Personel", item.IsActive ? "Personel Aktif Edildi" : "Personel Pasif Edildi", $"{item.Code} - {item.FullName}");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TeamsViewModel> TeamsAsync(string? search, string? line, CancellationToken cancellationToken)
    {
        var all = db.ShiftTeams.AsNoTracking();
        var lines = Options((await ProductionLineCatalog.ActiveCodesAsync(db, cancellationToken)).Append("Tüm Hatlar"),
            await all.Select(x => x.LineAssigned).Distinct().ToListAsync(cancellationToken));

        var query = all.Search(search, x => x.Code, x => x.Name, x => x.Leader, x => x.LineAssigned);
        if (!ListFilter.IsAll(line))
        {
            var ln = ListFilter.Normalize(line);
            query = query.Where(x => ListFilter.Normalize(x.LineAssigned) == ln);
        }

        return new TeamsViewModel(await query.OrderBy(x => x.Id).ToListAsync(cancellationToken), search ?? string.Empty,
            ListFilter.Selected(line), lines);
    }

    public async Task AddTeamAsync(string code, string name, string leader, string lineAssigned, int memberCount,
        AuditActor actor, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
            return;

        var team = new ShiftTeam
        {
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Leader = string.IsNullOrWhiteSpace(leader) ? "-" : leader.Trim(),
            LineAssigned = string.IsNullOrWhiteSpace(lineAssigned)
                ? (await ProductionLineCatalog.ActiveCodesAsync(db, cancellationToken)).FirstOrDefault() ?? ProductionLineCatalog.FallbackLineCode
                : lineAssigned.Trim().ToUpperInvariant(),
            MemberCount = memberCount <= 0 ? 5 : memberCount,
            IsActive = true
        };
        db.ShiftTeams.Add(team);
        audit.Add(actor, "Ekipler", "Ekip Eklendi", $"{team.Code} - {team.Name} ({team.LineAssigned}) | Lider: {team.Leader}");
        await db.SaveChangesAsync(cancellationToken);
    }

    private static List<string> Options(IEnumerable<string> defaults, IEnumerable<string> stored) =>
        defaults.Concat(stored).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();
}
