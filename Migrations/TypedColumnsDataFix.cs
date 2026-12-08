using Microsoft.EntityFrameworkCore.Migrations;

namespace FabrikaVerimlilik.Migrations;

/// <summary>
/// TypedDatesAndTimes geçişinin VERİ kısmı. EF yalnızca tablo yapısını değiştirir; eski kayıtlardaki
/// metinler ("02.12.2026", "-", "1.50x") yeni tiplerin beklediği biçime burada çevrilir.
/// SQLite'ta DateOnly "yyyy-MM-dd", TimeOnly "HH:mm:ss", decimal "1.50" olarak TEXT saklanır.
///
/// Tüm ifadeler tekrar çalıştırılabilir (idempotent): doğru biçimdeki değere dokunmaz.
/// Dönüştürülemeyen tarih silinmez; bugünün tarihi yazılır ve eski değer açıklamaya eklenir.
/// </summary>
public static class TypedColumnsDataFix
{
    public static void Apply(MigrationBuilder migrationBuilder)
    {
        // --- İzin talepleri: "gg.aa.yyyy" → "yyyy-aa-gg" ---
        foreach (var column in new[] { "StartDate", "EndDate" })
        {
            migrationBuilder.Sql($"""
                UPDATE "LeaveRequestRecords"
                SET "{column}" = substr("{column}", 7, 4) || '-' || substr("{column}", 4, 2) || '-' || substr("{column}", 1, 2)
                WHERE "{column}" GLOB '[0-9][0-9].[0-9][0-9].[0-9][0-9][0-9][0-9]';
                """);
        }

        // Hâlâ geçerli tarih olmayanlar (boş, serbest metin, 31.02 gibi): bugüne çekilir, eski değer korunur.
        migrationBuilder.Sql("""
            UPDATE "LeaveRequestRecords"
            SET "Reason" = trim("Reason" || ' [eski tarih: ' || "StartDate" || ' / ' || "EndDate" || ']'),
                "StartDate" = CASE
                    WHEN date("StartDate") = "StartDate" THEN "StartDate"
                    WHEN date("EndDate") = "EndDate" THEN "EndDate"
                    ELSE date('now', 'localtime') END,
                "EndDate" = CASE
                    WHEN date("EndDate") = "EndDate" THEN "EndDate"
                    WHEN date("StartDate") = "StartDate" THEN "StartDate"
                    ELSE date('now', 'localtime') END
            WHERE date("StartDate") IS NOT "StartDate" OR date("EndDate") IS NOT "EndDate";
            """);

        // Bitiş başlangıçtan önceyse (eski serbest girişten kalma) bitiş başlangıca eşitlenir.
        migrationBuilder.Sql("""
            UPDATE "LeaveRequestRecords" SET "EndDate" = "StartDate" WHERE "EndDate" < "StartDate";
            """);

        // --- Giriş-çıkış: "07:54" → "07:54:00", "-" / boş → NULL (henüz okutulmadı) ---
        migrationBuilder.Sql("""
            UPDATE "AttendanceRecords"
            SET "CheckIn" = time("CheckIn"),
                "CheckOut" = time("CheckOut");
            """);

        // Eski kayıtlarda tarih hiç yoktu; yeni sütun varsayılanla (0001-01-01) eklendi.
        // Gerçek gün bilinmediği için geçişin yapıldığı gün yazılır.
        migrationBuilder.Sql("""
            UPDATE "AttendanceRecords"
            SET "WorkDate" = date('now', 'localtime')
            WHERE "WorkDate" = '0001-01-01' OR date("WorkDate") IS NOT "WorkDate";
            """);

        // --- Çalışma planları: "08:00" → "08:00:00" ---
        migrationBuilder.Sql("""
            UPDATE "WorkSchedulePlans"
            SET "StartTime" = coalesce(time("StartTime"), '08:00:00'),
                "EndTime" = coalesce(time("EndTime"), '16:00:00');
            """);

        // --- Mesai çarpanı: "1.50x" / "1,5" → "1.50" ---
        migrationBuilder.Sql("""
            UPDATE "OvertimePolicies"
            SET "Multiplier" = replace(replace(replace(trim("Multiplier"), 'x', ''), 'X', ''), ',', '.');
            """);
        migrationBuilder.Sql("""
            UPDATE "OvertimePolicies"
            SET "Multiplier" = '1.5'
            WHERE "Multiplier" NOT GLOB '[0-9]*' OR CAST("Multiplier" AS REAL) < 1 OR CAST("Multiplier" AS REAL) > 3;
            """);
    }
}
