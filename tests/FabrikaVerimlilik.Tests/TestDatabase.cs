using FabrikaVerimlilik.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// Her test için bellekte (in-memory) çalışan, boş ve GERÇEK bir SQLite veritabanı.
/// Gerçek veritabanı dosyasına hiç dokunulmaz; bağlantı kapanınca veritabanı da yok olur.
///
/// Neden EF'in "InMemory" sağlayıcısı değil de SQLite? InMemory sağlayıcı benzersiz index,
/// SQL çevirisi ve tarih formatı gibi gerçek veritabanı davranışlarını taklit etmez;
/// in-memory SQLite ise uygulamanın kullandığı motorun aynısıdır.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    /// <param name="createSchema">
    /// true: şema EF modelinden hemen oluşturulur (servis testleri için).
    /// false: veritabanı tamamen boş kalır (migration ve kurulum testleri için).
    /// </param>
    public TestDatabase(bool createSchema = true)
    {
        // In-memory SQLite, bağlantı açık kaldığı sürece yaşar.
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        if (createSchema)
        {
            using var db = CreateContext();
            db.Database.EnsureCreated();
        }
    }

    /// <summary>Aynı veritabanına bağlı yeni bir DbContext. Kaydedileni "taze" okumak için ikinci bir context açılabilir.</summary>
    public AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    /// <summary>EF kesicisi (interceptor) takılı context: ör. kaydetme anına başka bir kullanıcının işlemini sokmak için.</summary>
    public AppDbContext CreateContext(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options);

    public void Dispose() => _connection.Dispose();
}
