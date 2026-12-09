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

/// <summary>Zincirin o anki son halkası: dışarıda (çıktı, e-posta, log) saklanacak "çapa".</summary>
public sealed record AuditAnchor(int Id, string Hash, DateTime CreatedAt);

/// <summary>Daha önce saklanmış bir çapanın kontrol sonucu.</summary>
/// <param name="Found">Çapa hâlâ zincirde mi?</param>
/// <param name="AnchorId">Çapanın kayıt numarası (bulunduysa).</param>
/// <param name="RecordsAfter">Çapadan sonra eklenen kayıt sayısı.</param>
public sealed record AuditAnchorCheck(bool Found, int? AnchorId, int RecordsAfter);

/// <summary>
/// Denetim izi için hash zinciri. Her kaydın özeti = SHA-256(önceki kaydın özeti + bu kaydın alanları).
/// Veritabanında bir kaydın içeriği değiştirilirse ya da aradan bir kayıt silinirse, o noktadan
/// sonraki özetler tutmaz ve <see cref="VerifyAsync"/> ilk bozuk kaydı bulur.
///
/// Zincirin sonundaki kayıtların silinmesi ya da zincirin baştan yeniden hesaplanması zincirin kendisinden
/// anlaşılamaz. Bunun için son özet (çapa, <see cref="LatestAnchorAsync"/>) veritabanı DIŞINDA saklanır: uygulama
/// açılışta loga yazar, denetim ekranı gösterir. Saklanan çapa sonradan <see cref="CheckAnchorAsync"/> ile
/// sorgulanır; zincirde yoksa kayıtlar silinmiş ya da zincir yeniden yazılmıştır. Özetler AppDbContext.SaveChanges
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

    /// <summary>
    /// Hiçbir kaydı özetli olmayan (zinciri hiç başlamamış ya da bir veri geçişiyle bilerek sıfırlanmış) denetim
    /// izini, en eski kayıttan başlayarak zincire bağlar ve bunu yeni bir denetim kaydıyla duyurur.
    /// Zincir bir kez başladıysa hiçbir şey yapmaz: özetli kayıtlar asla yeniden hesaplanmaz (aksi halde
    /// sonradan yapılan bir değişiklik "onaylanmış" olurdu). Döndürdüğü değer: zincire bağlanan kayıt sayısı.
    /// </summary>
    /// <remarks>
    /// Güvenlik notu: özetler gizli bir anahtar içermediğinden, veritabanına yazabilen biri zinciri zaten yeniden
    /// hesaplayabilir. Bu yöntem bu riski artırmaz; yeniden bağlama da denetim izinde görünür.
    /// </remarks>
    public static async Task<int> RebuildIfUnchainedAsync(AppDbContext db, string reason, CancellationToken ct = default)
    {
        if (await db.AuditLogs.AnyAsync(a => a.ChainHash != "", ct) || !await db.AuditLogs.AnyAsync(ct))
            return 0;

        var records = await db.AuditLogs.OrderBy(a => a.Id).ToListAsync(ct);
        var previous = string.Empty;
        foreach (var record in records)
        {
            record.ChainHash = Compute(previous, record);
            previous = record.ChainHash;
        }
        await db.SaveChangesAsync(ct);

        // Ayrı kaydetme: yeni kayıt, az önce yazılan son özete bağlanır.
        new AuditTrail(db).Add("Sistem (açılış)", "Sistem", "Veri Bütünlüğü", "Denetim Zinciri Oluşturuldu",
            $"{records.Count} denetim kaydı en eskiden başlayarak hash zincirine bağlandı. Neden: {reason}");
        await db.SaveChangesAsync(ct);
        return records.Count;
    }

    /// <summary>Zincirin son halkası; zincir henüz başlamadıysa null.</summary>
    public static async Task<AuditAnchor?> LatestAnchorAsync(AppDbContext db, CancellationToken ct = default) =>
        await db.AuditLogs.AsNoTracking()
            .Where(a => a.ChainHash != "")
            .OrderByDescending(a => a.Id)
            .Select(a => new AuditAnchor(a.Id, a.ChainHash, a.CreatedAt))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Dışarıda saklanmış bir çapa hâlâ zincirde mi? Özet tam ya da en az 12 karakterlik baş kısmıyla verilebilir
    /// (çıktıda kısaltılmış hâli). Bulunamıyorsa çapadan sonraki kayıtlar silinmiş ya da zincir yeniden yazılmıştır.
    /// </summary>
    public static async Task<AuditAnchorCheck> CheckAnchorAsync(AppDbContext db, string anchorHash, CancellationToken ct = default)
    {
        var prefix = (anchorHash ?? string.Empty).Trim().ToUpperInvariant();
        if (prefix.Length < 12)
            return new AuditAnchorCheck(false, null, 0);

        var id = await db.AuditLogs.AsNoTracking()
            .Where(a => a.ChainHash.StartsWith(prefix))
            .OrderBy(a => a.Id)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);
        if (id is null)
            return new AuditAnchorCheck(false, null, 0);

        var after = await db.AuditLogs.CountAsync(a => a.Id > id, ct);
        return new AuditAnchorCheck(true, id, after);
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
