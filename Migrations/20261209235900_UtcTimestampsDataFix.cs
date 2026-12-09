using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <summary>
    /// Veri geçişi (şema değişikliği yok; kolonlar bir önceki "UtcTimestampsAndShiftLinks" migration'ında eklenir):
    ///
    /// 1) Eski vardiya kapanışlarına vardiya günü ve numarası yazılır (yeni kolonlar). Numara vardiya adından
    ///    ("2. Vardiya ...") okunur; ad numarasızsa kapanış saatinden tahmin edilir. Gece yarısından sonra kapatılan
    ///    2. vardiya bir önceki güne yazılır. Bu adım, saatler henüz yerelken yapılır.
    /// 2) Eski sürümün sistem saatiyle (DateTime.Now) yazdığı zaman damgaları UTC'ye çevrilir. Eski sürüm yalnızca
    ///    Türkiye'de çalıştırıldı; Türkiye 2016'dan beri yıl boyu UTC+3 (yaz saati yok), bu yüzden sabit -3 saat
    ///    doğrudur. Saniyenin kesirleri korunur (SQLite strftime yalnızca milisaniye tutar; kesir ayrıca eklenir).
    /// 3) Denetim kayıtlarının özeti zamanı da içerdiği için zincir sıfırlanır; uygulama açılışında
    ///    AuditChain.RebuildIfUnchainedAsync zinciri en eski kayıttan yeniden kurar ve bunu denetim izine yazar.
    ///
    /// Yeni kurulumda tablolar boştur, hiçbir şey değişmez. Designer / snapshot karşılığı yoktur.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261209235900_UtcTimestampsDataFix")]
    public partial class UtcTimestampsDataFix : Migration
    {
        private static readonly (string Table, string Column)[] Timestamps =
        {
            ("AuditLogs", "CreatedAt"),
            ("ShiftClosures", "ClosedAt"),
            ("OperationTaskRecords", "CreatedAt"),
            ("ShiftAssignmentOverrides", "UpdatedAt"),
            ("ActionItems", "CreatedAt"),
            ("ActionItems", "ClosedAt"),
            ("ShiftHandovers", "CreatedAt"),
            ("ShiftHandovers", "AcknowledgedAt"),
            ("ThresholdRules", "UpdatedAt")
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1) Vardiya numarası ve günü (ClosedAt burada hâlâ yerel saat).
            migrationBuilder.Sql("""
                UPDATE "ShiftClosures" SET "ShiftNo" = CASE
                    WHEN trim("ShiftName") LIKE '1.%' THEN 1
                    WHEN trim("ShiftName") LIKE '2.%' THEN 2
                    WHEN trim("ShiftName") LIKE '3.%' THEN 3
                    WHEN CAST(strftime('%H', "ClosedAt") AS INTEGER) BETWEEN 1 AND 7 THEN 3
                    WHEN CAST(strftime('%H', "ClosedAt") AS INTEGER) BETWEEN 8 AND 16 THEN 1
                    ELSE 2 END
                WHERE "ShiftNo" = 0;
                """);
            migrationBuilder.Sql("""
                UPDATE "ShiftClosures" SET "ShiftDate" = CASE
                    WHEN "ShiftNo" = 2 AND CAST(strftime('%H', "ClosedAt") AS INTEGER) < 8 THEN date("ClosedAt", '-1 day')
                    ELSE date("ClosedAt") END
                WHERE "ShiftDate" = '0001-01-01' OR "ShiftDate" IS NULL OR "ShiftDate" = '';
                """);

            // 2) Yerel saat (UTC+3) → UTC, kesir korunarak: "2026-12-08 12:35:30.67633" → "2026-12-08 09:35:30.67633".
            foreach (var (table, column) in Timestamps)
            {
                migrationBuilder.Sql($"""
                    UPDATE "{table}" SET "{column}" = strftime('%Y-%m-%d %H:%M:%S', "{column}", '-3 hours') || substr("{column}", 20)
                    WHERE "{column}" IS NOT NULL AND "{column}" <> '';
                    """);
            }

            // 3) Zincir açılışta yeniden kurulur (bkz. AuditChain.RebuildIfUnchainedAsync).
            migrationBuilder.Sql("""UPDATE "AuditLogs" SET "ChainHash" = '';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, column) in Timestamps)
            {
                migrationBuilder.Sql($"""
                    UPDATE "{table}" SET "{column}" = strftime('%Y-%m-%d %H:%M:%S', "{column}", '+3 hours') || substr("{column}", 20)
                    WHERE "{column}" IS NOT NULL AND "{column}" <> '';
                    """);
            }
            migrationBuilder.Sql("""UPDATE "AuditLogs" SET "ChainHash" = '';""");
        }
    }
}
