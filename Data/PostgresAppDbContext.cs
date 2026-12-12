using FabrikaVerimlilik.Models.Enterprise;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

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

/// <summary>"dotnet ef ... --context PostgresAppDbContext" için. Migration üretirken sunucuya bağlanılmaz.</summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresAppDbContext>
{
    public PostgresAppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresAppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Postgres") ?? "Host=localhost;Database=fabrika")
            .Options);
}
