using System.Security.Claims;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;

namespace FabrikaVerimlilik.Services;

/// <summary>İşlemi yapan kişi: denetim izine kim olarak yazılacağı.</summary>
public sealed record AuditActor(string DisplayName, string RoleTitle)
{
    /// <summary>Giriş cookie'sindeki claim'lerden "Ad Soyad (Sicil)" ve unvanı okur.</summary>
    public static AuditActor From(ClaimsPrincipal? user) => new(
        $"{user?.Identity?.Name ?? "-"} ({user?.FindFirst(AppClaims.Sicil)?.Value ?? "-"})",
        user?.FindFirst(AppClaims.RoleTitle)?.Value ?? "-");
}

/// <summary>
/// Denetim izinin (AuditLogs) TEK yazım noktası. Eskiden dört farklı yerde dört farklı
/// biçimde (EF, ham SQL, farklı tarih formatları) yazılıyordu.
///
/// Add() kaydı yalnızca DbContext'e ekler; kaydetme işi çağırana aittir. Böylece iş verisi ile
/// denetim kaydı AYNI SaveChanges içinde, yani aynı işlemde (transaction) yazılır: biri
/// kaydedilip diğeri kaybolamaz.
/// </summary>
public sealed class AuditTrail
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;

    public AuditTrail(AppDbContext db, TimeProvider? clock = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
    }

    public void Add(AuditActor actor, string module, string action, string detail) =>
        Add(actor.DisplayName, actor.RoleTitle, module, action, detail);

    public void Add(string userName, string role, string module, string action, string detail)
    {
        _db.AuditLogs.Add(new AuditLogRecord
        {
            CreatedAt = _clock.UtcNowDateTime(),
            UserName = string.IsNullOrWhiteSpace(userName) ? "-" : userName,
            Role = string.IsNullOrWhiteSpace(role) ? "-" : role,
            Module = module,
            Action = action,
            Detail = detail
        });
    }
}
