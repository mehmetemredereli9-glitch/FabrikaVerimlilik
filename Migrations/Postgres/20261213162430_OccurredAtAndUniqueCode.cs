using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class OccurredAtAndUniqueCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_CategoryKey_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_LineCode_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.AddColumn<DateTime>(
                name: "OccurredAt",
                table: "OperationTaskRecords",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // Eski kayıtlarda olay zamanı = kayıt zamanı.
            migrationBuilder.Sql("""UPDATE "OperationTaskRecords" SET "OccurredAt" = "CreatedAt";""");

            // Benzersiz index'ten önce yinelenen kodlar ayrılır: ilk kayıt kodunu korur, diğerlerine Id eklenir.
            // Hiçbir kayıt silinmez; sonuç 24 karakteri aşmaz.
            migrationBuilder.Sql("""
                UPDATE "OperationTaskRecords"
                SET "Code" = substr("Code", 1, 23 - length(CAST("Id" AS TEXT))) || '-' || CAST("Id" AS TEXT)
                WHERE "Id" NOT IN (SELECT MIN("Id") FROM "OperationTaskRecords" GROUP BY "Code");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_CategoryKey_OccurredAt",
                table: "OperationTaskRecords",
                columns: new[] { "CategoryKey", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_Code",
                table: "OperationTaskRecords",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_LineCode_OccurredAt",
                table: "OperationTaskRecords",
                columns: new[] { "LineCode", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_OccurredAt",
                table: "OperationTaskRecords",
                column: "OccurredAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_CategoryKey_OccurredAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_Code",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_LineCode_OccurredAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_OccurredAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "OccurredAt",
                table: "OperationTaskRecords");

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_CategoryKey_CreatedAt",
                table: "OperationTaskRecords",
                columns: new[] { "CategoryKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_CreatedAt",
                table: "OperationTaskRecords",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_LineCode_CreatedAt",
                table: "OperationTaskRecords",
                columns: new[] { "LineCode", "CreatedAt" });
        }
    }
}
