using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class UsersAndEmployees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EmployeeId",
                table: "SystemUsers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SecurityStamp",
                table: "SystemUsers",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_SystemUsers_EmployeeId",
                table: "SystemUsers",
                column: "EmployeeId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SystemUsers_EmployeeRecords_EmployeeId",
                table: "SystemUsers",
                column: "EmployeeId",
                principalTable: "EmployeeRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SystemUsers_EmployeeRecords_EmployeeId",
                table: "SystemUsers");

            migrationBuilder.DropIndex(
                name: "IX_SystemUsers_EmployeeId",
                table: "SystemUsers");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "SystemUsers");

            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                table: "SystemUsers");
        }
    }
}
