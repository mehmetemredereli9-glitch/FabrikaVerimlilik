using System.Data.Common;
using System.Security.Claims;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FabrikaVerimlilik.Tests;

/// <summary>Veritabanına giden SELECT metinlerini toplar: "filtre gerçekten SQL'de mi?" sorusunun kanıtı.</summary>
public sealed class SqlCapture : DbCommandInterceptor
{
    public System.Collections.Concurrent.ConcurrentQueue<string> Commands { get; } = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Commands.Enqueue(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public List<string> From(string table) => Commands.Where(c => c.Contains($"FROM \"{table}\"")).ToList();
}

public class ListQueryTests : IDisposable
{
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private void Seed(params object[] rows)
    {
        using var db = _database.CreateContext();
        db.AddRange(rows);
        db.SaveChanges();
    }

    private static EmployeeRecord Employee(string code, string name, string team = "A Ekibi") =>
        new() { Code = code, FullName = name, TeamName = team, Role = "Operatör", Branch = "Merkez Fabrika" };

    [Theory]
    [InlineData("ibrahim ışık")]
    [InlineData("  İBRAHİM  ")]
    [InlineData("IŞIK")]
    public void Arama_SqlIcinde_TurkceBuyukKucukHarfDuyarsizdir(string term)
    {
        Seed(Employee("P-1", "İbrahim IŞIK"), Employee("P-2", "Ayşe Yılmaz"));
        using var db = _database.CreateContext();

        var query = db.EmployeeRecords.Search(term, x => x.FullName, x => x.Code);

        Assert.Equal("P-1", Assert.Single(query.ToList()).Code);
        Assert.Contains("tr_norm", query.ToQueryString());
    }

    [Fact]
    public void EsitlikFiltresi_SqlIcinde_UygulanirVeTumuFiltrelemez()
    {
        Seed(Employee("P-1", "A", " İzin Ekibi "), Employee("P-2", "B", "B Ekibi"));
        using var db = _database.CreateContext();

        var query = db.EmployeeRecords.WhereEquals("izin ekibi", x => x.TeamName);

        Assert.Equal("P-1", Assert.Single(query.ToList()).Code);
        Assert.Contains("WHERE", query.ToQueryString());
        Assert.Equal(2, db.EmployeeRecords.WhereEquals("Tümü", x => x.TeamName).Count());
    }

    [Theory]
    [InlineData(1, 1, 50, 1)]
    [InlineData(3, 3, 20, 101)]
    [InlineData(99, 3, 20, 101)]
    [InlineData(-5, 1, 50, 1)]
    public void Sayfalama_SinirIcindeKalirVeYalnizcaSayfayiCeker(int asked, int page, int rows, int first)
    {
        Seed(Enumerable.Range(1, 120).Select(i => (object)Employee($"P-{i:000}", "Personel")).ToArray());
        var sql = new SqlCapture();
        using var db = _database.CreateContext(sql);

        var (items, pager) = db.EmployeeRecords.AsNoTracking().OrderBy(x => x.Id).ToPage(asked);

        Assert.Equal(new PageInfo(page, 3, 120), pager);
        Assert.Equal(rows, items.Count);
        Assert.Equal($"P-{first:000}", items[0].Code);
        Assert.Contains("LIMIT", sql.From("EmployeeRecords").Last());
    }

    [Fact]
    public void BosListe_TekBosSayfadir()
    {
        using var db = _database.CreateContext();

        var (items, pager) = db.EmployeeRecords.OrderBy(x => x.Id).ToPage(4);

        Assert.Empty(items);
        Assert.Equal(new PageInfo(1, 1, 0), pager);
    }

    [Fact]
    public async Task Dashboard_GorevTablosunuBastanSonaCekmez()
    {
        var now = new DateTime(2026, 12, 12, 12, 0, 0);
        var created = new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
        OperationTaskRecord Task(string code, string category, string status, int impact, string title = "Kalıp") =>
            new() { Code = code, Category = category, Status = status, ImpactMinutesOrQty = impact, Title = title, LineCode = "HAT-01", Owner = "x", CreatedAt = created };
        Seed(
            Task("G-1", "Görev", "Açık", 10),
            Task("G-2", "DURUŞ", "İşlemde", 20),
            Task("G-3", "Duruş", "KAPANDI", 500),
            Task("G-4", "Görev", "Açık", 0));
        var sql = new SqlCapture();
        using var db = _database.CreateContext(sql);
        var admin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, AppRoles.Admin)], "test"));

        var model = await new DashboardService(db).BuildAsync(admin, 7, now);

        Assert.Equal(3, model.OpenTasks);
        Assert.Equal(["G-2", "G-1", "G-4"], model.PriorityTasks.Select(t => t.Code)); // 20×2, 10×3, 1×3
        Assert.Equal(520, model.DowntimePareto.Sum(p => p.Minutes));
        Assert.All(sql.From("OperationTaskRecords"), c => Assert.Contains("WHERE", c));
    }
}
