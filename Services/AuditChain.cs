using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Denetim izi bütünlük kontrolünün sonucu.</summary>
/// <param name="CheckedCount">Zincire bağlı olarak doğrulanan kayıt sayısı.</param>
/// <param name="UnchainedCount">Zincir özelliğinden önce yazılmış (özeti olmayan) eski kayıtlar.</param>
/// <param name="FirstBrokenId">Zincirin koptuğu ilk kayıt; null ise zincir sağlam.</param>
public sealed record AuditChainReport(int CheckedCount, int UnchainedCount, int? FirstBrokenId)
{
    public bool IsIntact => FirstBrokenId is null;
}

/// <summary>
/// Denetim izi için hash zinciri. Her kaydın özeti = SHA-256(önceki kaydın özeti + bu kaydın alanları).
/// Veritabanında bir kaydın içeriği değiştirilirse ya da aradan bir kayıt silinirse, o noktadan
/// sonraki özetler tutmaz ve <see cref="VerifyAsync"/> ilk bozuk kaydı bulur.
///
/// Sınır (bilerek): zincirin EN SONUNDAKİ kayıtların silinmesi tek başına fark edilemez; bunun için
/// son özetin ayrıca (ör. günlük rapora) yazılması gerekir. Özetler AppDbContext.SaveChanges
/// içinde, yazma sırası korunarak hesaplanır.
/// </summary>
public static class AuditChain
{
    public static string Compute(string previousHash, AuditLogRecord record)
    {
        // Alanlar ayırıcıyla birleştirilir; ayırıcı (\u001F, "unit separator") metinlerde geçmez.
        var payload = string.Join('\u001F',
            previousHash,
            record.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            record.UserName,
            record.Role,
            record.Module,
            record.Action,
            record.Detail);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>Tüm denetim izini baştan sona doğrular (Id sırasıyla, bellekte tek geçiş).</summary>
    public static async Task<AuditChainReport> VerifyAsync(AppDbContext db, CancellationToken ct = default)
    {
        var records = await db.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);

        int unchained = 0, verified = 0;
        string? previous = null; // zincir ilk özetli kayıtta başlar
        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.ChainHash))
            {
                // Zincirden önceki eski kayıtlar yalnızca EN BAŞTA olabilir. Zincir başladıktan sonra özeti boş bir
                // kayıt, özetin elle silindiği anlamına gelir (özeti boşaltıp kaydı değiştirmek de yakalanır).
                if (previous is not null)
                    return new AuditChainReport(verified, unchained, record.Id);
                unchained++;
                continue;
            }

            if (!string.Equals(record.ChainHash, Compute(previous ?? string.Empty, record), StringComparison.Ordinal))
                return new AuditChainReport(verified, unchained, record.Id);

            previous = record.ChainHash;
            verified++;
        }
        return new AuditChainReport(verified, unchained, null);
    }
}
