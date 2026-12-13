using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Şube / tesisler ve üretim hatları: liste sorguları ve kayıt işlemleri.</summary>
public sealed class FacilityService(AppDbContext db, AuditTrail audit)
{
    public async Task<BranchesViewModel> BranchesAsync(string? search, string? status, string? city, CancellationToken cancellationToken)
    {
        var all = db.BranchLocations.AsNoTracking();
        var cities = new[] { "Adana", "Mersin", "Gaziantep", "İstanbul", "Kocaeli" }
            .Concat(await all.Select(x => x.City).Distinct().ToListAsync(cancellationToken))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().OrderBy(x => x).ToList();

        var query = all.Search(search, x => x.Code, x => x.Name, x => x.City, x => x.Manager).WhereEquals(city, x => x.City);
        if (!ListFilter.IsAll(status))
        {
            var st = ListFilter.Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        return new BranchesViewModel(await query.OrderBy(x => x.Id).ToListAsync(cancellationToken), search ?? string.Empty,
            ListFilter.Selected(status), ListFilter.Selected(city), cities);
    }

    public async Task<OperationResult> AddBranchAsync(string code, string name, string city, string manager, int lineCount,
        AuditActor actor, CancellationToken cancellationToken)
    {
        var cleanCode = InputRules.Code(code);
        var cleanName = InputRules.Text(name);

        if (InputRules.First(InputRules.CodeRule(cleanCode, "Tesis kodu"), InputRules.NameRule(cleanName, "Tesis adı")) is { } error)
            return new OperationResult(false, error);
        if (lineCount <= 0 || lineCount > 24)
            return new OperationResult(false, "Hat sayısı 1 ile 24 arasında olmalıdır.");

        db.BranchLocations.Add(new BranchLocation
        {
            Code = cleanCode,
            Name = cleanName,
            City = string.IsNullOrWhiteSpace(city) ? "Adana" : city.Trim(),
            Manager = string.IsNullOrWhiteSpace(manager) ? "Fabrika Müdürü" : manager.Trim(),
            LineCount = lineCount,
            IsActive = true
        });
        audit.Add(actor, "Şube & Tesisler", "Yeni Tesis Eklendi", $"{cleanCode} - {cleanName} ({lineCount} hat)");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{cleanCode} - {cleanName} tesisi eklendi.");
    }

    public async Task ToggleBranchAsync(int id, AuditActor actor, CancellationToken cancellationToken)
    {
        var item = await db.BranchLocations.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null)
            return;

        item.IsActive = !item.IsActive;
        audit.Add(actor, "Lokasyonlar", item.IsActive ? "Lokasyon Aktif Edildi" : "Lokasyon Pasif Edildi", $"{item.Code} - {item.Name}");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<StationsViewModel> StationsAsync(string? search, string? status, CancellationToken cancellationToken)
    {
        var query = db.ProductionLines.AsNoTracking().Search(search, x => x.Code, x => x.Name);
        if (!ListFilter.IsAll(status))
        {
            var st = ListFilter.Normalize(status);
            if (st == "aktif") query = query.Where(x => x.IsActive);
            else if (st == "pasif") query = query.Where(x => !x.IsActive);
        }

        // Her hattın kaç vardiya kapanışında kullanıldığı: pasife almadan önce etkisini görmek için.
        var closureCounts = (await db.ShiftClosures.AsNoTracking()
                .GroupBy(c => c.LineCode)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken))
            .GroupBy(x => ProductionLineCatalog.Normalize(x.Key))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        return new StationsViewModel(await query.OrderBy(l => l.Code).ToListAsync(cancellationToken), closureCounts,
            search ?? string.Empty, ListFilter.Selected(status));
    }

    public async Task<OperationResult> AddStationAsync(string? code, string? name, int capacityPerHour,
        AuditActor actor, CancellationToken cancellationToken)
    {
        var cleanCode = ProductionLineCatalog.Normalize(code);
        var cleanName = (name ?? string.Empty).Trim();

        if (!Regex.IsMatch(cleanCode, "^[A-Z0-9-]{2,24}$"))
            return new OperationResult(false, "Hat kodu 2-24 karakter olmalı; yalnızca harf (Türkçe karakter hariç), rakam ve tire içerebilir (örn. HAT-04).");
        if (InputRules.NameRule(cleanName, "Hat adı", min: 2) is { } nameError)
            return new OperationResult(false, nameError);
        if (capacityPerHour is <= 0 or > 100_000)
            return new OperationResult(false, "Saatlik hedef kapasite 1 ile 100.000 adet/saat arasında olmalıdır.");
        var existing = await db.ProductionLines.AsNoTracking().Select(l => l.Code).ToListAsync(cancellationToken);
        if (existing.Any(c => ProductionLineCatalog.Normalize(c) == cleanCode))
            return new OperationResult(false, $"{cleanCode} kodlu hat zaten tanımlı.");

        db.ProductionLines.Add(new ProductionLine { Code = cleanCode, Name = cleanName, TargetUnitsPerHour = capacityPerHour, IsActive = true });
        audit.Add(actor, "Üretim Hatları", "Yeni Hat Eklendi", $"{cleanCode} - {cleanName} ({capacityPerHour} adet/saat)");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{cleanCode} hattı eklendi; vardiya kapanışı ve duruş/fire kayıtlarında artık seçilebilir.");
    }

    public async Task<OperationResult> ToggleStationAsync(int id, AuditActor actor, CancellationToken cancellationToken)
    {
        var line = await db.ProductionLines.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (line is null)
            return new OperationResult(false, "Hat bulunamadı.");
        if (line.IsActive && await db.ProductionLines.CountAsync(l => l.IsActive, cancellationToken) <= 1)
            return new OperationResult(false, "Son aktif hat pasife alınamaz; vardiya kapanışı yapılabilecek en az bir hat kalmalıdır.");

        line.IsActive = !line.IsActive;
        audit.Add(actor, "Üretim Hatları", line.IsActive ? "Hat Aktifleştirildi" : "Hat Pasife Alındı", $"{line.Code} - {line.Name}");
        await db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, line.IsActive
            ? $"{line.Code} aktifleştirildi."
            : $"{line.Code} pasife alındı. Geçmiş kayıtları korunur; yeni kapanış ve duruş/fire kaydı girilemez.");
    }
}
