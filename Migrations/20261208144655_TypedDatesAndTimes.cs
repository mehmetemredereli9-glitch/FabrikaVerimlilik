using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class TypedDatesAndTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<TimeOnly>(
                name: "CheckOut",
                table: "AttendanceRecords",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT");

            migrationBuilder.AlterColumn<TimeOnly>(
                name: "CheckIn",
                table: "AttendanceRecords",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT");

            migrationBuilder.AddColumn<DateOnly>(
                name: "WorkDate",
                table: "AttendanceRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WorkDate",
                table: "AttendanceRecords");

            migrationBuilder.AlterColumn<string>(
                name: "CheckOut",
                table: "AttendanceRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(TimeOnly),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "CheckIn",
                table: "AttendanceRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(TimeOnly),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
