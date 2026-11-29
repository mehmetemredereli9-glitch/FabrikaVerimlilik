using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftAuditAndRevisionFlow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DowntimeLogs_ReasonCodes_ReasonCodeId",
                table: "DowntimeLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_ScrapLogs_ReasonCodes_ReasonCodeId",
                table: "ScrapLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_ProductionLines_ProductionLineId",
                table: "ShiftRuns");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_Products_ProductId",
                table: "ShiftRuns");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_Shifts_ShiftId",
                table: "ShiftRuns");

            migrationBuilder.AddColumn<string>(
                name: "ClosedByRole",
                table: "ShiftRuns",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HandoverAcknowledgedAt",
                table: "ShiftRuns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoverAcknowledgedBy",
                table: "ShiftRuns",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsHandoverAcknowledged",
                table: "ShiftRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "OpenActions",
                table: "ShiftRuns",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SnapshotAvailability",
                table: "ShiftRuns",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SnapshotOee",
                table: "ShiftRuns",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SnapshotPerformance",
                table: "ShiftRuns",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SnapshotQuality",
                table: "ShiftRuns",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ShiftRevisionLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ShiftRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    RevisedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RevisedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RevisedByRole = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    PreviousSummarySnapshot = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftRevisionLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftRevisionLogs_ShiftRuns_ShiftRunId",
                        column: x => x.ShiftRunId,
                        principalTable: "ShiftRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRevisionLogs_ShiftRunId",
                table: "ShiftRevisionLogs",
                column: "ShiftRunId");

            migrationBuilder.AddForeignKey(
                name: "FK_DowntimeLogs_ReasonCodes_ReasonCodeId",
                table: "DowntimeLogs",
                column: "ReasonCodeId",
                principalTable: "ReasonCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ScrapLogs_ReasonCodes_ReasonCodeId",
                table: "ScrapLogs",
                column: "ReasonCodeId",
                principalTable: "ReasonCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_ProductionLines_ProductionLineId",
                table: "ShiftRuns",
                column: "ProductionLineId",
                principalTable: "ProductionLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_Products_ProductId",
                table: "ShiftRuns",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_Shifts_ShiftId",
                table: "ShiftRuns",
                column: "ShiftId",
                principalTable: "Shifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DowntimeLogs_ReasonCodes_ReasonCodeId",
                table: "DowntimeLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_ScrapLogs_ReasonCodes_ReasonCodeId",
                table: "ScrapLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_ProductionLines_ProductionLineId",
                table: "ShiftRuns");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_Products_ProductId",
                table: "ShiftRuns");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRuns_Shifts_ShiftId",
                table: "ShiftRuns");

            migrationBuilder.DropTable(
                name: "ShiftRevisionLogs");

            migrationBuilder.DropColumn(
                name: "ClosedByRole",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "HandoverAcknowledgedAt",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "HandoverAcknowledgedBy",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "IsHandoverAcknowledged",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "OpenActions",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "SnapshotAvailability",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "SnapshotOee",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "SnapshotPerformance",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "SnapshotQuality",
                table: "ShiftRuns");

            migrationBuilder.AddForeignKey(
                name: "FK_DowntimeLogs_ReasonCodes_ReasonCodeId",
                table: "DowntimeLogs",
                column: "ReasonCodeId",
                principalTable: "ReasonCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScrapLogs_ReasonCodes_ReasonCodeId",
                table: "ScrapLogs",
                column: "ReasonCodeId",
                principalTable: "ReasonCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_ProductionLines_ProductionLineId",
                table: "ShiftRuns",
                column: "ProductionLineId",
                principalTable: "ProductionLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_Products_ProductId",
                table: "ShiftRuns",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRuns_Shifts_ShiftId",
                table: "ShiftRuns",
                column: "ShiftId",
                principalTable: "Shifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
