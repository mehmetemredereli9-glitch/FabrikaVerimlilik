using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class SearchKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LineKey",
                table: "ShiftClosures",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SearchKey",
                table: "ShiftClosures",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CategoryKey",
                table: "OperationTaskRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LineKey",
                table: "OperationTaskRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SearchKey",
                table: "OperationTaskRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StatusKey",
                table: "OperationTaskRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "UserKey",
                table: "AuditLogs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftClosures_LineKey_ShiftDate",
                table: "ShiftClosures",
                columns: new[] { "LineKey", "ShiftDate" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_CategoryKey_CreatedAt",
                table: "OperationTaskRecords",
                columns: new[] { "CategoryKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationTaskRecords_StatusKey",
                table: "OperationTaskRecords",
                column: "StatusKey");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_Action_Id",
                table: "AuditLogs",
                columns: new[] { "Action", "Id" });

            // Mevcut kayıtların anahtarları: tr_norm, InitialPostgres'teki SQL fonksiyonudur (ListFilter.Normalize'ın karşılığı). Alan listesi AppDbContext.RefreshSearchKeys ile aynı.
            migrationBuilder.Sql(@"UPDATE ""ShiftClosures"" SET ""SearchKey"" = tr_norm(""ShiftCode"") || chr(31) || tr_norm(""ShiftName"") || chr(31) || tr_norm(""ClosedBy"") || chr(31) || tr_norm(""Notes""), ""LineKey"" = tr_norm(""LineCode"");");
            migrationBuilder.Sql(@"UPDATE ""OperationTaskRecords"" SET ""SearchKey"" = tr_norm(""Code"") || chr(31) || tr_norm(""Title"") || chr(31) || tr_norm(""Owner"") || chr(31) || tr_norm(""LineCode""), ""CategoryKey"" = tr_norm(""Category""), ""StatusKey"" = tr_norm(""Status""), ""LineKey"" = tr_norm(""LineCode"");");
            migrationBuilder.Sql(@"UPDATE ""AuditLogs"" SET ""UserKey"" = tr_norm(""UserName"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShiftClosures_LineKey_ShiftDate",
                table: "ShiftClosures");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_CategoryKey_CreatedAt",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_OperationTaskRecords_StatusKey",
                table: "OperationTaskRecords");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_Action_Id",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "LineKey",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "SearchKey",
                table: "ShiftClosures");

            migrationBuilder.DropColumn(
                name: "CategoryKey",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "LineKey",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "SearchKey",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "StatusKey",
                table: "OperationTaskRecords");

            migrationBuilder.DropColumn(
                name: "UserKey",
                table: "AuditLogs");
        }
    }
}
