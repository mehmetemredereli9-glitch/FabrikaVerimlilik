using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftClosingAuditFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Status",
                table: "ShiftRuns");

            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAt",
                table: "ShiftRuns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosedBy",
                table: "ShiftRuns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosingSummary",
                table: "ShiftRuns",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "ClosedBy",
                table: "ShiftRuns");

            migrationBuilder.DropColumn(
                name: "ClosingSummary",
                table: "ShiftRuns");

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "ShiftRuns",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}
