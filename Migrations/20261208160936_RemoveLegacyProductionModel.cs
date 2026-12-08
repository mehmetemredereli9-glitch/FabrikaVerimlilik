using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyProductionModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DowntimeLogs");

            migrationBuilder.DropTable(
                name: "LineStations");

            migrationBuilder.DropTable(
                name: "ScrapLogs");

            migrationBuilder.DropTable(
                name: "ShiftRevisionLogs");

            migrationBuilder.DropTable(
                name: "ReasonCodes");

            migrationBuilder.DropTable(
                name: "ShiftRuns");

            migrationBuilder.DropTable(
                name: "Products");

            migrationBuilder.DropTable(
                name: "Shifts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LineStations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BranchName = table.Column<string>(type: "TEXT", nullable: false),
                    CapacityPerHour = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Department = table.Column<string>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    LineName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LineStations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Products",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Products", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReasonCodes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CategoryType = table.Column<string>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    SubCategory = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReasonCodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Shifts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EndTime = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    PlannedMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shifts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ShiftRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductionLineId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftId = table.Column<int>(type: "INTEGER", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ClosedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ClosedByRole = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    ClosingSummary = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: true),
                    HandoverAcknowledgedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    HandoverAcknowledgedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    HandoverNotes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    IsClosed = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsHandoverAcknowledged = table.Column<bool>(type: "INTEGER", nullable: false),
                    OpenActions = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ProducedQuantity = table.Column<int>(type: "INTEGER", nullable: false),
                    RunDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ScrapQuantity = table.Column<int>(type: "INTEGER", nullable: false),
                    SnapshotAvailability = table.Column<double>(type: "REAL", nullable: true),
                    SnapshotOee = table.Column<double>(type: "REAL", nullable: true),
                    SnapshotPerformance = table.Column<double>(type: "REAL", nullable: true),
                    SnapshotQuality = table.Column<double>(type: "REAL", nullable: true),
                    TargetQuantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftRuns_ProductionLines_ProductionLineId",
                        column: x => x.ProductionLineId,
                        principalTable: "ProductionLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShiftRuns_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShiftRuns_Shifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "Shifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReasonCodeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    DurationMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    EndTime = table.Column<DateTime>(type: "TEXT", nullable: true),
                    StartTime = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DowntimeLogs_ReasonCodes_ReasonCodeId",
                        column: x => x.ReasonCodeId,
                        principalTable: "ReasonCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DowntimeLogs_ShiftRuns_ShiftRunId",
                        column: x => x.ShiftRunId,
                        principalTable: "ShiftRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScrapLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReasonCodeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", nullable: true),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScrapLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScrapLogs_ReasonCodes_ReasonCodeId",
                        column: x => x.ReasonCodeId,
                        principalTable: "ReasonCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScrapLogs_ShiftRuns_ShiftRunId",
                        column: x => x.ShiftRunId,
                        principalTable: "ShiftRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ShiftRevisionLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ShiftRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousSummarySnapshot = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    RevisedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RevisedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RevisedByRole = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false)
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
                name: "IX_DowntimeLogs_ReasonCodeId",
                table: "DowntimeLogs",
                column: "ReasonCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeLogs_ShiftRunId",
                table: "DowntimeLogs",
                column: "ShiftRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapLogs_ReasonCodeId",
                table: "ScrapLogs",
                column: "ReasonCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapLogs_ShiftRunId",
                table: "ScrapLogs",
                column: "ShiftRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRevisionLogs_ShiftRunId",
                table: "ShiftRevisionLogs",
                column: "ShiftRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRuns_ProductId",
                table: "ShiftRuns",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRuns_ProductionLineId",
                table: "ShiftRuns",
                column: "ProductionLineId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRuns_ShiftId",
                table: "ShiftRuns",
                column: "ShiftId");
        }
    }
}
