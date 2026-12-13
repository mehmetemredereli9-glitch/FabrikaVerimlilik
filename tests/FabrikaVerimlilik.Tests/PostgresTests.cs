using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.Enterprise;
using FabrikaVerimlilik.Services;
using FabrikaVerimlilik.Tests.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace FabrikaVerimlilik.Tests;

/// <summary>FV_TEST_POSTGRES (sunucu bağlantı dizesi) verilmediyse test atlanır.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "FV_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"PostgreSQL testi: {Variable} ayarlanmadı.";
    }
}

/// <summary>Test başına boş bir PostgreSQL veritabanı; test bitince silinir.</summary>
internal sealed class PostgresDatabase : IAsyncDisposable
{
    private readonly string _server = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)!;
    private readonly string _name = $"fv_test_{Guid.NewGuid():N}";

    public string ConnectionString { get; private set; } = "";

    public static async Task<PostgresDatabase> CreateAsync()
    {
        var database = new PostgresDatabase();
        await database.ExecuteOnServerAsync($"CREATE DATABASE {database._name}");
        database.ConnectionString = new NpgsqlConnectionStringBuilder(database._server) { Database = database._name }.ConnectionString;
        return database;
    }

    public PostgresAppDbContext CreateContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql(ConnectionString).AddInterceptors(interceptors).Options);

    private async Task ExecuteOnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_server);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
    }
}

public class PostgresTests
{
    private static readonly AuditActor Engineer = new("Test Mühendisi (T-001)", "Vardiya Mühendisi");

