using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class UtcTimestampsAndShiftLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ShiftDate",
                table: "ShiftClosures",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<int>(
                name: "ShiftNo",
                table: "ShiftClosures",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ShiftClosureId",
                table: "OperationTaskRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShiftClosures_LineCode_ShiftDate_ShiftNo",
                table: "ShiftClosures",
                columns: new[] { "LineCode", "ShiftDate", "ShiftNo" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_ShiftClosureId",
                table: "OperationTaskRecords",
                column: "ShiftClosureId");

            migrationBuilder.AddForeignKey(
                name: "FK_OperationTaskRecords_ShiftClosures_ShiftClosureId",
                table: "OperationTaskRecords",
                column: "ShiftClosureId",
                principalTable: "ShiftClosures",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OperationTaskRecords_ShiftClosures_ShiftClosureId",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_ShiftClosures_LineCode_ShiftDate_ShiftNo",
                table: "ShiftClosures");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_ShiftClosureId",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "ShiftDate",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "ShiftNo",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "ShiftClosureId",
                table: "OperationTaskRecords");
        }
    }
}
