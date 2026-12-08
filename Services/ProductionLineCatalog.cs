using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Üretim hatlarının TEK kaynağı: ProductionLines tablosu ("Bölümler &amp; Hatlar" ekranından yönetilir).
/// Vardiya kapanışı, duruş/fire kaydı, görevler ve aksiyonlar yalnızca burada AKTİF olan hatlar için
/// kabul edilir. Daha önce her ekranda ayrı ayrı yazılmış "HAT-01, HAT-02, HAT-03" listeleri vardı;
/// admin yeni hat eklediğinde hiçbiri güncellenmiyordu.
/// </summary>
public static class ProductionLineCatalog
{
    /// <summary>Hiç hat tanımlı değilse (boş veritabanı) kullanılacak varsayılan kod.</summary>
    public const string FallbackLineCode = "HAT-01";

    public static string Normalize(string? lineCode) => (lineCode ?? string.Empty).Trim().ToUpperInvariant();

    public static List<string> ActiveCodes(AppDbContext db) =>
        db.ProductionLines.AsNoTracking()
            .Where(l => l.IsActive)
            .Select(l => l.Code)
            .ToList()
            .Select(Normalize)
            .Where(c => c.Length > 0)
            .Distinct()
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

    public static async Task<List<string>> ActiveCodesAsync(AppDbContext db) =>
        (await db.ProductionLines.AsNoTracking()
            .Where(l => l.IsActive)
            .Select(l => l.Code)
            .ToListAsync())
        .Select(Normalize)
        .Where(c => c.Length > 0)
        .Distinct()
        .OrderBy(c => c, StringComparer.Ordinal)
        .ToList();

    public static string InvalidLineMessage(string lineCode, IReadOnlyCollection<string> validLines) =>
        validLines.Count == 0
            ? "Tanımlı aktif üretim hattı yok. Önce Bölümler & Hatlar ekranından hat ekleyin."
            : $"Geçersiz hat kodu '{lineCode}' (tanımlı değil ya da pasif). Seçilebilecek hatlar: {string.Join(", ", validLines)}.";
}
