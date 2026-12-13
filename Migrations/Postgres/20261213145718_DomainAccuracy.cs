using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FabrikaVerimlilik.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class DomainAccuracy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "IdealCycleSeconds",
                table: "WorkOrders",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BreakMinutes",
                table: "ShiftClosures",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PlannedStopMinutes",
                table: "ShiftClosures",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LossClass",
                table: "OperationTaskRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "SpcLimits",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LineCode = table.Column<string>(type: "text", nullable: false),
                    FromDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ToDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Samples = table.Column<int>(type: "integer", nullable: false),
                    OeeMean = table.Column<double>(type: "double precision", nullable: false),
                    OeeSigma = table.Column<double>(type: "double precision", nullable: false),
                    ScrapRate = table.Column<double>(type: "double precision", nullable: false),
                    SetBy = table.Column<string>(type: "text", nullable: false),
                    SetAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcLimits", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpcLimits_LineCode",
                table: "SpcLimits",
                column: "LineCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpcLimits");

            migrationBuilder.DropColumn(
                name: "IdealCycleSeconds",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "BreakMinutes",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "PlannedStopMinutes",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "LossClass",
                table: "OperationTaskRecords");
        }
    }
}
