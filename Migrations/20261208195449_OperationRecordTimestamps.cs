using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <summary>Duruş / fire / görev kayıtlarına oluşturulma zamanı (dönem filtreleri için).</summary>
    public partial class OperationRecordTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "OperationTaskRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // Mevcut kayıtların gerçek oluşturulma zamanı bilinmiyor; 0001-01-01 kalırsa hiçbir dönem filtresine
            // girmez ve dashboard'dan düşerdi. Geçişin uygulandığı an yazılır. (SQLite'ta sütun eklemek tabloyu
            // yeniden kurmaz, bu yüzden güncelleme aynı geçişte güvenle çalışır.)
            migrationBuilder.Sql("""
                UPDATE "OperationTaskRecords"
                SET "CreatedAt" = strftime('%Y-%m-%d %H:%M:%S', 'now', 'localtime')
                WHERE "CreatedAt" < '1900-01-01';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "OperationTaskRecords");
        }
    }
}
