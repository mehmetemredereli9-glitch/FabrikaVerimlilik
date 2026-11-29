using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <inheritdoc />
    public partial class AddIsClosedToShiftRun : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsClosed",
                table: "ShiftRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsClosed",
                table: "ShiftRuns");
        }
    }
}
