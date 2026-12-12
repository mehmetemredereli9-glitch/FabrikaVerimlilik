using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Enterprise;

namespace FabrikaVerimlilik.Services;

/// <summary>Vardiya devir teslim: kaydı açma ve devralanın onayı (dört göz ilkesi).</summary>
public sealed class ShiftHandoverService
{
    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;

    public ShiftHandoverService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }


    public async Task<EnterpriseResult> CreateHandoverAsync(
        string? outgoingShiftCode, string? incomingShiftCode, string? lineCode,
        string? openIssuesSummary, string? stockAndSafetyNotes, AuditActor actor)
    {
        var outgoing = (outgoingShiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var incoming = (incomingShiftCode ?? string.Empty).Trim().ToUpperInvariant();
        var line = (lineCode ?? string.Empty).Trim().ToUpperInvariant();
        var issues = (openIssuesSummary ?? string.Empty).Trim();
        var safety = (stockAndSafetyNotes ?? string.Empty).Trim();

        var knownLines = await ProductionLineCatalog.ActiveCodesAsync(_db);
        if (!knownLines.Contains(line))
            return EnterpriseResult.Fail(ProductionLineCatalog.InvalidLineMessage(line, knownLines));
        if (outgoing.Length is 0 or > 30 || incoming.Length is 0 or > 30)
            return EnterpriseResult.Fail("Devreden ve devralan vardiya kodları boş olamaz (en fazla 30 karakter).");
        if (outgoing == incoming)
            return EnterpriseResult.Fail("Devreden ve devralan vardiya aynı olamaz.");
        if (issues.Length == 0 || safety.Length == 0)
            return EnterpriseResult.Fail("Açık konular ve stok / İSG notları boş bırakılamaz.");
        if (issues.Length > 1000 || safety.Length > 1000)
            return EnterpriseResult.Fail("Notlar en fazla 1000 karakter olabilir.");

        var record = new ShiftHandoverRecord
        {
            OutgoingShiftCode = outgoing,
            IncomingShiftCode = incoming,
            LineCode = line,
            // Devreden kişi formdan yazılmaz, oturumdaki kullanıcıdır: başkası adına kayıt açılamaz.
            HandoverBy = actor.DisplayName,
            AcknowledgedBy = string.Empty,
            IsAcknowledged = false,
            OpenIssuesSummary = issues,
            StockAndSafetyNotes = safety,
            CreatedAt = _clock.UtcNowDateTime()
        };

        _db.ShiftHandovers.Add(record);
        AddAudit(actor, "Devir Teslim Açıldı", $"{line}: {outgoing} → {incoming}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"{line} için {outgoing} → {incoming} devir teslim kaydı açıldı, devralan onayı bekleniyor.");
    }

    public async Task<EnterpriseResult> AcknowledgeHandoverAsync(int id, AuditActor actor)
    {
        var record = await _db.ShiftHandovers.FindAsync(id);
        if (record is null)
            return EnterpriseResult.Fail($"#{id} numaralı devir teslim kaydı bulunamadı.");
        if (record.IsAcknowledged)
            return EnterpriseResult.Fail("Bu devir teslim zaten onaylanmış.");

        // Dört göz ilkesi: devreden kişi kendi devrini onaylayamaz.
        if (string.Equals(record.HandoverBy, actor.DisplayName, StringComparison.OrdinalIgnoreCase))
            return EnterpriseResult.Fail("Devir teslimi açan kişi aynı kaydı onaylayamaz; devralan vardiyadan biri onaylamalı.");

        record.IsAcknowledged = true;
        record.AcknowledgedBy = actor.DisplayName;
        record.AcknowledgedAt = _clock.UtcNowDateTime();

        AddAudit(actor, "Devir Teslim Onaylandı",
            $"#{record.Id} {record.LineCode}: {record.OutgoingShiftCode} → {record.IncomingShiftCode} | Devreden: {record.HandoverBy}");
        await _db.SaveChangesAsync();

        return EnterpriseResult.Ok($"Devir teslim #{record.Id} onaylandı.");
    }

    private void AddAudit(AuditActor actor, string action, string detail) =>
        _audit.Add(actor, EnterpriseGovernanceService.AuditModule, action, detail);
}