    [PostgresFact]
    public async Task Backup_IsReallyRestoredIntoATemporaryDatabase_AndRowCountsMatch()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        var folder = Directory.CreateTempSubdirectory("fv-pg-").FullName;
        try
        {
            await using var db = database.CreateContext();
            await db.Database.MigrateAsync();
            await DbInitializer.InitializeAsync(db, NullLogger.Instance, seedDemoOperations: true);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:BackupDirectory"] = folder,
                ["ConnectionStrings:Postgres"] = database.ConnectionString,
                ["Backup:EncryptionKey"] = "pg-test-anahtari"
            }).Build();
            var service = new DatabaseBackupService(db, new AuditTrail(db), null!,
                NullLogger<DatabaseBackupService>.Instance, configuration);

            await service.CreateAutomaticBackupAsync();
            var result = await service.RunRestoreTestAsync();

            Assert.True(result!.Success, result.Detail);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ProviderSetting_SelectsPostgresContext_WithoutConnecting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "postgres",
            ["ConnectionStrings:Postgres"] = "Host=localhost;Database=yok"
        }).Build();
        using var services = new ServiceCollection().AddAppDatabase(configuration).BuildServiceProvider();
        using var scope = services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.IsType<PostgresAppDbContext>(db);
        Assert.False(db.Database.HasPendingModelChanges()); // model değiştiyse PostgreSQL migration'ı eksik
    }

    [Fact]
    public void ProviderSetting_UnknownValue_OrMissingConnection_Fails()
    {
        static IConfiguration With(string provider) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = provider }).Build();

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAppDatabase(With("Oracle")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAppDatabase(With("Postgres")));
    }

    [PostgresFact]
    public async Task FreshInstall_AppliesMigrations_SeedsData_AndRawSqlRuns()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();

        await DbInitializer.InitializeAsync(db, NullLogger.Instance, seedDemoOperations: true);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.True(await db.ShiftClosures.CountAsync() > 100);
        Assert.Equal(0, await DatabaseMaintenance.CountDuplicateShiftClosuresAsync(db));
        Assert.Equal(0, await DatabaseMaintenance.RemoveDuplicateShiftClosuresAsync(db));
        Assert.True(await DatabaseMaintenance.EnsureShiftClosureUniqueIndexAsync(db));
    }

    [PostgresFact]
    public async Task TurkishSearch_MatchesTheCSharpRule()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();

        foreach (var sample in new[] { "  İZİN ", "IŞIK ıhlamur", "ÇĞÖŞÜ çğöşü", "Istanbul İstanbul", "HÂLÂ 12", "" })
        {
            var sql = await db.Database.SqlQuery<string>($"SELECT tr_norm({sample}) AS \"Value\"").SingleAsync();
            Assert.Equal(ListFilter.Normalize(sample), sql);
        }

        db.ProductionLines.Add(new ProductionLine { Code = "HAT-09", Name = "IŞIK İzmir Hattı", IsActive = true });
        await db.SaveChangesAsync();

        Assert.Single(await db.ProductionLines.Search("ışık", l => l.Name).ToListAsync());
        Assert.Single(await db.ProductionLines.Search("İZMİR", l => l.Name).ToListAsync());
        Assert.Empty(await db.ProductionLines.Search("izmır", l => l.Name).ToListAsync());
    }

    [PostgresFact]
    public async Task Outbox_IsWrittenWithTheClosure_OrNotAtAll()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using (var setup = database.CreateContext())
            await DbInitializer.InitializeAsync(setup, NullLogger.Instance, seedDemoData: false);

        var interceptor = new ErpOutboxInterceptor(Options.Create(new ErpOptions { Enabled = true, PlantCode = "FV-TEST" }), TimeProvider.System);
        var day = new DateOnly(2026, 12, 8);
        async Task<ShiftClosureResult> CloseAsync(int shiftNo)
        {
            await using var db = database.CreateContext(interceptor);
            return await new ShiftClosureService(db, new AuditTrail(db))
                .CloseShiftAsync(new CloseShiftRequest(null, null, "HAT-01", 480, 440, 5, 30, null, day, shiftNo), Engineer);
        }

        Assert.True((await CloseAsync(1)).Success);

        // İkinci vardiyanın mesaj anahtarı önceden alınmış olsun: mesaj yazılamazsa kapanış da yazılmamalı.
        await using (var db = database.CreateContext())
        {
            var first = await db.ErpOutbox.SingleAsync();
            db.ErpOutbox.Add(new ErpOutboxMessage
            {
                MessageId = Guid.NewGuid(), IdempotencyKey = first.IdempotencyKey.Replace("-1:1", "-2:1"), AggregateKey = "baska",
                Sequence = 1, Type = ErpMessageTypes.ProductionConfirmation, Payload = "{}"
            });
            await db.SaveChangesAsync();
        }

        var second = await CloseAsync(2);

        Assert.False(second.Success);
        Assert.True(second.IsConflict);
        await using var check = database.CreateContext();
        Assert.Equal(1, await check.ShiftClosures.CountAsync());
        Assert.Equal(2, await check.ErpOutbox.CountAsync());
    }

    [PostgresFact]
    public async Task App_ServesPages_AndStaleRevisionGets409()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var factory = new TestAppFactory { PostgresConnection = database.ConnectionString };
        var admin = factory.CreateClientAs(AppRoles.Admin);

        // Liste / rapor sorgularının PostgreSQL'e çevrilebildiğini sayfaları açarak doğrula.
        foreach (var url in new[]
                 {
                     "/health", "/", "/Enterprise", "/Reports", "/Users", "/Portal/ShiftClosures?q=ışık", "/Portal/Personnel?q=İ",
                     "/Portal/Attendance", "/Portal/LeaveRequests", "/Portal/Tasks", "/Portal/AuditLogs", "/Portal/DowntimeAnalysis",
                     "/Portal/LateArrivals", "/Portal/WorkSchedules", "/Portal/Support", "/Portal/MasterCodes"
                 })
            Assert.True((await admin.GetAsync(url)).StatusCode == HttpStatusCode.OK, url);

        object Closure(int produced, int? revision = null) =>
            new { shiftCode = "PG-OCC-01", lineCode = "HAT-02", plannedUnits = 480, producedUnits = produced, revision };

        var created = await admin.PostAsJsonAsync("/api/v1/shift-closures", Closure(440));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ShiftClosureService>().SetLockAsync(id, false, "Üretim adedi yanlış girilmiş", Engineer);

        var read = (await admin.GetFromJsonAsync<JsonElement>($"/api/v1/shift-closures/{id}")).GetProperty("revision").GetInt32();
        var first = await admin.PostAsJsonAsync("/api/v1/shift-closures", Closure(450, read));
        var second = await admin.PostAsJsonAsync("/api/v1/shift-closures", Closure(400, read));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }
}
