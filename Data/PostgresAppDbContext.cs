using FabrikaVerimlilik.Models.Enterprise;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

/// <summary>
/// PostgreSQL bağlamı. Model <see cref="AppDbContext"/> ile aynıdır; ayrı tip olmasının nedeni kendi migration
/// setinin (Migrations/Postgres) olmasıdır. Uygulama kodu her zaman <see cref="AppDbContext"/> ister.
/// </summary>
public sealed class PostgresAppDbContext(DbContextOptions<PostgresAppDbContext> options) : AppDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Termin fabrika takviminde bir gündür (saat dilimi yok); diğer DateTime alanları UTC (timestamptz).
        modelBuilder.Entity<ActionItemRecord>().Property(a => a.DueDate).HasColumnType("timestamp without time zone");
    }
}
