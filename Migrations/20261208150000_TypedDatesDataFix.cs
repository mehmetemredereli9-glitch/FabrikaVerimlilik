using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <summary>
    /// TypedDatesAndTimes geçişinin veri dönüşümü. AYRI bir geçiş olmak zorunda: SQLite'ta EF, bir
    /// sütunun boş bırakılabilirliğini değiştirmek için tabloyu yeniden kurar ve bunu geçişin SONUNA
    /// erteler. Dönüşüm aynı geçişte olsaydı, sütunlar hâlâ NOT NULL iken çalışırdı ("-" → NULL çevrimi
    /// kısıta takılırdı). Model değişikliği olmadığı için bu geçişin Designer / snapshot karşılığı yoktur.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261208150000_TypedDatesDataFix")]
    public partial class TypedDatesDataFix : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            TypedColumnsDataFix.Apply(migrationBuilder);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Geri alınırken saatler eski metin biçimine döner: "07:54:00" → "07:54", boş → "-".
            // TypedDatesAndTimes geri alınırken sütunlar yeniden NOT NULL olacağı için NULL kalmamalı.
            migrationBuilder.Sql("""
                UPDATE "AttendanceRecords"
                SET "CheckIn" = coalesce(substr("CheckIn", 1, 5), '-'),
                    "CheckOut" = coalesce(substr("CheckOut", 1, 5), '-');
                """);
        }
    }
}
