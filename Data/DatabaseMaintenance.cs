using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// Veri bütünlüğü bakımı: mükerrer vardiya kapanışlarının tespiti, temizliği ve
/// veritabanı seviyesinde benzersizlik kuralı.
/// </summary>
public static class DatabaseMaintenance
{
    /// <summary>
    /// EF Core'un SQLite'a DateTime yazarken kullandığı biçim. Ham SQL ile tarih yazan her kod
    /// bunu kullanmalı; aksi halde EF okurken tarihleri yanlış yorumlar (01.12 → 12 Ocak gibi)
    /// ya da ayın 13'ünden sonra hiç okuyamaz.
    /// </summary>
    public const string SqliteDateTimeFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";

    private const string UniqueIndexName = "IX_ShiftClosures_ShiftCode_LineCode";

    /// <summary>Aynı hat + vardiya kodu için birden fazla kapanış varsa, fazla olan kayıt sayısı.</summary>
    public static int CountDuplicateShiftClosures(AppDbContext db)
    {
        return db.Database.SqlQueryRaw<int>(@"
            SELECT CAST(COALESCE(SUM(cnt - 1), 0) AS integer) AS ""Value""
            FROM (SELECT COUNT(*) AS cnt FROM ""ShiftClosures"" GROUP BY ""ShiftCode"", ""LineCode"" HAVING COUNT(*) > 1) AS dup")
            .AsEnumerable()
            .Single();
    }

    /// <summary>
    /// Her hat + vardiya kodu için EN SON kaydı (en büyük Id) bırakır, öncekileri siler.
    /// Son kayıt, kilidi açılıp düzeltilmiş en güncel değerleri taşır.
    /// Silinen kayıt sayısını döner.
    /// </summary>
    public static int RemoveDuplicateShiftClosures(AppDbContext db)
    {
        return db.Database.ExecuteSqlRaw(@"
            DELETE FROM ""ShiftClosures""
            WHERE ""Id"" NOT IN (SELECT MAX(""Id"") FROM ""ShiftClosures"" GROUP BY ""ShiftCode"", ""LineCode"");");
    }

    /// <summary>
    /// Veritabanı seviyesinde "bir hattın bir vardiyası tek kapanış" kuralı.
    /// Koddaki kontrol bir şekilde atlanırsa (iki kullanıcı aynı anda kapatırsa) son savunma hattı budur.
    /// Mükerrer kayıt varken index oluşturulamaz; o durumda false döner.
    /// </summary>
    public static bool EnsureShiftClosureUniqueIndex(AppDbContext db)
    {
        if (CountDuplicateShiftClosures(db) > 0)
            return false;

        db.Database.ExecuteSqlRaw(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"" + UniqueIndexName + "\"" + " ON \"ShiftClosures\" (\"ShiftCode\", \"LineCode\");");
        return true;
    }
}
