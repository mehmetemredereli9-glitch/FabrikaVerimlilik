using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FabrikaVerimlilik.Migrations
{
    /// <summary>
    /// Eski sürümlerin ChainHash alanına yazdığı, bugünkü <c>AuditChain</c> biçimiyle doğrulanamayan
    /// özetleri temizler. Bu kayıtlar böylece "zincir öncesi eski kayıt" sayılır; zincir, bu geçişten
    /// sonra yazılan ilk denetim kaydıyla başlar. Hiçbir kayıt silinmez, yalnızca özet alanı boşaltılır.
    ///
    /// Geçiş anında tablodaki TÜM özetler boşaltılır: geçiş uygulanmadan önce yeni biçimle yazılmış
    /// kayıt olsa bile zincir tutarlı kalır (bir sonraki kayıt boş özetten başlar).
    /// Model değişikliği olmadığı için Designer / snapshot karşılığı yoktur.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261208170000_ResetLegacyAuditHashes")]
    public partial class ResetLegacyAuditHashes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "AuditLogs" SET "ChainHash" = '';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Eski özetler geri getirilemez (yedekten dönülmelidir); boş özet her iki sürümde de geçerlidir.
        }
    }
}
