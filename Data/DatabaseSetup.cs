using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

/// <summary>Veritabanı sağlayıcısının seçildiği tek yer: <c>Database:Provider</c> = Sqlite (varsayılan) | Postgres.</summary>
public static class DatabaseSetup
{
    public const string DefaultSqliteConnection = "Data Source=FabrikaVerimlilik.db";

    public static IServiceCollection AddAppDatabase(this IServiceCollection services, IConfiguration configuration,
        Action<IServiceProvider, DbContextOptionsBuilder>? configure = null)
    {
        var provider = configuration["Database:Provider"] is { Length: > 0 } value ? value : "Sqlite";

        if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var connection = configuration.GetConnectionString("DefaultConnection") ?? DefaultSqliteConnection;
            return services.AddDbContext<AppDbContext>((sp, options) =>
            {
                options.UseSqlite(connection);
                configure?.Invoke(sp, options);
            });
        }

        if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
        {
            var connection = configuration.GetConnectionString("Postgres") is { Length: > 0 } configured
                ? configured
                : throw new InvalidOperationException("Database:Provider=Postgres için ConnectionStrings:Postgres ayarı gerekli.");
            return services.AddDbContext<AppDbContext, PostgresAppDbContext>((sp, options) =>
            {
                options.UseNpgsql(connection);
                configure?.Invoke(sp, options);
            });
        }

        throw new InvalidOperationException($"Bilinmeyen Database:Provider değeri: '{provider}'. Sqlite ya da Postgres olmalı.");
    }
}
