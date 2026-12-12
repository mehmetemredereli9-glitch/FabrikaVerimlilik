using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Veritabanı hatalarını ayırt eder. Yalnızca benzersizlik ihlali (aynı vardiya iki kez kaydedilmeye çalışıldı)
/// kullanıcıya "çakışma" olarak gösterilir; diğer hatalar (yabancı anahtar, disk dolu, kilit...) gizlenmez,
/// yukarı fırlatılır, loglanır ve hata sayfasına düşer.
/// </summary>
public static class DbErrors
{
    private const int SqliteConstraint = 19;           // SQLITE_CONSTRAINT
    private const int SqliteConstraintUnique = 2067;   // SQLITE_CONSTRAINT_UNIQUE
    private const int SqliteConstraintPrimaryKey = 1555; // SQLITE_CONSTRAINT_PRIMARYKEY

    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqliteException
        {
            SqliteErrorCode: SqliteConstraint,
            SqliteExtendedErrorCode: SqliteConstraintUnique or SqliteConstraintPrimaryKey
        };

    /// <summary>Benzersizlik ihlali verilen tabloda mı (SQLite mesajı: "UNIQUE constraint failed: Tablo.Kolon").</summary>
    public static bool IsUniqueViolationOn(DbUpdateException ex, string table) =>
        IsUniqueViolation(ex) && ex.InnerException!.Message.Contains($" {table}.", StringComparison.Ordinal);
}
