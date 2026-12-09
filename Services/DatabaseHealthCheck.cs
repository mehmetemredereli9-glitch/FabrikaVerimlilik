using FabrikaVerimlilik.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// /health uç noktası için: veritabanına bağlanıp basit bir sorgu çalıştırabiliyor muyuz?
/// Yanıt yalnızca "Healthy" / "Unhealthy" döner; hata ayrıntısı (yol, sürüm) dışarı verilmez, loglanır.
/// Ters vekil, Docker ya da izleme aracı uygulamanın gerçekten çalıştığını buradan anlar.
/// </summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly AppDbContext _db;
    private readonly ILogger<DatabaseHealthCheck> _logger;

    public DatabaseHealthCheck(AppDbContext db, ILogger<DatabaseHealthCheck> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Bağlantı + şema: tablo gerçekten okunabiliyor mu (boş dosyaya bağlanmak yetmez).
            await _db.ProductionLines.AsNoTracking().AnyAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Sağlık kontrolü: veritabanı okunamadı.");
            return HealthCheckResult.Unhealthy();
        }
    }
}
