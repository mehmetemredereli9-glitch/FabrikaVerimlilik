using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddListIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ShiftClosures_ShiftDate",
                table: "ShiftClosures",
                column: "ShiftDate");

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_CreatedAt",
                table: "OperationTaskRecords",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_LineCode_CreatedAt",
                table: "OperationTaskRecords",
                columns: new[] { "LineCode", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LeaveRequestRecords_StartDate",
                table: "LeaveRequestRecords",
                column: "StartDate");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CreatedAt",
                table: "AuditLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceRecords_WorkDate_Code",
                table: "AttendanceRecords",
                columns: new[] { "WorkDate", "Code" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShiftClosures_ShiftDate",
                table: "ShiftClosures");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_LineCode_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_LeaveRequestRecords_StartDate",
                table: "LeaveRequestRecords");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_CreatedAt",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_AttendanceRecords_WorkDate_Code",
                table: "AttendanceRecords");
        }
    }
}
