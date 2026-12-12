using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Enterprise;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Kök neden aksiyonları (CAPA): açma ve kapatma kuralları. Her değişiklik denetim izine yazılır.</summary>
public sealed class CorrectiveActionService
{
    public static readonly string[] RootCauses = { "Duruş", "Fire", "Ekipman / Bakım", "Hammadde / Kalite" };

    public const string StatusOpen = "Açık";
    public const string StatusClosed = "Kapalı";

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;

    public CorrectiveActionService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }


    public async Task<EnterpriseResult> CreateActionAsync(
        string? lineCode, string? shiftCode, string? rootCause, string? title,
        string? assigneeName, string? assigneeRole, DateTime dueDate, decimal estimatedCostTry,
        AuditActor actor)
    {
        var line = (lineCode ?? string.Empty).Trim().ToUpperInvariant();
        var shift = (shiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var cause = (rootCause ?? string.Empty).Trim();
        var cleanTitle = (title ?? string.Empty).Trim();
        var assignee = (assigneeName ?? string.Empty).Trim();

        var knownLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        if (!knownLines.Contains(line))
            return EnterpriseResult.Fail(ProductionLineCatalog.InvalidLineMessage(line, knownLines));
        if (!RootCauses.Contains(cause))
            return EnterpriseResult.Fail("Geçersiz kök neden kategorisi.");
        if (shift.Length is 0 or > 30)
            return EnterpriseResult.Fail("Vardiya kodu boş olamaz ve en fazla 30 karakter olabilir.");
        if (cleanTitle.Length is < 5 or > 200)
            return EnterpriseResult.Fail("Aksiyon başlığı 5-200 karakter arasında olmalı.");
        if (assignee.Length is 0 or > 100)
            return EnterpriseResult.Fail("Sorumlu kişi boş olamaz ve en fazla 100 karakter olabilir.");
        if (dueDate.Date < _clock.FactoryNow().Date)
            return EnterpriseResult.Fail("Termin tarihi geçmiş bir tarih olamaz.");
        if (estimatedCostTry is < 0m or > 10_000_000m)
            return EnterpriseResult.Fail("Tahmini maliyet 0 ile 10.000.000 TL arasında olmalı.");

        // Kod: AKS-101, AKS-102 ... (mevcut kayıtlarla aynı düzen)
        var maxId = await _db.ActionItems.MaxAsync(a => (int?)a.Id) ?? 0;

        var item = new ActionItemRecord
        {
            Code = $"AKS-{maxId + 101}",
            LineCode = line,
            ShiftCode = shift,
            RootCauseCategory = cause,
            Title = cleanTitle,
            AssigneeName = assignee,
            AssigneeRole = string.IsNullOrWhiteSpace(assigneeRole) ? "-" : assigneeRole.Trim(),
            DueDate = dueDate.Date,
            Status = StatusOpen,
            EstimatedCostTry = Math.Round(estimatedCostTry, 2),
            CreatedAt = _clock.UtcNowDateTime(),
            CreatedBy = actor.DisplayName
        };

        _db.ActionItems.Add(item);
        AddAudit(actor, "Aksiyon Oluşturuldu",
            $"{item.Code} ({line}, {cause}) - {cleanTitle} | Sorumlu: {assignee} | Termin: {item.DueDate:dd.MM.yyyy}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{item.Code} aksiyonu oluşturuldu ve {assignee} sorumlu olarak atandı.");
    }

    public async Task<EnterpriseResult> CloseActionAsync(int id, AuditActor actor)
    {
        var item = await _db.ActionItems.FindAsync(id);
        if (item is null)
            return EnterpriseResult.Fail($"#{id} numaralı aksiyon bulunamadı.");
        if (item.Status == StatusClosed)
            return EnterpriseResult.Fail($"{item.Code} zaten kapalı.");

        item.Status = StatusClosed;
        item.ClosedAt = _clock.UtcNowDateTime();
        item.ClosedBy = actor.DisplayName;

        var late = FactoryTime.ToLocal(item.ClosedAt.Value).Date > item.DueDate.Date ? " (termin sonrası kapatıldı)" : string.Empty;
        AddAudit(actor, "Aksiyon Kapatıldı", $"{item.Code} - {item.Title}{late}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{item.Code} aksiyonu kapatıldı.");
    }

    private void AddAudit(AuditActor actor, string action, string detail) =>
        _audit.Add(actor, EnterpriseGovernanceService.AuditModule, action, detail);
}
